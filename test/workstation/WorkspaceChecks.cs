// Included only by Build.ps1 -TestBuild. Never compiled into the user package.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using ComData=System.Runtime.InteropServices.ComTypes.IDataObject;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace Workstation {
 internal partial class Workspace {
    static void Check(bool pass,string label){
        if(!pass)throw new Exception(label);
        File.AppendAllText("results.txt","PASS "+label+"\r\n");
    }
    static void CheckDockedFrame(Session t,string step){
        const int child=0x40000000,overlappedWindow=0x00cf0000;
        Check(t.Docked&&Terminal.Owns(t)&&
              (WindowStyle(t.Handle,-16)&(child|overlappedWindow))==child,
              "embedded PuTTY without a title or resize frame after "+step);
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
        for(int i=0;i<470;i++){Pump(70);if(test()){Check(true,what);return;}}
        throw new Exception("Timed out "+what);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    static void CapturePane(Terminal pane,FrameworkElement root,RenderTargetBitmap image){
        if(!Terminal.Owns(pane.Active)||!pane.IsVisible)return;
        var origin=pane.TranslatePoint(new Point(),root);
        Check(SendMessage(pane.Active.Handle,0x802D,IntPtr.Zero,IntPtr.Zero)!=IntPtr.Zero,"capture terminal client");
        using(var stream=File.OpenRead("client-"+pane.Active.Engine.Id+".bmp")){
            var frame=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            var capture=new DrawingVisual();
            using(var draw=capture.RenderOpen())draw.DrawImage(frame,new Rect(origin,pane.RenderSize));
            image.Render(capture);
        }
    }
    static void Snapshot(Workspace v,string name) {
        Pump(240);v.w.UpdateLayout();
        var el=(FrameworkElement)v.w.Content;
        int x=(int)el.ActualWidth,y=(int)el.ActualHeight;
        var t=new RenderTargetBitmap(x,y,96,96,PixelFormats.Pbgra32);
        t.Render(el);
        if((name=="split"||name=="terminal"||name=="menu")&&File.Exists("synthetic.png")){
            CapturePane(v.pane,el,t);CapturePane(v.side,el,t);
            if(name=="menu"&&v.popup!=null){
                var popup=v.popup;
                var layer=new DrawingVisual();
                var origin=el.PointFromScreen(popup.PointToScreen(new Point()));
                using(var draw=layer.RenderOpen())draw.DrawRectangle(new VisualBrush(popup),null,new Rect(origin,popup.RenderSize));
                t.Render(layer);
            }
        }
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(t));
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
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITestItem {
        void BindToHandler(IntPtr context,ref Guid bhid,ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)] out object target);
    }
    [ComImport,Guid("00000122-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITestTarget {
        void DragEnter(ComData data,uint keys,long point,ref uint effect);
        void DragOver(uint keys,long point,ref uint effect);
        void DragLeave();
        void Drop(ComData data,uint keys,long point,ref uint effect);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid id,out ITestItem item);
    static string Digest(string path){
        using(var file=File.OpenRead(path))
        using(var hash=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(hash.ComputeHash(file));
    }
    static void ShellCopy(Session t,RemoteEntry[] selected,bool terminal=false){
        string dest=Directory.CreateDirectory("drop-"+Guid.NewGuid().ToString("N")).FullName;
        var iid=typeof(ITestItem).GUID;
        ITestItem item;SHCreateItemFromParsingName(dest,IntPtr.Zero,ref iid,out item);
        var bhid=new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
        var dropId=typeof(ITestTarget).GUID;
        object obj;item.BindToHandler(IntPtr.Zero,ref bhid,ref dropId,out obj);
        var target=(ITestTarget)obj;
        using(var drag=terminal?new RemoteDrag(t,System.Threading.Tasks.Task.FromResult(selected.Single()),()=>true):
                  new RemoteDrag(t,selected)){
            uint effect=1;
            target.DragEnter(drag,terminal?13u:1u,0,ref effect);
            if(terminal){
                bool released=false;
                drag.ShiftReleased=()=>released=true;
                Check(drag.QueryContinueDrag(false,13)==0&&!released&&!drag.Requested,"modifier drag does not start reading");
                Check(drag.QueryContinueDrag(false,1)==0&&released,"release shortcuts while keeping left mouse down");
            }
            effect=1;target.DragOver(1,0,ref effect);
            Check(effect==1&&!drag.Requested,"Windows Shell accepts remote virtual files, no early reads");
            Check(drag.QueryContinueDrag(false,0)==0x40100,"release as copy");
            effect=1;target.Drop(drag,0,0,ref effect);
            Check(effect==1&&!drag.Failed,"Windows Shell drop to isolated local folder");
            if(terminal&&selected[0].Folder){
                var plan=drag.Manifest.Result;
                Check(plan.Length==5&&plan[0].Relative=="demo"&&plan.All(f=>f.Remote.StartsWith("./demo")),
                    "terminal folder drag keeps verified root distinct from browser directory");
                Check(drag.Requested&&t.Files.Progress.Contains("100%")&&t.Files.Progress.Contains("2 / 2"),
                    "folder progress includes bytes from both files");
            }
            foreach(var f in selected){
                string file=Path.Combine(dest,f.Name);
                if(f.Folder){
                    Check(Directory.Exists(Path.Combine(file,"empty"))&&File.Exists(Path.Combine(file,"nested/檔案.txt"))&&
                        Digest("demo/nested/檔案.txt")==Digest(Path.Combine(file,"nested/檔案.txt")),"Windows Shell received nested and empty directories");
                    continue;
                }
                Until(()=>File.Exists(file)&&(ulong)new FileInfo(file).Length==f.Size,"Shell copied "+f.Size+" bytes");
                Check(Digest(file)==Digest(f.Name),"Windows Shell download SHA-256 matches input");
            }
        }
    }
    static void StreamingChecks(Workspace a,Session t){
        const int length=20*1024*1024+719;
        const string big="測試 20MiB.bin",small="exact.bin";
        var rand=new Random(217);
        var chunk=new byte[65536];
        using(var f=File.Create(big)){
            while(f.Position<length){
                rand.NextBytes(chunk);f.Write(chunk,0,(int)Math.Min(length-f.Position,chunk.Length));
            }
        }
        File.WriteAllBytes(small,new byte[Sftp.Frame]);
        var incoming=new DataObject();
        var paths=new[]{Path.GetFullPath(big),Path.GetFullPath(small)};
        var iid=typeof(ITestItem).GUID;
        ITestItem item;SHCreateItemFromParsingName(paths[0],IntPtr.Zero,ref iid,out item);
        var bhid=new Guid("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");var dataId=typeof(ComData).GUID;
        object shellData;item.BindToHandler(IntPtr.Zero,ref bhid,ref dataId,out shellData);
        var shellPaths=LocalPaths(new DataObject(shellData));
        Check(shellPaths!=null&&shellPaths.Length==1&&shellPaths[0]==paths[0],"accept actual Windows Shell file data object");
        incoming.SetData(DataFormats.FileDrop,paths,false);
        var files=LocalPaths(incoming);
        var names=Destinations(t.Files.Directory,files);
        Check(files.SequenceEqual(paths)&&names.SequenceEqual(new[]{"./"+big,"./"+small}),"FileDrop multi-file mapping with Unicode and spaces");
        Check(!RemoteDrag.ValidName("..\\escape")&&!RemoteDrag.ValidName("COM1.txt")&&!RemoteDrag.ValidName("test:ads"),"reject invalid Windows names for drag");
        a.Request(t,Sftp.Put,names[0],files[0],files);
        Until(()=>!t.Files.Busy,"multi-file upload >16 MiB completes");
        Check(!t.Files.Error&&t.Files.Entries.Any(e=>e.Name==big&&e.Size==length),"large file listed "+t.Files.Note);
        a.Request(t,Sftp.Get,names[0],"download.bin",null,length);
        Until(()=>!t.Files.Busy,"download >16 MiB completes");
        Check(!t.Files.Error&&Digest(big)==Digest("download.bin"),"20 MiB + 719 bytes, upload and download SHA-256 match");
        long cancelled=0;
        t.Files.ProgressProbe=n=>{if(n>0){cancelled=n;t.Files.Cancel=true;}};
        a.Request(t,Sftp.Get,names[0],"cancel.bin",null,length);
        Until(()=>!t.Files.Busy,"cancel at frame boundary");
        t.Files.ProgressProbe=null;
        Check(cancelled>0&&cancelled<length,"progress after first frame");
        Check(!File.Exists("cancel.bin")&&!Directory.GetFiles(".","*.part").Any(),"cancelled download leaves no local file");
        using(var seek=new Sftp.Reader(t.Engine,names[0])){
            byte[] block=new byte[719];seek.Seek(20*1024*1024);
            Check(seek.Read(block,719)==719&&block.SequenceEqual(chunk.Take(719)),"read from nonzero SFTP offset after cancel");
        }
        using(var seek=new Sftp.Reader(t.Engine,"./offset64")){
            byte[] block=new byte[8];seek.Seek(4294967419L);
            Check(seek.Read(block,8)==4&&System.Text.Encoding.ASCII.GetString(block,0,4)=="test","64-bit read offset past 4 GiB");
        }
        a.Request(t,Sftp.Get,"./interrupted","interrupted.bin");
        Until(()=>!t.Files.Busy,"server read failure");
        Check(t.Files.Error&&!File.Exists("interrupted.bin")&&!Directory.GetFiles(".","*.part").Any(),"server failure removes partial local output");
        cancelled=0;t.Files.ProgressProbe=n=>{if(n>0){cancelled=n;t.Files.Cancel=true;}};
        a.Request(t,Sftp.Put,"./cancel-upload",big);
        Until(()=>!t.Files.Busy,"cancel upload, then re-list");
        t.Files.ProgressProbe=null;
        Check(cancelled>0&&cancelled<length,"upload progress");
        Check(t.Files.Entries.Any(f=>f.Name=="cancel-upload"&&f.Size>0&&f.Size<length),"incomplete upload visible on the remote");
        var entries=new[]{t.Files.Entries.Single(x=>x.Name==big),t.Files.Entries.Single(x=>x.Name==small)};
        using(var drag=new RemoteDrag(t,entries)){
            Check(drag.QueryContinueDrag(true,1)==0x40101&&!drag.Requested,"escape before drop skips download");
            var formats=drag.EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET);
            var list=new System.Runtime.InteropServices.ComTypes.FORMATETC[3];
            Check(formats.Next(3,list,new int[1])==0&&list[0].cfFormat==RemoteDrag.Descriptor&&list[1].cfFormat==RemoteDrag.Contents,"native virtual-file formats");
        }
        ShellCopy(t,entries);
        var single=new RemoteEntry{Name=big,Remote="./"+big,Size=length};
        ShellCopy(t,new[]{single},true);
        bool valid=true;
        using(var drag=new RemoteDrag(t,System.Threading.Tasks.Task.FromResult(single),()=>valid)){
            valid=false;
            Check(drag.QueryContinueDrag(false,0)==0x40101&&!drag.Requested,"session changed before drop cancels download");
        }
    }
    static void DialogCheck(Workspace a,Action show,string name){
        bool found=false;
        var wait=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(320)};
        wait.Tick+=delegate{
            var d=Application.Current.Windows.Cast<Window>().FirstOrDefault(v=>v.IsVisible&&v.Owner==a.w);
            if(d==null)return;
            wait.Stop();found=true;d.UpdateLayout();
            var e=(FrameworkElement)d.Content;

            var target=(FrameworkElement)d;
            var view=new RenderTargetBitmap((int)target.ActualWidth,(int)target.ActualHeight,96,96,PixelFormats.Pbgra32);
            view.Render(target);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(view));
            using(var f=File.Create(name+".png"))encoder.Save(f);
            d.Close();
        };
        wait.Start();show();wait.Stop();Check(found,"opened and captured "+name);
    }
    static void PreviewChecks(Workspace a,Session t){
        var original=Decode(File.ReadAllBytes("synthetic.png"));
        var cropped=Decode(Encode(original,new Int32Rect(6,8,320,200),.5));
        Check(cropped.PixelWidth==160&&cropped.PixelHeight==100,"PNG crop then resize");
        byte[] standard=Encode(original,Int32Rect.Empty,1);var test=Decode(standard);
        Check(test.PixelWidth==483&&test.PixelHeight==257,"PNG full-size encoding");
        bool shown=false;
        var watcher=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(160)};
        watcher.Tick+=delegate{
            var d=Application.Current.Windows.Cast<Window>().FirstOrDefault(x=>x.IsVisible&&x.Title.StartsWith("確認貼圖"));
            if(d==null)return;
            watcher.Stop();shown=true;
            var root=(System.Windows.Controls.DockPanel)d.Content;
            var footer=(System.Windows.Controls.StackPanel)root.Children[0];
            var send=(System.Windows.Controls.Button)footer.Children[3];
            send.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
        Check(SetProp(t.Handle,"WS_TEST_FORMAT",(IntPtr)1),"preview synthetic image selection");
        watcher.Start();Stroke(t,'V',47,true);
        Until(()=>shown&&!t.Files.Busy,"Ctrl+V opens preview and confirms destination");
        Check(t.Temporary.Count==1&&t.Log.Count>0,"track successful preview upload");
        string path=t.Temporary.Keys.First();
        t.Temporary[path]=DateTime.UtcNow.AddMinutes(-1);
        a.CleanDue(t);
        Until(()=>!t.Files.Busy,"expire tracked image over SFTP");
        Check(t.Log[0].Contains("已清理"),"only tracked temporary image removed");
    }
    static IEnumerable<T> ChildrenOf<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T)yield return (T)child;
            foreach(var next in ChildrenOf<T>(child))yield return next;
        }
    }
    static void HubChecks(Workspace a,Session first,Session second){
        var hosts=ConnectedTabs();
        Check(hosts.Length==2&&hosts.Contains(first)&&hosts.Contains(second),"two SSH windows share hub");
        Check(FilePick.Token("alpha   '檔案 1.png'  z",11)=="檔案 1.png"&&FilePick.Token("foo   bar",4)=="","quoted UTF-8 ls name and column gap");
    }
    static void PickChecks(Workspace a,Session t){
        Check(PlainSlice(TextSlice.Read(t,"./demo/nested/檔案.txt",9,Slice.First,0))=="workspace","read UTF-8 text file over SFTP");
        bool bad=false;
        try{TextSlice.Read(t,"./demo/nested/third.bin",123,Slice.First,0);}catch(IOException){bad=true;}
        Check(bad,"reject binary text preview");
        bool done=false,shown=false;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(140)};
        timer.Tick+=delegate{
            var win=Application.Current.Windows.Cast<Window>().FirstOrDefault(v=>v.IsVisible&&v.Owner==a.w);
            if(win==null)return;
            timer.Stop();done=true;shown=win.Title=="圖片預覽   ·   preview.png";
            File.AppendAllText("results.txt","Picked window "+win.Title+"\r\n");
            win.Close();
        };
        timer.Start();
        PostMessage(t.Handle,513,(IntPtr)13,(IntPtr)((104<<16)|366));
        PostMessage(t.Handle,514,(IntPtr)12,(IntPtr)((104<<16)|366));
        Pump(500);Check(!done&&!t.Files.Busy,"click in trailing whitespace skips last filename");
        t.Target.Follow=true;t.NextContext=DateTime.UtcNow.AddMinutes(1);
        PostMessage(t.Handle,513,(IntPtr)13,(IntPtr)((104<<16)|38));
        PostMessage(t.Handle,514,(IntPtr)12,(IntPtr)((104<<16)|38));
        Until(()=>done,"native Ctrl Shift left click");timer.Stop();
        t.Target.Follow=false;Check(shown,"native ls click uses OSC 7 and displays PNG");
        t.Target.Follow=true;done=shown=false;timer.Start();
        var imageCell=(IntPtr)((104<<16)|38);
        PostMessage(t.Handle,513,(IntPtr)9,imageCell);
        Pump(200);Check(!done&&!t.Files.Busy,"Ctrl press alone does not start preview");
        PostMessage(t.Handle,514,(IntPtr)8,imageCell);
        Until(()=>done,"native Ctrl-only click");timer.Stop();
        Check(shown,"automatic Ctrl click identifies file without Shift");
        done=shown=false;timer.Start();
        var miss=(IntPtr)((104<<16)|175);
        PostMessage(t.Handle,513,(IntPtr)9,miss);
        PostMessage(t.Handle,514,(IntPtr)8,miss);
        Pump(520);timer.Stop();
        Check(!done&&!t.Files.Busy,"unconfirmed Ctrl click never opens a path prompt");
        t.Target.Follow=false;
        // Hold the normal UI dispatcher off this one pick to inspect its native
        // payload directly. Do not open a browser or a real local service.
        t.Files.Busy=true;
        try{
            // Aim at the middle of the sixth row, clear of the boundary
            // with the next row now that the terminal has fixed margins.
            var linkCell=(IntPtr)((115<<16)|38);
            PostMessage(t.Handle,513,(IntPtr)9,linkCell);
            Pump(120);
            bool noUrl=false;
            try{Sftp.Operation(t.Engine,15,".","\b");}catch(IOException){noUrl=true;}
            Check(noUrl,"Ctrl URL is deferred until release");
            PostMessage(t.Handle,512,(IntPtr)9,(IntPtr)((115<<16)|200));
            PostMessage(t.Handle,514,(IntPtr)8,linkCell);
            Pump(150);noUrl=false;
            try{Sftp.Operation(t.Engine,15,".","\b");}catch(IOException){noUrl=true;}
            Check(noUrl,"dragging a URL never opens it");
            PostMessage(t.Handle,513,(IntPtr)9,linkCell);
            PostMessage(t.Handle,514,(IntPtr)8,(IntPtr)((115<<16)|38));
            Pump(350);
            var uri=WebAddress(FilePick.Decode(Sftp.Operation(t.Engine,15,".","\b")).Name);
            Check(uri!=null&&uri.IsLoopback&&uri.Port==8080&&uri.AbsolutePath=="/log","native Ctrl-click recognizes loopback URL");
            t.Target.Follow=true;
            PostMessage(t.Handle,513,(IntPtr)13,(IntPtr)((104<<16)|38));
            PostMessage(t.Handle,512,(IntPtr)1,(IntPtr)((104<<16)|210));
            PostMessage(t.Handle,514,IntPtr.Zero,(IntPtr)((104<<16)|210));
            Pump(220);
            var png=TerminalFile(t,Sftp.Operation(t.Engine,15,".","\u000e"),false);
            Check(png.Name=="preview.png"&&png.Remote=="/work/with space/preview.png","shell drag uses original cell and OSC 7");
            PostMessage(t.Handle,513,(IntPtr)9,imageCell);
            PostMessage(t.Handle,512,(IntPtr)9,(IntPtr)((104<<16)|210));
            PostMessage(t.Handle,514,(IntPtr)8,(IntPtr)((104<<16)|210));
            Pump(170);
            Check(TerminalFile(t,Sftp.Operation(t.Engine,15,".","\u0012"),false).Remote==png.Remote,
                "Ctrl-only shell drag and explicit drag resolve the same path");
            t.Target.Follow=false;
            File.WriteAllText("wrap.request","1");
            Until(()=>File.Exists("wrap.ready"),"wrapped URL delivered");
            Pump(300);
            string expected=File.ReadAllText("wrap.ready");
            for(int i=0;i<3;i++){
                var point=(IntPtr)(((115+21*i)<<16)|38);
                PostMessage(t.Handle,513,(IntPtr)9,point);
                PostMessage(t.Handle,514,(IntPtr)8,point);
                Pump(220);
                var token=FilePick.Decode(Sftp.Operation(t.Engine,15,".","\b")).Name;
                Check(token==expected&&WebAddress(token)!=null,"native Ctrl-click soft wrap row "+(i+1)+" stops at CRLF");
            }
            File.WriteAllText("pane.request","1");
            Until(()=>File.Exists("pane.ready"),"split link fixture");
            Pump(300);
            expected=File.ReadAllText("pane.ready");
            Func<string,byte[]> answer=value=>Encoding.ASCII.GetBytes("PW-URL-1 "+
                Convert.ToBase64String(Encoding.UTF8.GetBytes(value))+"\n");
            for(int i=0;i<3;i++){
                var point=(IntPtr)(((115+21*i)<<16)|38);
                PostMessage(t.Handle,513,(IntPtr)9,point);
                PostMessage(t.Handle,514,(IntPtr)8,point);
                Pump(220);
                var link=new PaneLink(Sftp.Operation(t.Engine,15,".","\f"));
                Check(link.Coordinates.All(c=>c==' '||Char.IsDigit(c))&&link.Confirmed(answer(expected)).AbsoluteUri==expected,
                    "split row "+(i+1)+" verifies full URL using only numeric coordinates");
                Check(link.Confirmed(answer(expected.Replace("example","changed")))==null&&
                    link.Confirmed(answer("https://other.org/"))==null&&link.Confirmed(new byte[0])==null,
                    "split link rejects changed, adjacent and unavailable replies");
                if(i>0)Check(link.Confirmed(answer(expected.Substring(0,(expected.Length-13)/2)))==null,
                    "hard break cannot extend into clicked continuation");
            }
            File.WriteAllText("file.request","1");
            Until(()=>File.Exists("file.ready"),"split file fixture");
            Pump(300);
            expected=File.ReadAllText("file.ready");
            string directory="/work/非作用中 pane",digest;
            using(var sha=System.Security.Cryptography.SHA256.Create())
                digest=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(expected))).Replace("-","").ToLowerInvariant();
            for(int i=0;i<3;i++){
                var point=(IntPtr)(((115+21*i)<<16)|38);
                PostMessage(t.Handle,513,(IntPtr)13,point);
                PostMessage(t.Handle,514,(IntPtr)12,point);
                Pump(220);
                var pane=new PaneFile(Sftp.Operation(t.Engine,15,".","\r"));
                var width=Int32.Parse(pane.Coordinates.Split(' ')[3]);
                var report="PW-FILE-1 "+(width*i)+" "+expected.Length+" "+digest+" "+
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(directory))+"\n";
                var verified=pane.Confirmed(Encoding.ASCII.GetBytes(report));
                PostMessage(t.Handle,516,(IntPtr)10,point);
                PostMessage(t.Handle,517,(IntPtr)8,point);
                Pump(175);
                var context=new PaneFile(Sftp.Operation(t.Engine,15,".",((char)25).ToString()));
                Check(context.Coordinates==pane.Coordinates&&context.Confirmed(Encoding.ASCII.GetBytes(report)).Name==expected,
                    "Ctrl right-click uses the exact wrapped file row "+(i+1));
                Check(pane.Coordinates.All(c=>c==' '||Char.IsDigit(c))&&verified.Name==expected&&
                    verified.PaneDirectory==directory&&FilePick.Line(verified.Name)==123&&
                    RemotePath(directory,FilePick.Suggest(verified.Name))==directory+"/"+expected.Split(':')[0],
                    "split file from clicked pane row "+(i+1)+" with line and column");
                Check(pane.Confirmed(Encoding.ASCII.GetBytes(report.Replace(digest,new string('0',64))))==null&&
                    pane.Confirmed(new byte[0])==null,"split file rejects changed text and missing reply");
                PostMessage(t.Handle,513,(IntPtr)13,point);
                PostMessage(t.Handle,512,(IntPtr)13,(IntPtr)((90<<16)|705));
                PostMessage(t.Handle,514,(IntPtr)12,(IntPtr)((90<<16)|705));
                Pump(180);
                var start=new PaneFile(Sftp.Operation(t.Engine,15,".","\u000f"));
                Check(start.Coordinates==pane.Coordinates&&start.Confirmed(Encoding.ASCII.GetBytes(report)).Name==expected,
                    "drag across split preserves pressed pane and wrapped row "+(i+1));
                PostMessage(t.Handle,513,(IntPtr)9,point);
                // Control released before the mouse: still a single click.
                PostMessage(t.Handle,514,IntPtr.Zero,point);
                Pump(150);
                var autoClick=new PaneFile(Sftp.Operation(t.Engine,15,".","\u0011"));
                Check(autoClick.Coordinates==pane.Coordinates&&autoClick.Confirmed(Encoding.ASCII.GetBytes(report)).Name==expected,
                    "Ctrl-only click recognizes split path row "+(i+1));
                PostMessage(t.Handle,513,(IntPtr)9,point);
                PostMessage(t.Handle,512,(IntPtr)9,(IntPtr)((90<<16)|705));
                PostMessage(t.Handle,514,(IntPtr)8,(IntPtr)((90<<16)|705));
                Pump(150);
                var autoDrag=new PaneFile(Sftp.Operation(t.Engine,15,".","\u0013"));
                Check(autoDrag.Coordinates==pane.Coordinates&&autoDrag.Confirmed(Encoding.ASCII.GetBytes(report)).PaneDirectory==directory,
                    "Ctrl-only drag keeps original pane row "+(i+1));
            }
            const string mapHeader="PW-MAP-1 1 2 @0 80 24\n";
            var singlePane=new PaneGrid(Encoding.ASCII.GetBytes(mapHeader+"%3 0 0 80 23 L2M=\n"));
            Check(singlePane.At(40,10).Directory=="/c","single pane relay target");
            string pairs=CompareLines("a\nb\nc","a\nadd\nb\nc");
            Check(pairs.Contains("+ 2   add")&&!pairs.Contains("- "),"compare aligns inserted lines");
            Check(CompareLines("same\none","same\ntwo").Contains("- 2   one"),"compare shows original line numbers");
            Check(CompareLines("one\r\ntwo","one\ntwo").Contains("文字相同"),"compare normalizes line breaks");
            Check(CompareLines(new string('\n',3000),new string('\n',3001)).Contains("依行號"),"compare bounds alignment memory");
            const string leftBox="%1 0 0 39 23 L2E=\n";
            var layout=new PaneGrid(Encoding.ASCII.GetBytes(mapHeader+leftBox+"%2 40 0 40 23 L2I=\n"));
            Check(layout.At(0,0).Directory=="/a"&&layout.At(38,22).Id=="%1"&&
                layout.At(40,0).Id=="%2"&&layout.At(79,22).Directory=="/b","remote copy pane edges");
            Check(layout.At(39,0)==null&&layout.At(42,23)==null&&layout.At(80,2)==null,
                "remote copy ignores divider, status and outside");
            var stacked=new PaneGrid(Encoding.ASCII.GetBytes(mapHeader+"%1 0 1 80 10 L2E=\n%2 0 12 80 12 L2I=\n"));
            Check(stacked.At(2,0)==null&&stacked.At(2,10).Id=="%1"&&stacked.At(2,11)==null&&
                stacked.At(2,23).Id=="%2"&&stacked.Digest!=layout.Digest,"remote copy stacked panes with top status");
            foreach(var invalidBox in new[]{"%2 38 0 40 23 L2I=", "%1 40 0 40 23 L2I=", "%2 40 0 41 23 L2I="}){
                bool refused=false;
                try{new PaneGrid(Encoding.ASCII.GetBytes(mapHeader+leftBox+invalidBox));}
                catch(InvalidDataException){refused=true;}
                Check(refused,"remote copy rejects invalid layout "+invalidBox);
            }
            var job=new PaneJob(layout,layout.At(40,0),new PaneItem[0]);
            job.Report("PW-MORE-1 scan 3 0 0 0");
            Check(job.Percent<0,"remote copy scan indicator");
            job.Report("PW-MORE-1 copy 3 1 1048576 4194304");
            Check(job.Percent==25&&job.Status.Contains("25%"),"remote copy byte progress");
            job.Report("PW-MORE-1 copy 4 3 0 0");
            Check(job.Percent==75,"remote copy empty directory progress");
            var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Check(DragName(used,"","log.txt",false)=="log.txt"&&
                DragName(used,"","LOG.TXT",false)=="LOG (2).TXT"&&
                DragName(used,"","log.txt",false)=="log (3).txt","drag name conflicts preserve extension");
            Check(DragName(used,"","log.txt",true)=="log.txt (2)"&&
                DragName(used,"",".hidden",false)==".hidden"&&
                DragName(used,"",".hidden",false)==".hidden (2)","folder and dotfile collision names");
            Check(DragName(used,"sub","log.txt",false)=="sub\\log.txt","names scoped per output folder");
            var origin=(IntPtr)((136<<16)|38);
            PostMessage(t.Handle,513,(IntPtr)13,origin);
            PostMessage(t.Handle,512,(IntPtr)13,(IntPtr)((136<<16)|39));
            Pump(120);
            bool absent=false;
            try{Sftp.Operation(t.Engine,15,".","\r");}catch(IOException){absent=true;}
            Check(absent,"no early preview on press or tiny movement");
            PostMessage(t.Handle,514,(IntPtr)12,origin);
            Pump(180);
            Check(new PaneFile(Sftp.Operation(t.Engine,15,".","\r")).Coordinates.Length>0,"small motion still previews on release");
            PostMessage(t.Handle,513,(IntPtr)13,origin);
            PostMessage(t.Handle,31,IntPtr.Zero,IntPtr.Zero);
            PostMessage(t.Handle,514,(IntPtr)12,origin);
            Pump(180);
            absent=false;
            try{Sftp.Operation(t.Engine,15,".","\r");}catch(IOException){absent=true;}
            Check(absent,"lost capture never previews");
            Check(FilePick.Reference("open \"資料夾/space file.txt\" next",12)=="資料夾/space file.txt",
                "quoted CJK path after joining");
        }finally{t.Files.Busy=false;}
    }
    static void FocusChecks(Workspace a,Session t){
        var ports=File.ReadAllLines("ports");
        var local=new Tunnel(false,ports[0],"127.0.0.1","18443");
        var reverse=new Tunnel(true,"19091","127.0.0.1",ports[1]);
        var denied=new Tunnel(true,"19092","127.0.0.1",ports[1]);
        foreach(string input in new[]{"0","65536","invalid"}){
            bool rejected=false;
            try{new Tunnel(true,input,"localhost","80");}catch(ArgumentException){rejected=true;}
            Check(rejected,"reject invalid listener port "+input);
        }
        Check(local.Apply(t,'+')==1,"open loopback IPv4 listener");
        bool failed=false;try{local.Apply(t,'+');}catch(IOException){failed=true;}
        Check(failed,"duplicate forwarding refused");
        var pending=new Tunnel(true,"19093","127.0.0.1",ports[1]);
        Check(pending.Apply(t,'+')==2&&pending.Apply(t,'?')==2,"delayed remote request");
        Check(pending.Apply(t,'-')==0&&pending.Apply(t,'?')==0,"cancel before server reply");
        File.WriteAllText("cancel-sent","ok");
        Check(reverse.Apply(t,'+')==2,"remote forward request pending");
        Until(()=>reverse.Apply(t,'?')==1,"server confirmed reverse forward");
        Check(denied.Apply(t,'+')==2,"request unapproved port on fixture");
        Until(()=>denied.Apply(t,'?')==0,"server refusal cleared remote rule");
        t.Tunnels.Add(local);t.Tunnels.Add(reverse);
        var plan=CapturePlan(t);
        Check(plan.Rules.Count==2&&local.Apply(t,'-')==0&&reverse.Apply(t,'-')==0,"capture active forward pair");
        t.Tunnels.Clear();Pump(220);
        var task=RestoreRules(t,t.Epoch,plan);Until(()=>task.IsCompleted,"reapply bidirectional forwarding preset");
        task.GetAwaiter().GetResult();
        Check(t.Tunnels.Count==2&&t.Tunnels.All(x=>!x.Pending),"both preset listeners restored");
        DialogCheck(a,()=>a.Tunnels(t),"forwarding");
        File.WriteAllText("listening","ok");
        Until(()=>File.Exists("sent"),"forwarded traffic through SSH");
        Check(local.Apply(t,'-')==0&&reverse.Apply(t,'-')==0,"stop both listeners without closing session");
        t.Tunnels.Clear();
        Check(GuiArguments(t.Target).EndsWith(" -l fixture -- 127.0.0.1")&&GuiArguments(t.Target).Contains("ssh -X "),"WSLg SSH launch parameters");
        Sftp.Run(t.Engine,Sftp.Put,"./preview.png","preview.png");
        var item=Sftp.Run(t.Engine,Sftp.List,".",null).Single(x=>x.Name=="preview.png");
        var frame=FetchPreview(t,item,"./preview.png");
        Check(frame.PixelWidth==267&&frame.PixelHeight==194&&frame.IsFrozen,"decode SFTP PNG from memory");
        bool shown=false;
        var watcher=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(160)};
        watcher.Tick+=delegate{
            var d=Application.Current.Windows.Cast<Window>().FirstOrDefault(x=>x.IsVisible&&x.Title.StartsWith("圖片預覽"));
            if(d==null)return;
            watcher.Stop();shown=true;d.Close();
        };
        watcher.Start();a.PreviewFile(t,item);
        Until(()=>shown&&!t.Files.Busy,"remote preview dialog opens and closes");
        item.Size=33554433;failed=false;try{FetchPreview(t,item,"./preview.png");}catch(IOException){failed=true;}
        Check(failed,"preview size bound");
        Check(!Viewable(new RemoteEntry{Name="link.png",Special=true})&&
              !Viewable(new RemoteEntry{Name="folder.jpg",Folder=true})&&
              !Viewable(new RemoteEntry{Name="image.txt"}),"do not preview links, folders or text");
        foreach(string ext in new[]{"bmp","gif","jpg","JPEG"}){
            string filename="preview."+ext;
            Sftp.Run(t.Engine,Sftp.Put,"./"+filename,filename);
            var remote=Sftp.Run(t.Engine,Sftp.List,".",null).Single(x=>x.Name==filename);
            var decoded=FetchPreview(t,remote,"./"+filename);
            Check(decoded.PixelWidth==267&&decoded.PixelHeight==194&&decoded.IsFrozen,"preview "+ext+" over SFTP");
        }
        Sftp.Run(t.Engine,Sftp.Put,"./broken.png","broken.png");
        var bad=Sftp.Run(t.Engine,Sftp.List,".",null).Single(x=>x.Name=="broken.png");
        failed=false;
        try{FetchPreview(t,bad,"./broken.png");}catch(NotSupportedException){failed=true;}
        catch(System.IO.FileFormatException){failed=true;}
        Check(failed,"reject corrupt image");
        Check(Sftp.Run(t.Engine,Sftp.List,".",null).Any(x=>x.Name=="preview.png"),"same SFTP session usable after corrupt image");
    }
    static void ExtraChecks(Workspace a,Session t){
        Check(Consent.Available(),"Windows Hello interop factory available (no verification request)");
        DialogCheck(a,a.ChooseTab,"tabs");
        var data=BackupBytes();var restored=Recover(data);
        Check(restored.Sites.Count==2&&restored.Sites[0].Favorite&&restored.Windows.Count==1,"DPAPI settings and saved layout round trip");
        bool bad=false;data[data.Length/2]^=1;
        try{Recover(data);}catch(Exception){bad=true;}
        Check(bad,"reject modified encrypted backup");
        bad=false;
        File.WriteAllBytes("unsigned-test.zip",new byte[]{80,75,3,4});
        try{VerifyPackage("unsigned-test.zip",new string('A',64));}catch(InvalidDataException){bad=true;}
        Check(bad,"reject unsigned package");
        var history=System.Text.Encoding.Unicode.GetString(Sftp.Operation(t.Engine,Sftp.History));
        Check(history.Contains("SSH local test"),"read scrollback without clipboard");
        var cpu=Metrics(SafeLines(Sftp.Operation(t.Engine,Sftp.Inspect)));
        Check(cpu.Count==4&&Math.Abs(cpu["CPU"]-60)<.1&&cpu["GPU"]==41&&cpu["記憶體"]==50,"CPU, RAM, GPU and storage via SSH exec");
        foreach(int op in new[]{12,14,16,17,18,19,21,22,25,26,27,33}){
            bool rejected=false;
            try{Sftp.Operation(t.Engine,op);}catch(IOException){rejected=true;}
            Check(rejected,"retired operation rejected "+op);
        }
        Sftp.Operation(t.Engine,Sftp.Paste,".","pwd");
        bad=false;try{Sftp.Operation(t.Engine,Sftp.Paste,".","pwd\n");}catch(IOException){bad=true;}
        Check(bad,"single-line snippets and native newline rejection");
        var watcher=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        watcher.Tick+=delegate{
            var d=Application.Current.Windows.Cast<Window>().FirstOrDefault(x=>x.IsVisible&&x.Title=="新增遠端資料夾");
            if(d==null)return;
            watcher.Stop();
            var root=(System.Windows.Controls.DockPanel)d.Content;
            var page=(System.Windows.Controls.StackPanel)root.Children[1];
            page.Children.OfType<System.Windows.Controls.TextBox>().Single().Text="demo-測試";
            var footer=(System.Windows.Controls.StackPanel)root.Children[0];
            var send=(System.Windows.Controls.Button)footer.Children[1];
            send.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
        watcher.Start();a.Btn("MakeFolder").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Until(()=>!t.Files.Busy,"create remote folder via dialog");
        Check(t.Files.Entries.Any(x=>x.Name=="demo-測試"&&x.Folder),"remote folder appears after refresh");
        Directory.CreateDirectory("demo/nested");Directory.CreateDirectory("demo/empty");
        File.WriteAllBytes("demo/nested/檔案.txt",System.Text.Encoding.ASCII.GetBytes("workspace"));
        File.WriteAllBytes("demo/nested/third.bin",new byte[123]);
        a.UploadTree(t,new[]{Path.GetFullPath("demo")});
        Until(()=>!t.Files.Busy,"recursive upload completed");
        Check(!t.Files.Error,"recursive upload "+t.Files.Note);
        var folder=t.Files.Entries.Single(x=>x.Name=="demo"&&x.Folder);
        var tree=RemoteTree(t,new[]{folder});
        Check(tree.Length==5,"folder plan includes nested and empty directories");
        var dest=Directory.CreateDirectory("folder-download").FullName;
        TransferTree(t,tree,dest);
        Check(Directory.Exists(Path.Combine(dest,"demo/empty"))&&Digest("demo/nested/檔案.txt")==Digest(Path.Combine(dest,"demo/nested/檔案.txt")),"recursive download SHA-256 and empty folder");
        var deep=Path.Combine(dest,new string('a',106),new string('b',106),"子目錄");
        Directory.CreateDirectory(LocalIO(deep));
        string far=Path.Combine(deep,"下載.txt");
        Sftp.Run(t.Engine,Sftp.Get,"./demo/nested/檔案.txt",far);
        Check(far.Length>260&&File.ReadAllText(LocalIO(far))=="workspace","SFTP download to long local path");
        bad=false;try{Sftp.Operation(t.Engine,Sftp.Mkdir,"./demo");}catch(IOException){bad=true;}
        Check(bad,"remote folder collision stops transfer");
        ShellCopy(t,new[]{folder});
        var original=t.Files.Directory;
        t.Files.Directory="/unrelated";
        var dragRoot=new RemoteEntry{Name="demo",Folder=true,Remote="./demo"};
        try{
            ShellCopy(t,new[]{dragRoot},true);
            Check(t.Files.Directory=="/unrelated","folder drag never navigates SFTP");
            var loose=new RemoteEntry{Name="third.bin",Remote="./demo/nested/third.bin",Size=123};
            using(var drag=new RemoteDrag(t,2,m=>new[]{dragRoot,loose},()=>true)){
                var entries=drag.Manifest.Result;
                Check(entries.Length==6&&entries.Last().Remote==loose.Remote&&entries.Last().Relative==loose.Name,
                    "batch descriptors include a loose file and a recursive folder");
                Check(!drag.Requested&&drag.QueryContinueDrag(true,1)==0x40101&&drag.UserCancelled,
                    "Esc cancels the whole batch before any stream");
            }
            using(var drag=new RemoteDrag(t,2,m=>{m.Stopped=true;m.Check();return null;},()=>true)){
                try{drag.Manifest.Wait();}catch(AggregateException){}
                Check(drag.UserCancelled&&drag.Manifest.IsCanceled&&!drag.Requested,
                    "batch stop during validation is cancellation, not failure");
            }
            using(var drag=new RemoteDrag(t,System.Threading.Tasks.Task.FromResult(dragRoot),()=>true)){
                var entries=drag.Manifest.Result;
                Check(entries.Any(f=>f.Relative==@"demo\nested\檔案.txt")&&!drag.Requested,
                    "folder descriptors are prepared before reading any file");
                Check(drag.QueryContinueDrag(true,1)==0x40101&&drag.UserCancelled&&!drag.Requested,
                    "Esc after listing cancels without transferring file data");
            }
            using(var meter=new FolderDragProgress(t.Files,()=>false)){
                var file=new RemoteEntry{Relative=@"test\file",Size=400};
                meter.Ready(new[]{file});meter.Update(0,file,100);
                meter.Update(0,file,50);meter.Update(0,file,100);
                Check(t.Files.Progress.StartsWith("25%"),"repeated reads do not double-count progress");
                meter.Stopped=true;bool stopped=false;
                try{meter.Update(0,file,200);}catch(OperationCanceledException){stopped=true;}
                Check(stopped,"stop interrupts active folder copy");
            }
            using(var meter=new FolderDragProgress(t.Files,()=>true)){
                bool stopped=false;
                try{RemoteTree(t,new[]{dragRoot},meter);}catch(OperationCanceledException){stopped=true;}
                Check(stopped,"stop interrupts recursive directory listing");
            }
        }finally{t.Files.Directory=original;t.Files.Progress="";}
    }
    static void Checks111(Workspace a,string dir){
        a.Field("Host").Text="test@build.local:2201";
        Check(a.Read().Endpoint=="test@build.local:2201","quick address with user and port");
        a.Field("Host").Text="ssh://qa@[::1]:2222";
        Check(a.Read().Endpoint=="qa@[::1]:2222","bracketed IPv6 with SSH prefix");
        foreach(string invalid in new[]{"bad@user@host","user:pass@host","test:70000","test:0","test:22/path","[bad]:22","-cmd","a b","user@host:22;id"}){
            bool caught=false;
            try{a.Field("Host").Text=invalid;a.Read();}catch(ArgumentException){caught=true;}
            Check(caught,"rejected invalid quick address "+invalid);
        }
        a.Field("Port").Text="443";a.Field("Host").Text="example:2200";
        bool conflict=false;try{a.Read();}catch(ArgumentException){conflict=true;}
        Check(conflict,"no silent port override");
        a.Edit(null);
        int skipped=0;
        var sites=OpenSshSites("Host edge\n HostName proxy.test\n Port 2222\nHost gpu build\n HostName=build.test\n ProxyJump edge\nHost ignored\nProxyCommand false\nHost *\n User qa\n Port 22",ref skipped);
        Check(sites.Count==3&&skipped==1&&sites[0].Port==2222&&sites[2].Endpoint=="qa@build.test:22"&&
            Route(sites[2],sites)[0].Name=="edge","import literal aliases, global defaults, no command execution");
        var merged=NewSites(sites,new List<Site>{sites[0]},ref skipped);
        Check(merged.Count==0&&skipped==4,"collision never redirects a jump");
        bool blocked=false;try{OpenSshSites("Include hidden\nHost demo",ref skipped);}catch(InvalidDataException){blocked=true;}
        Check(blocked,"unsupported include does not cause direct fallback");
        Check(Imported("demo","example.org","guest","22",@"C:\ssh\local.ppk","PuTTY").KeyFile.EndsWith(".ppk"),"PPK path round trip");
        var named=sites[0];named.Highlight=true;named.HighlightWords="PASS,TODO";
        var sample=new Catalog(Path.Combine(dir,"imported"));
        sample.Replace(sites);sample.Load();
        Check(sample.All[0].Highlight&&sample.All[0].HighlightWords=="PASS,TODO"&&!sample.All[1].Highlight,"per-site highlighting settings");
        named.HighlightWords=".*";blocked=false;try{named.Check();}catch(ArgumentException){blocked=true;}
        Check(blocked,"no regex in display rules");
        Check(Thumbnail("0\n1\n2\n3\n4\n5\n6\n7\n8\n").StartsWith("1\n")&&CycleIndex(0,2,true)==1&&
            CycleIndex(1,2,false)==0,"thumbnail bound and reverse wrapping");
        var deep=Path.Combine(dir,new string('a',100),new string('b',100),new string('c',75));
        Directory.CreateDirectory(LocalIO(deep));
        var samplePath=LocalIO(Path.Combine(deep,"text.txt"));File.WriteAllText(samplePath,"ok");
        Check(samplePath.Length>260&&File.ReadAllText(samplePath)=="ok","long local file path");
    }
    static int ProfileChecks(Workspace a,string[] args){
        string id=File.ReadAllText("profile-id");
        foreach(var bad in new[]{"Default%20Settings","..\\escape","bad%0Aname","%ZZ","%00","%41","a\\b","%2E%2E\\other"}){
            bool rejected=false;
            try{ProfileName(bad);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"reject non-canonical or unsafe profile ID");
        }
        a.Edit(null);
        a.Field("Host").Text="127.0.0.1";a.Field("User").Text="fixture";a.Field("Port").Text=args[2];
        shareNewProfiles=true;
        a.Field("Alias").Text=ProfileName(id)+"-new";a.SaveSite();
        var created=db.All.Single();
        Check(created.Profile==id+"-new"&&created.Endpoint=="fixture@127.0.0.1:"+args[2]&&
              !created.LegacyArrows,"ordinary save creates native PuTTY profile");
        db.Update(created,null);
        var collision=new Site{Name=created.Name,Host="127.0.0.2",Port=22,User="different"};
        bool blocked=false;try{CreateProfile(collision);}catch(IOException){blocked=true;}
        Check(blocked&&NativeSite(created).Endpoint==created.Endpoint,"same name cannot overwrite native session");
        a.Edit(NativeSite(created));
        Check(a.Btn("Delete").Visibility==Visibility.Visible&&(string)a.Btn("Delete").Content=="刪除 PuTTY 站台",
              "native-only site has a delete action");
        a.DeleteSite();
        Check(NativeSite(created).Endpoint==created.Endpoint,"declining deletion preserves native profile");
        a.DeleteSite();
        bool gone=false;try{NativeSite(created);}catch(IOException){gone=true;}
        Check(gone&&a.editing==null&&!a.draft.Linked,"confirmed native-only removal clears editor");
        a.Edit(null);
        a.Field("Host").Text="127.0.0.1";a.Field("User").Text="fixture";a.Field("Port").Text=args[2];
        a.OpenConfigured();
        Check(a.configuring!=null,"workstation prefills native editor");
        File.WriteAllText("config",a.configuring.Id.ToString());
        Until(()=>a.active!=null&&a.active.Docked&&File.Exists("ready0"),"saved native tab connected");
        var first=a.active;
        CheckDockedFrame(first,"profile login");
        Check(first.Target.Profile==id&&!first.Target.NativeConfig&&first.Target.User=="fixture"&&
              first.Target.Name==ProfileName(id)&&!first.Target.LegacyArrows,"saved PuTTY SSH profile bound by escaped name");
        var view=NativeSite(first.Target);
        nativeSites.Add(view);
        a.Edit(view);
        Check(a.Field("Host").IsReadOnly&&a.Field("Port").IsReadOnly&&a.Field("User").IsReadOnly,"native connection values read-only");
        DialogCheck(a,a.Advanced,"linked-preferences");
        a.Field("Alias").Text="Workstation alias";a.draft.Favorite=true;
        a.SaveSite();
        Check(SiteList().Count()==1&&db.All.Single().Profile==id,"one row for native profile and workspace alias");
        a.Select(first);a.Remember(false);
        var saved=Saved();
        Check(saved.Single().Tabs.Single().Profile==id,"workspace keeps native reference");
        File.WriteAllText("change","ready");
        Until(()=>File.Exists("changed"),"native settings changed after first login");
        a.DuplicateTab(first);
        var second=a.active;
        Check(second!=first&&second.Target.Profile==id&&second.Target.LegacyArrows&&second.Target.Favorite&&
              second.Target.Name=="Workstation alias"&&second.Target.Paste==1,"duplicate reads updated keyboard, preferences and paste cap");
        File.WriteAllText("pid1",second.Engine.Id.ToString());
        Until(()=>second.Docked&&File.Exists("ready1"),"duplicate logged in using saved proxy");
        CheckDockedFrame(second,"duplicate");
        a.CloseEngine(first);Until(()=>a.tabs.Count==1,"old connection closed");
        a.Reconnect(second);
        Check(a.active!=second&&a.tabs.Count==2,"reconnect retains original until verified");
        var pending=a.active;
        Until(()=>pending.Docked&&Phase(pending)<7,"replacement still unauthenticated");
        Until(()=>File.Exists("interrupt"),"replacement reached proxy");
        pending.Engine.Kill();
        Until(()=>a.tabs.Count==1&&a.active==second&&Phase(second)==7,"interrupted login preserves source");
        File.WriteAllText("again","ready");
        Until(()=>File.Exists("next"),"prepare fresh authentication");
        a.Reconnect(second);var third=a.active;
        Check(third!=second&&third.Target.Profile==id&&third.Engine.Id!=second.Engine.Id,"reconnect opens separate native session");
        File.WriteAllText("pid2",third.Engine.Id.ToString());
        Until(()=>third.Docked&&File.Exists("ready2")&&a.tabs.Count==1&&a.active==third,"successful reconnect replaces one tab");
        CheckDockedFrame(third,"reconnect");
        a.CloseEngine(third);Until(()=>a.tabs.Count==0,"close before restore");
        a.Restore();var last=a.active;
        Check(last.Target.Profile==id&&last.Target.LegacyArrows&&last.Target.Paste==1,"restore reloads saved settings by reference");
        File.WriteAllText("pid3",last.Engine.Id.ToString());
        Until(()=>last.Docked&&File.Exists("ready3"),"restored connection reached fixture");
        a.ToggleFiles(true);
        Until(()=>last.Files.Loaded&&!last.Files.Busy,"SFTP on restored native connection");
        CheckDockedFrame(last,"workspace restore and SFTP");
        Check(last.Files.Directory=="."&&last.Files.Entries.Any(x=>x.Name=="readme.txt"),"restored SFTP at home");
        a.ToggleFiles(false);a.Remember(false);
        Check(!TfliteHeader(new byte[]{8,0,0,0,84,70,76,51},8),"truncated model keeps hex preview");
        var modelTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        modelTimer.Tick+=delegate{
            var dialog=a.w.OwnedWindows.Cast<Window>().FirstOrDefault(v=>v.IsVisible&&v.Title=="TFLite 模型預覽");
            if(dialog==null)return;
            modelTimer.Stop();
            ChildrenOf<Button>(dialog).Single(x=>Convert.ToString(x.Content)=="用 Netron 預覽")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        modelTimer.Start();
        var modelTask=a.OpenRemote(a.w,last,last.Epoch,"./reports/demo.tflite");
        Until(()=>modelTask.IsCompleted,"TFLite preview closed after opening viewer");
        modelTask.GetAwaiter().GetResult();
        Check(!last.Files.Busy&&File.Exists("netron-url")&&last.Files.Directory==".","SFTP Netron launch leaves home and channel intact");
        Until(()=>File.Exists("netron-ok"),"Netron rendered local model in Edge");
        var xml=File.ReadAllText(db.LayoutPath);
        Check(!xml.Contains("QA_PRIVATE_MARKER")&&!xml.Contains("<KeyFile")&&!xml.Contains("<LegacyArrows")&&
              !xml.Contains("<Agent>"),"no proxy secret or native settings copy in workspace");
        a.OpenProfile(last.Target);
        File.WriteAllText("edit",a.configuring.Id.ToString());
        Until(()=>a.configuring==null,"dismiss saved profile editor");
        Check(a.tabs.Count==1,"cancel editor keeps live connection");
        a.Edit(db.All.Single());
        Check(a.draft.Profile==id,"delete target is the fixture only");
        a.DeleteSite();
        Check(db.All.Count==0&&!SiteList().Any(x=>x.Profile==id),"native profile and linked preferences removed");
        bool missing=false;try{ResolveLayouts(Saved(),false);}catch(IOException){missing=true;}
        Check(missing&&a.tabs.Count==1&&Phase(last)==7,"no fallback for missing profile, running connection unaffected");
        a.CloseEngine(last);Until(()=>a.tabs.Count==0,"close restored session");
        File.AppendAllText("results.txt","DONE\r\n");
        return 0;
    }
    static int RunChecks(Application app) {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        AppDomain.CurrentDomain.UnhandledException+=delegate(object sender,UnhandledExceptionEventArgs e){File.WriteAllText("error.txt",e.ExceptionObject.ToString());};
        var args=Environment.GetCommandLineArgs();
        string dir=Path.Combine(Environment.CurrentDirectory,"profiles-"+Guid.NewGuid().ToString("N"));
        db=new Catalog(dir);
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        File.WriteAllText("results.txt","Windows native UI test\r\n");
        Workspace a=OpenWindow();
        try {
            if(args.Length==3&&args[1]=="113")return ProfileChecks(a,args);
            Check(!Chords("65=117;80=120").ContainsKey('A')&&Chords("65=117;80=120")['P']==120,"old AI key ignored, other shortcuts retained");
            for(int mode=0;mode<=7;mode++){
                var xml="<Site><Name>demo</Name><Host>localhost</Host><User>fixture</User><Launch>"+mode+"</Launch></Site>";
                var migrated=(Site)new System.Xml.Serialization.XmlSerializer(typeof(Site)).Deserialize(new StringReader(xml));
                Check(migrated.Arguments().EndsWith(" 1 0"),"legacy launch "+mode+" becomes a plain shell");
            }
            a.w.Width=1140;a.w.Height=760;
            Check(a.Text("ReleaseLabel").Text.EndsWith(typeof(Workspace).Assembly.GetName().Version.ToString(3)),"home shows current release version");
            Snapshot(a,"empty");
            Checks111(a,dir);
            a.draft.Paste=2;
            a.Field("Host").Text="localhost";
            Check(a.draft.Paste==1,"changing destination resets automatic image permission");
            a.Field("Host").Text="host -proxycmd";bool blocked=false;
            try{a.Read();}catch(ArgumentException){blocked=true;}
            Check(blocked,"reject malformed host and command arguments");
            a.Field("Host").Text="127.0.0.1";a.Field("User").Text="fixture";
            a.Field("Alias").Text="資料分析";a.Field("Port").Text=args[1];
            a.draft.Group="平台工程";a.draft.Favorite=true;a.draft.Accent=1;
            a.draft.Highlight=true;a.draft.HighlightWords="PASS,BUILD";a.draft.Snippets="pwd\nls -la";a.draft.Bookmarks="/work/rtl";a.SaveSite();
            a.Edit(null);a.Field("Host").Text="127.0.0.1";a.Field("User").Text="fixture";
            a.Field("Alias").Text="Build Server";a.Field("Port").Text=args[2];a.draft.Group="開發環境";a.draft.Accent=2;a.draft.LegacyArrows=true;a.SaveSite();
            Check(db.All.Count==2,"save two profiles");
            var loaded=new Catalog(dir);loaded.Load();
            Check(loaded.All.Count==2&&loaded.All[0].Bookmarks=="/work/rtl"&&loaded.All[1].Paste==1,"reload profiles and independent preferences");
            Check(!loaded.All[0].LegacyArrows&&loaded.All[1].LegacyArrows,"per-site legacy arrow opt-out saved");
            a.Field("Search").Text="bUiLd";
            Check(a.Text("Count").Text=="1","site filter");
            a.Field("Search").Clear();a.Edit(db.All[0]);
            a.w.Width=990;a.w.Height=658;Snapshot(a,"sites");
            DialogCheck(a,a.Advanced,"advanced");DialogCheck(a,a.Preferences,"settings");
            a.Field("Search").Text="開發環境";Check(a.Text("Count").Text=="1","group filter");
            a.Field("Search").Clear();
            a.w.Width=850;a.w.Height=594;Snapshot(a,"small");a.w.Width=1140;a.w.Height=760;
            var duplicate=loaded.All[0].Copy();blocked=false;
            try{loaded.Update(null,duplicate);}catch(InvalidOperationException){blocked=true;}
            Check(blocked,"duplicate names protected");
            var isolation=new Catalog(Path.Combine(dir,"conflict"));
            isolation.Update(null,duplicate);
            var stale=new Catalog(Path.Combine(dir,"conflict"));stale.Load();
            var another=loaded.All[1].Copy();
            isolation.Update(null,another);
            blocked=false;
            try{stale.Update(stale.All[0],null);}catch(InvalidOperationException){blocked=true;}
            var fresh=new Catalog(Path.Combine(dir,"conflict"));fresh.Load();
            Check(blocked&&fresh.All.Count==2,"other window edits preserved on stale site save");
            var oldDir=Directory.CreateDirectory(Path.Combine(dir,"upgrade")).FullName;
            File.WriteAllText(Path.Combine(oldDir,"sites.xml"),"<ArrayOfSite><Site><Name>old</Name><Host>127.0.0.1</Host><User>fixture</User><Port>22</Port></Site></ArrayOfSite>");
            var upgrade=new Catalog(oldDir);upgrade.Load();
            Check(upgrade.All.Count==1&&!upgrade.All[0].LegacyArrows&&upgrade.All[0].Paste==1&&upgrade.All[0].ImageDir=="/tmp","old site record defaults and paste confirmation");
            bool pictures=File.Exists("synthetic.png");
            if(pictures){db.All[0].Paste=2;db.All[1].Paste=0;}
            a.Open(db.All[0]);Session first=a.active;
            File.WriteAllText("pid1",first.Engine.Id.ToString());
            Until(()=>first.Docked && File.Exists("ready1"),"first SSH tab docked");
            Check(!a.RailOpen&&a.Get<System.Windows.Controls.ColumnDefinition>("RailCol").ActualWidth==0,"first connection frees sidebar space");
            Pump(250);
            Check(!a.Get<System.Windows.Controls.Border>("HeaderBar").IsVisible&&!a.Get<System.Windows.Controls.Border>("FooterBar").IsVisible&&
                  Math.Abs(a.pane.ActualHeight-((FrameworkElement)a.w.Content).ActualHeight)<1,"terminal uses full client height");
            CheckDockedFrame(first,"first connection");
            first.Files.Busy=true;
            a.ToggleFiles(true);
            Check(first.Files.Open&&!first.Files.Loaded,"SFTP requested while another operation owns the channel");
            first.Files.Busy=false;
            Until(()=>first.Files.Loaded&&!first.Files.Busy&&a.Entries.IsEnabled,"pending SFTP channel is ready");
            Check(first.Files.Loaded&&!first.Files.Busy&&a.Entries.IsEnabled&&a.Entries.Items.Count>=3&&
                first.Files.Entries.Any(x=>x.Name=="readme.txt"),"pending SFTP lists home after channel becomes idle");
            a.ToggleFiles(false);first.Files.Loaded=false;
            if(pictures)Snapshot(a,"terminal");
            Check(Phase(first)==7,"native SSH session stage");
            DialogCheck(a,()=>a.ConnectionInfo(first),"phase");
            DialogCheck(a,a.ImportSites,"import");
            Checks18(a,first);
            Stroke(first,37,0x14b,false,true);
            Stroke(first,'P',25,true,true);
            Until(()=>a.popup!=null&&a.popup.IsOpen,"native Ctrl+Shift+P opens management");
            Check(!a.popup.Items.OfType<MenuItem>().Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x.Header.ToString(),"AI 工作|tmux|Herdr|待處理工作|Git")),"no retired management commands");
            Check(a.popup.Items.Count==5,"minimal five-item menu");
            if(pictures)Snapshot(a,"menu");
            var views=(MenuItem)a.popup.Items[1];
            views.IsSubmenuOpen=true;Pump(180);
            Check(views.IsSubmenuOpen&&((MenuItem)views.Items[2]).IsVisible,"nested split commands visible");
            views.IsSubmenuOpen=false;
            a.popup.IsOpen=false;Pump(200);
            Check(a.popup==null&&!a.RailOpen,"close menu keeps full terminal");
            SendMessage(new System.Windows.Interop.WindowInteropHelper(a.w).Handle,0x112,(IntPtr)ManagementCommand,IntPtr.Zero);
            Until(()=>a.popup!=null&&a.popup.IsOpen,"title bar management entry");
            a.popup.IsOpen=false;Pump(200);
            Checks19(a,first);
            Stroke(first,'B',48,true,true);Pump(250);
            Check(a.RailOpen&&a.Get<System.Windows.Controls.ColumnDefinition>("RailCol").ActualWidth==248,"Ctrl+Shift+B shows connection sidebar");
            db.All[1].KeyMap="80=120";a.Open(db.All[1]);Session second=a.active;
            File.WriteAllText("pid2",second.Engine.Id.ToString());
            Until(()=>second.Docked && File.Exists("ready2"),"second SSH tab docked");
            a.switchOrigin=second;a.switchTarget=first;a.DrawSwitch();Pump(340);
            Check(a.switchPopup.IsOpen&&a.active==second,"held switch overlay leaves original tab active");
            Check(ChildrenOf<TextBlock>(a.switchPopup.Child).Any(v=>v.Text.Contains("SSH local test")),"thumbnail includes live terminal contents");
            a.FinishSwitch(true);Check(a.active==first&&a.switchPopup==null,"committing switch selects previewed tab");
            a.Select(second);Pump(150);
            Stroke(second,120,67);Until(()=>a.popup!=null&&a.popup.IsOpen,"native F9 opens remapped menu");
            a.popup.IsOpen=false;Pump(200);
            Sftp.Operation(second.Engine,36);Stroke(second,120,67);
            Check(a.popup==null,"pass next F9 to PuTTY");
            Stroke(second,37,0x14b,false,true);
            Stroke(second,9,15,true);Check(a.active==first&&a.RailOpen,"terminal Ctrl+Tab preserves sidebar choice");
            a.Btn("Rail").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Pump(250);Check(!a.RailOpen&&a.Text("RailLabel").Text=="連線","collapse via toolbar and retain reopen control");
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
            Stroke(first,'G',34,true,true);
            FeatureChecks(a,first,second);
            HubChecks(a,first,second);
            b.Remember(false);var dual=Saved();
            Check(dual.Count==2&&dual.All(x=>x.Tabs.Count==1),"persist two windows with independent session lists");
            b.Drop(second,a,0);Pump(250);
            Check(b.tabs.Count==0&&a.active==second&&a.tabs.Count==2&&Terminal.Owns(first)&&Terminal.Owns(second),"move back without reconnecting");
            b.w.Close();a.w.Width=911;a.w.Height=670;Pump(300);
            TransferFeatureChecks(a,first,second);
            Check(Terminal.Owns(second),"resize terminal");
            CheckDockedFrame(second,"window move and resize");
            Stroke(second,'D',32);
            a.Command(1);Stroke(first,'E',18);
            a.w.Width=1320;a.w.Height=760;
            Check(!a.RailOpen,"sidebar stays collapsed after move");
            a.Divide(false);Pump(400);
            CheckDockedFrame(first,"left split");CheckDockedFrame(second,"right split");
            Check(a.Split&&a.side.Active==second&&a.pane.Active==first&&a.side.ActualWidth>200&&a.side.ActualWidth<a.w.Width*.6,"side by side native terminals");
            Check(PostMessage(second.Handle,513,(IntPtr)1,(IntPtr)0x00200020)&&PostMessage(second.Handle,514,IntPtr.Zero,(IntPtr)0x00200020),"mouse down/up to second native terminal");
            Pump(350);Check(a.active==second,"native click switches active split");
            a.Divide(true);a.Arrange(.4);Pump(350);
            CheckDockedFrame(first,"top split");CheckDockedFrame(second,"bottom split");
            Check(a.side.ActualHeight>100&&a.pane.ActualHeight<a.side.ActualHeight&&a.side.ActualWidth>800,"horizontal splitter sizing");
            a.Drop(second,a,2);Check(a.tabs[0]==first&&a.tabs[1]==second,"drag insertion index moves across neighbor");
            a.Remember(false);var layout=Saved();
            var extra=new Session(first.Target.Copy(),first.Engine);
            extra.Target.RememberLocation=true;extra.Files.Open=true;extra.Files.Directory="/work/私人 目錄";
            extra.LocalMouse=true;extra.RemotePriority=true;
            extra.LastPoint=Convert.ToBase64String(Encoding.UTF8.GetBytes(extra.Files.Directory))+":desk";
            var state=new WindowLayout{Tabs=new List<Site>{extra.Target},Context=PackContext(new List<Session>{extra})};
            var recoveredPlan=UnpackContext(state).Single();
            Check(!state.Context.Contains(extra.LastPoint)&&recoveredPlan.Point==extra.LastPoint&&
                PointLabel(extra.Target,recoveredPlan).Contains(extra.Files.Directory),"encrypted per-tab remote position round trip");
            var restored=new Session(extra.Target.Copy(),extra.Engine);ApplyContext(restored,recoveredPlan,false);
            Check(restored.Files.Directory==extra.Files.Directory&&restored.Files.Open&&restored.Files.PendingOpen&&
                restored.ApplyModes&&restored.LocalMouse&&restored.RemotePriority,"restore SFTP and terminal modes");
            extra.Target.TmuxSession="fixed-1";Check(StartPoint(extra.Target)==":fixed-1","explicit session takes priority");
            Check(!ValidPoint(":")&&!ValidPoint(":bad;echo")&&!ValidPoint(":-x")&&!ValidPoint(":a:b")&&
                !ValidPoint("Li4vYQ==:")&&!ValidPoint("%%%:"),"reject invalid workspace locations");
            state.Context=state.Context.Substring(4);
            bool damaged=false;try{UnpackContext(state);}catch(IOException){damaged=true;}
            Check(damaged,"reject damaged protected workspace before opening tabs");
            state.Context="";Check(UnpackContext(state).Single()==null,"legacy workspace without location");
            Check(Deserialize<Archive>(PortableSettings()).Windows.Single().Context==""&&Saved().Single().Context!="",
                "portable settings omit Windows account context without modifying the saved layout");
            SnapshotTick();
            Check(snapshot!=null&&snapshot.Read<List<WindowLayout>>().Single().Selected==1&&
                !Encoding.UTF8.GetString(File.ReadAllBytes(snapshot.FileName)).Contains("WindowLayout"),"crash snapshot encrypted independently");
            bool busy=false;
            try{using(var ignored=new LocalRecord(CrashDir,snapshot.FileName)){}}
            catch(IOException){busy=true;}
            Check(busy,"other instance cannot open live recovery state");
            string crash=snapshot.FileName;FinishRecovery();
            Check(!File.Exists(crash),"orderly exit discards only crash state");
            var draftNote=new EditJournal(first,"/demo/草稿.txt",new string('a',64));
            draftNote.Store(Encoding.UTF8.GetBytes("僅本機"));draftNote.Dispose();
            using(var file=new LocalRecord(DraftDir,LocalRecord.List(DraftDir).First())){
                var restoredDraft=ReadDraft(file,first);
                Check(LocalText(restoredDraft.Content)=="僅本機"&&restoredDraft.Path=="/demo/草稿.txt","draft recovery round trip");
                bool wrong=false;try{ReadDraft(file,second);}catch(InvalidDataException){wrong=true;}
                Check(wrong,"other host cannot restore draft");file.Delete();
            }
            Check(layout.Count==1&&layout[0].Selected==1&&layout[0].First==0&&layout[0].Second==1&&layout[0].Stacked&&Math.Abs(layout[0].Ratio-.4)<.01,"persist split, active tab, order and ratio");
            var safe=File.ReadAllBytes(db.LayoutPath);
            File.WriteAllText(db.LayoutPath,"<!DOCTYPE x [<!ENTITY x 'x'>]><x/>");
            bool invalid=false;try{Saved();}catch(Exception){invalid=true;}
            Check(invalid,"reject DTD in workspace");
            File.WriteAllBytes(db.LayoutPath,safe);
            a.Select(first);a.ToggleFiles(true);
            Until(()=>!first.Files.Busy,"SFTP list completed");
            Check(first.Files.Loaded&&a.Entries.Items.Count==5&&first.Files.Entries.Any(x=>x.Name=="queue17.bin")&&
                  first.Files.Entries.Any(x=>x.Name=="retry16.bin"&&x.Size==1048909)&&first.Files.Entries[0].Folder,
                  "SFTP parsed folders, UTF8, attributes, retry file, rejected unsafe names "+first.Files.Note);
            a.ToggleFiles(false);
            double previousWidth=a.w.Width;
            a.w.Width=911;a.ToggleRail();Pump(220);
            var origin=a.pane.PointToScreen(new Point());
            var bounds=a.w.RestoreBounds;
            var wide=a.pane.ActualWidth;
            var ink=SendMessage(first.Handle,0x802F,IntPtr.Zero,IntPtr.Zero);
            for(int pass=0;pass<4;pass++){
                bool opening=pass%2==0;
                a.ToggleFiles(opening);Pump(160);
                Check(a.RailOpen&&a.pane.PointToScreen(new Point())==origin&&a.w.RestoreBounds==bounds&&
                      a.Split&&Math.Abs(a.Ratio()-.4)<.01&&
                      (opening?a.pane.ActualWidth<wide:a.pane.ActualWidth==wide),
                      "SFTP preserves window, rail, terminal origin and split ratio "+pass);
                if(pictures)Check(ink!=IntPtr.Zero&&SendMessage(first.Handle,0x802F,IntPtr.Zero,IntPtr.Zero)==ink,
                                  "SFTP preserves native text origin "+pass);
            }
            a.ToggleRail();a.w.Width=previousWidth;a.ToggleFiles(true);Pump(220);
            a.Entries.SelectedIndex=0;a.EnterEntry();
            Until(()=>!first.Files.Busy&&first.Files.Directory=="./reports","open remote folder");
            a.Request(first,Sftp.List,Sftp.Parent(first.Files.Directory),null);
            Until(()=>!first.Files.Busy&&first.Files.Directory==".","go to parent");
            a.Request(first,Sftp.List,"./missing",null);
            Until(()=>!first.Files.Busy&&first.Files.Error&&first.Files.Directory==".","denied directory retains location");
            var bytes=Enumerable.Range(0,180123).Select(i=>(byte)(i%251)).ToArray();
            File.WriteAllBytes("send.bin",bytes);File.WriteAllBytes("empty.bin",new byte[0]);
            a.Request(first,Sftp.Put,"./往返.bin","send.bin");
            Until(()=>!first.Files.Busy,"upload completed");
            Check(!first.Files.Error&&first.Files.Entries.Any(f=>f.Name=="往返.bin"&&f.Size==180123),"upload exact size, UTF8 name "+first.Files.Note);
            a.Request(first,Sftp.Put,"./往返.bin","empty.bin");
            Until(()=>!first.Files.Busy&&first.Files.Error,"refuse overwrite on server");
            a.Request(first,Sftp.Get,"./往返.bin","empty.bin");
            Until(()=>!first.Files.Busy&&first.Files.Error&&new FileInfo("empty.bin").Length==0,"refuse local overwrite");
            a.Request(first,Sftp.Put,"./empty","empty.bin");
            Until(()=>!first.Files.Busy&&!first.Files.Error,"zero length file");
            a.Request(first,Sftp.Get,"./往返.bin","return.bin");
            Until(()=>!first.Files.Busy&&!first.Files.Error,"download completed");
            Check(File.ReadAllBytes("return.bin").SequenceEqual(bytes),"round trip 180123 bytes same SSH");
            Snapshot(a,"split");
            if(!pictures)StreamingChecks(a,first);
            ExtraChecks(a,first);
            FocusChecks(a,first);
            PickChecks(a,first);
            AllPreviews(a,first);
            SyncChecks(first);
            a.Select(second);
            Check(!a.Get<System.Windows.Controls.Border>("Browser").IsVisible,"isolate browser between panes");
            a.Select(first);a.ToggleFiles(false);
            a.Divide(true);Check(!a.Split&&a.tabs.Count==2,"merge keeps both connections");
            a.Select(second);
            if(pictures) {
                Check(SetProp(second.Handle,"WS_TEST_FORMAT",(IntPtr)1),"synthetic image for disabled tab");
                Stroke(second,'V',47,true);
                a.Select(first);
                Check(SetProp(first.Handle,"WS_TEST_FORMAT",(IntPtr)1),"synthetic image for automatic tab");
                Stroke(first,'V',47,true);
                Until(()=>File.Exists("pictures-ok"),"docked tab image delivery isolated");
                Until(()=>!first.Files.Busy&&first.Temporary.Keys.Any(x=>x.StartsWith("/work/測試 pane/putty-")),
                    "automatic paste records the verified active pane path");
                PostMessage(first.Handle,0x802E,IntPtr.Zero,IntPtr.Zero);
                Until(()=>File.Exists("multiline-ok"),"multiline warning cancelled");
                a.CompletionNotice(first);
                Until(()=>first.NotifyOnce&&!first.Files.Busy,"add one-time shell notification suffix");
                a.CompletionNotice(first);Check(!first.NotifyOnce,"cancel one-time bell listener");
            }
            a.CloseEngine(second);Until(()=>a.tabs.Count==1&&a.active==first,"close one without closing sibling");
            a.CloseEngine(first);Until(()=>a.tabs.Count==0&&a.active==null,"close last tab returns to editor");
            layout=Saved();
            var updated1=StoredSite(layout[0].Tabs[0]);var updated2=StoredSite(layout[0].Tabs[1]);
            updated1.Port=Int32.Parse(args[3]);updated2.Port=Int32.Parse(args[4]);
            updated1.Paste=2;updated2.Retry=!pictures;
            if(pictures){updated1.ImageDir="/images";updated1.Preview=true;updated1.Expire=1;}
            ResolveLayouts(layout,false);
            Check(layout[0].Tabs[0].Port==updated1.Port&&layout[0].Tabs[1].Port==updated2.Port&&layout[0].Tabs[0].Paste==1,
                  "local restore reads changed sites by stable identity with paste capped");
            var captured=ReadProjects().Single();
            bool changed=false;
            try{a.ApplyLayouts(layout,new Queue<SessionPlan>(captured.Plans),false);}catch(IOException){changed=true;}
            Check(changed&&a.tabs.Count==0,"changed endpoint rejects project before any connection");
            // New loopback listeners for this fixture deliberately use fresh ports.
            for(int i=0;i<captured.Plans.Count;i++)captured.Plans[i].Binding=BindSite(layout[0].Tabs[i]);
            a.ApplyLayouts(layout,new Queue<SessionPlan>(captured.Plans),false);
            Check(a.tabs[0].Files.Directory=="/work/rtl"&&a.tabs[0].PendingPlan==null,
                  "project restores SFTP path with forwarding opt-out");
            first=a.tabs[0];second=a.tabs[1];
            File.WriteAllText("pid3",first.Engine.Id.ToString());File.WriteAllText("pid4",second.Engine.Id.ToString());
            Until(()=>first.Docked&&second.Docked&&File.Exists("ready3")&&File.Exists("ready4"),"reconnect restored tabs");
            Check(!a.RailOpen,"restore collapsed connection sidebar");
            Check(a.Split&&a.stacked&&a.side.Active==second&&a.pane.Active==first&&first.Target.Paste==1&&Math.Abs(a.Ratio()-.4)<.01,"restored split, permissions and dimensions");
            a.Select(first);Stroke(first,'F',33);
            if(pictures)PreviewChecks(a,first);
            a.Select(second);Stroke(second,'G',34);
            if(!pictures){
                File.WriteAllText("disconnect","test");
                Until(()=>second.Retrying&&RetryCount(second)==1,"network loss schedules recovery");
                Pump(200);Terminal.Control(second,14,1);
                Until(()=>second.RetryPaused,"pause pending reconnect");
                a.lastWake=DateTime.MinValue;a.Wake();Pump(3500);
                Check(second.RetryPaused&&RetryCount(second)==1&&Phase(second)!=7,"pause survives wake and first retry interval");
                Terminal.Control(second,14,0);
                Until(()=>File.Exists("connected-again"),"reconnect with fresh host verification after transport loss");
                Pump(200);Stroke(second,'H',35);Check(!second.Retrying,"reconnected tab is active");
                Check(System.Text.Encoding.Unicode.GetString(Sftp.Operation(second.Engine,32)).Contains("SSH local test"),"previous screen retained across reconnection");
            }
            a.CloseEngine(first);Until(()=>a.tabs.Count==1&&a.active==second&&!a.Split,"promote split survivor");
            a.CloseEngine(second);Until(()=>a.tabs.Count==0,"restored tabs closed");
            Check(a.recentClosed.Count>=2&&a.recentClosed[0].Paste!=2&&!a.recentClosed[0].RestorePorts,"reopen requires confirmation without automatic paste or tunnels");
            File.WriteAllText("reopen","ok");a.Reopen();
            var reopened=a.active;
            Check(reopened!=null&&reopened!=second,"reopen makes a fresh session");
            File.WriteAllText("pid5",reopened.Engine.Id.ToString());
            Until(()=>reopened.Docked&&File.Exists("ready5"),"reopen logged in");
            a.DuplicateTab(reopened);var copy=a.active;
            Check(copy.Target.Endpoint==reopened.Target.Endpoint&&copy.Engine.Id!=reopened.Engine.Id,"duplicate process isolation");
            File.WriteAllText("pid6",copy.Engine.Id.ToString());
            Until(()=>copy.Docked&&File.Exists("ready6"),"duplicate logged in");
            PaneChecks(a,copy,reopened);
            a.CloseEngine(copy);Until(()=>a.tabs.Count==1,"close duplicate");
            a.CloseEngine(reopened);Until(()=>a.tabs.Count==0,"close reopened");
            a.Edit(null);
            a.Btn("Classic").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(a.configuring!=null,"full configuration process started");
            int configPid=a.configuring.Id;
            File.WriteAllText("config-pid",configPid.ToString());
            Until(()=>a.active!=null&&a.active.Docked&&File.Exists("configured"),"full PuTTY settings opens inside workspace");
            var configured=a.active;
            CheckDockedFrame(configured,"unsaved native configuration");
            Check(configured.Engine.Id==configPid&&configured.Target.NativeConfig&&configured.Target.Host=="127.0.0.1"&&
                a.Current().Tabs.Count==0,"configured process reused and private settings not replayed");
            a.ToggleFiles(true);
            Until(()=>!configured.Files.Busy&&configured.Files.Loaded,"configured tab SFTP ready");
            Check(configured.Files.Directory=="."&&configured.Files.Entries.Any(x=>x.Name=="readme.txt"),"configured tab starts at SFTP home");
            a.CloseEngine(configured);Until(()=>a.tabs.Count==0,"configured tab closes");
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
