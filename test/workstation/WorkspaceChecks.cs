// Included only by Build.ps1 -TestBuild. Never compiled into the user package.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace Workstation {
 internal partial class Workspace {
    static void Check(bool pass,string label){
        if(!pass)throw new Exception(label);
        File.AppendAllText("results.txt","PASS "+label+"\r\n");
    }
    static void Pump(int ms) {
        var end=DateTime.UtcNow.AddMilliseconds(ms);
        do{
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(15);
        }while(DateTime.UtcNow<end);
    }
    static void Until(Func<bool> test,string what){
        for(int i=0;i<140;i++){Pump(70);if(test()){Check(true,what);return;}}
        throw new Exception("Timed out "+what);
    }
    static void Snapshot(Workspace v,string name) {
        Pump(240);v.w.UpdateLayout();
        var el=(FrameworkElement)v.w.Content;
        int x=(int)el.ActualWidth,y=(int)el.ActualHeight;
        var t=new RenderTargetBitmap(x,y,96,96,PixelFormats.Pbgra32);
        t.Render(el);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(t));
        using(var output=File.Create(name+".png"))enc.Save(output);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AttachThreadInput(int a,int b,bool join);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] keys);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    static void Stroke(Session t,int key,int scan,bool ctrl=false,bool shift=false) {
        int id;
        int cur=GetCurrentThreadId(),target=GetWindowThreadProcessId(t.Handle,out id);
        if(!Terminal.Owns(t)||id!=t.Engine.Id||!AttachThreadInput(cur,target,true))throw new Exception("Test input isolation");
        var state=new byte[256];state[key]=128;
        if(ctrl)state[17]=state[162]=128;
        if(shift)state[16]=state[160]=128;
        try{
            if(!SetKeyboardState(state)||!PostMessage(t.Handle,256,(IntPtr)key,(IntPtr)(1+(scan<<16))))throw new Exception("Key event");
            Thread.Sleep(160);
        }finally{SetKeyboardState(new byte[256]);AttachThreadInput(cur,target,false);}
        Pump(200);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool SetProp(IntPtr h,string prop,IntPtr val);
    static int RunChecks(Application app) {
        var args=Environment.GetCommandLineArgs();
        string dir=Path.Combine(Environment.CurrentDirectory,"profiles-"+Guid.NewGuid().ToString("N"));
        db=new Catalog(dir);
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        File.WriteAllText("results.txt","Windows native UI test\r\n");
        Workspace a=OpenWindow();
        try {
            a.w.Width=1140;a.w.Height=760;
            Snapshot(a,"empty");
            a.Combo("Paste").SelectedIndex=2;
            a.Field("Host").Text="localhost";
            Check(a.Combo("Paste").SelectedIndex==1,"changing destination resets automatic image permission");
            a.Field("Host").Text="host -proxycmd";bool blocked=false;
            try{a.Read();}catch(ArgumentException){blocked=true;}
            Check(blocked,"reject malformed host and command arguments");
            a.Field("Host").Text="127.0.0.1";a.Field("User").Text="fixture";
            a.Field("Alias").Text="資料分析";a.Field("Port").Text=args[1];
            a.Combo("Launch").SelectedIndex=5;a.SaveSite();
            a.Edit(null);a.Field("Host").Text="127.0.0.1";a.Field("User").Text="fixture";
            a.Field("Alias").Text="Build Server";a.Field("Port").Text=args[2];a.SaveSite();
            Check(db.All.Count==2,"save two profiles");
            var loaded=new Catalog(dir);loaded.Load();
            Check(loaded.All.Count==2&&loaded.All[0].Launch==5&&loaded.All[1].Paste==1,"reload profiles and independent preferences");
            a.Field("Search").Text="bUiLd";
            Check(a.Text("Count").Text=="1","site filter");
            a.Field("Search").Clear();a.Edit(db.All[0]);
            Snapshot(a,"sites");
            a.w.Width=850;a.w.Height=594;Snapshot(a,"small");a.w.Width=1140;a.w.Height=760;
            var duplicate=loaded.All[0].Copy();blocked=false;
            try{loaded.Update(null,duplicate);}catch(InvalidOperationException){blocked=true;}
            Check(blocked,"duplicate names protected");
            bool pictures=File.Exists("synthetic.png");
            if(pictures){db.All[0].Paste=2;db.All[1].Paste=0;}
            a.Open(db.All[0]);Session first=a.active;
            File.WriteAllText("pid1",first.Engine.Id.ToString());
            Until(()=>first.Docked && File.Exists("ready1"),"first SSH tab docked");
            a.Open(db.All[1]);Session second=a.active;
            File.WriteAllText("pid2",second.Engine.Id.ToString());
            Until(()=>second.Docked && File.Exists("ready2"),"second SSH tab docked");
            Stroke(second,9,15,true);Check(a.active==first,"terminal Ctrl+Tab");
            Stroke(first,'A',30);
            Stroke(first,9,15,true,true);Check(a.active==second,"terminal Ctrl+Shift+Tab");
            Stroke(second,'B',48);
            a.Shift(second,-1);Check(a.tabs[0]==second,"reorder");
            a.Select(null);a.Edit(db.All[1]);Snapshot(a,"workspace");
            a.Select(second);Pump(250);
            Stroke(second,'D',32,true,true);Pump(350);
            Workspace b=windows.Last();
            Check(a!=b&&b.active==second&&a.active==first&&second.Docked&&Terminal.Owns(second),"detach without new process");
            Stroke(second,'C',46);
            b.Move(second,a);Pump(250);
            Check(b.tabs.Count==0&&a.active==second&&a.tabs.Count==2&&Terminal.Owns(first)&&Terminal.Owns(second),"move back without reconnecting");
            b.w.Close();a.w.Width=911;a.w.Height=670;Pump(300);
            Check(Terminal.Owns(second),"resize terminal");
            Stroke(second,'D',32);
            a.Command(1);Stroke(first,'E',18);
            a.Select(second);
            if(pictures) {
                Check(SetProp(second.Handle,"WS_TEST_FORMAT",(IntPtr)1),"synthetic image for disabled tab");
                Stroke(second,'V',47,true);
                a.Select(first);
                Check(SetProp(first.Handle,"WS_TEST_FORMAT",(IntPtr)1),"synthetic image for automatic tab");
                Stroke(first,'V',47,true);
                Until(()=>File.Exists("pictures-ok"),"docked tab image delivery isolated");
            }
            a.CloseEngine(second);Until(()=>a.tabs.Count==1&&a.active==first,"close one without closing sibling");
            a.CloseEngine(first);Until(()=>a.tabs.Count==0&&a.active==null,"close last tab returns to editor");
            db.Update(db.All[0],null);var again=new Catalog(dir);again.Load();
            Check(again.All.Count==1&&again.All[0].Name=="Build Server","delete only selected site");
            File.AppendAllText("results.txt","DONE\r\n");return 0;
        } finally {
            foreach(var v in windows.ToArray()){
                v.timer.Stop();foreach(var t in v.tabs.ToArray()){
                    if(!t.Engine.HasExited)t.Engine.Kill();
                }
                v.tabs.Clear();v.w.Close();
            }
        }
    }
 }
}
