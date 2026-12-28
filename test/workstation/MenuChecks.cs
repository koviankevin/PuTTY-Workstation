using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;

class MenuChecks {
    static void Pump(){
        var frame=new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void Print(FrameworkElement root,string name,int scale){
        root.UpdateLayout();
        int w=(int)Math.Ceiling(root.ActualWidth*scale),h=(int)Math.Ceiling(root.ActualHeight*scale);
        if(w<80||h<40)throw new Exception("menu has no content");
        var target=new RenderTargetBitmap(w,h,96*scale,96*scale,PixelFormats.Pbgra32);
        target.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using(var file=File.Create(name+scale+".png"))encoder.Save(file);
        var buf=new byte[w*h*4];target.CopyPixels(buf,w*4,0);
        int max=0;
        for(int x=5*scale;x<36*scale;x++){
            int bright=0;
            for(int y=5*scale;y<h-5*scale;y++){
                int p=(y*w+x)*4;
                if(buf[p]>180&&buf[p+1]>180&&buf[p+2]>180)bright++;
            }
            max=Math.Max(max,100*bright/(h-10*scale));
        }
        string result=name+" "+scale+"x bright column "+max+"%";
        File.AppendAllText("menu.log",result+"\n");
        if(max>65)throw new Exception("light strip over menu labels");
    }
    static void Check(Assembly asm,string theme){
        Window window;
        using(var xaml=asm.GetManifestResourceStream("Workspace.xaml"))window=(Window)XamlReader.Load(xaml);
        if(theme!="Default"){
            // Exercise a real desktop theme even on a Classic private window station.
            var resource=new ResourceDictionary{Source=new Uri("/PresentationFramework."+theme+", Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35;component/themes/"+theme+".NormalColor.xaml",UriKind.Relative)};
            var original=(Style)window.Resources[typeof(ContextMenu)];
            var fallback=(Style)resource[typeof(ContextMenu)];
            if(fallback==null)throw new Exception("missing desktop theme");
            var style=new Style(typeof(ContextMenu),fallback);
            foreach(SetterBase setter in original.Setters)style.Setters.Add(setter);
            window.Resources[typeof(ContextMenu)]=style;
        }
        window.Show();Pump();
        var menu=new ContextMenu{PlacementTarget=window,Placement=System.Windows.Controls.Primitives.PlacementMode.Relative,HorizontalOffset=10,VerticalOffset=8};
        var helper=asm.GetType("Workstation.Workspace").GetMethod("Menu",BindingFlags.Static|BindingFlags.NonPublic);
        Action<ItemsControl,string> add=(parent,title)=>helper.Invoke(null,new object[]{parent,title,new Action(()=>{})});
        add(menu,"新增連線    Ctrl+Shift+T");
        var views=new MenuItem{Header="分頁與視窗"};menu.Items.Add(views);
        add(views,"複製連線到新分頁");add(views,"顯示分頁和連線欄    Ctrl+Shift+B");add(views,"左右分割");add(views,"上下分割");
        add(menu,"檔案管理    Ctrl+Shift+E");add(menu,"Git    Ctrl+Shift+G");
        foreach(string label in new[]{"工具","設定"}){
            var item=new MenuItem{Header=label};menu.Items.Add(item);add(item,"子選單");
        }
        menu.IsOpen=true;Pump();
        for(int i=1;i<=2;i++)Print(menu,theme,i);
        views.IsSubmenuOpen=true;Pump();
        var first=(MenuItem)views.Items[0];
        if(!first.IsVisible)throw new Exception("missing submenu");
        var inner=(FrameworkElement)PresentationSource.FromVisual(first).RootVisual;
        for(int i=1;i<=2;i++)Print(inner,theme+"-sub",i);
        menu.IsOpen=false;window.Close();Pump();
    }
    static void Header(Assembly asm){
        var type=asm.GetType("Workstation.Workspace");
        var catalog=asm.GetType("Workstation.Catalog");
        var dir=Directory.CreateDirectory("profiles");
        var db=Activator.CreateInstance(catalog,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,
            null,new object[]{dir.FullName},null);
        type.GetField("db",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,db);
        var app=type.GetMethod("OpenWindow",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        var window=(Window)type.GetField("w",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(app);
        Pump();
        var header=(Border)window.FindName("HeaderBar");
        var top=header.PointToScreen(new Point()).Y/PresentationSource.FromVisual(header).CompositionTarget.TransformToDevice.M22-window.Top;
        var depth=top+header.ActualHeight;
        File.AppendAllText("menu.log","Title and tab area "+depth+" DIP\n");
        if(!header.IsVisible||depth>48)throw new Exception("two rows before content");
        foreach(string key in new[]{"MinimizeWindow","MaximizeWindow","CloseWindow"}){
            var btn=(Button)window.FindName(key);
            if(btn==null||!btn.IsVisible||btn.ActualWidth<32)throw new Exception("missing "+key);
        }
        var max=(Button)window.FindName("MaximizeWindow");
        max.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        if(window.WindowState!=WindowState.Maximized)throw new Exception("maximize");
        max.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        if(window.WindowState!=WindowState.Normal)throw new Exception("restore");
        ((Button)window.FindName("CloseWindow")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        if(window.IsVisible)throw new Exception("close");
    }
    [STAThread] static int Main(string[] args){
        File.WriteAllText("menu.log","");
        try{
            new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var asm=DesktopImage.Read(args[0]);
            foreach(var theme in args.Skip(1)){
                if(theme=="Header")Header(asm);else Check(asm,theme);
            }
            File.AppendAllText("menu.log","PASS\n");return 0;
        }catch(Exception ex){File.AppendAllText("menu.log",ex.ToString());return 1;}
    }
}
