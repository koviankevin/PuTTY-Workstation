using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Workstation {
 internal sealed class Tunnel {
    internal readonly bool Reverse;
    internal readonly int Source,Dest;
    internal readonly string Host;
    internal bool Pending;
    internal Tunnel(bool reverse,string source,string host,string dest){
        Reverse=reverse;Host=host.Trim();
        if(!Int32.TryParse(source,NumberStyles.None,CultureInfo.InvariantCulture,out Source)||
           !Int32.TryParse(dest,NumberStyles.None,CultureInfo.InvariantCulture,out Dest)||
           Source<1||Source>65535||Dest<1||Dest>65535)
            throw new ArgumentException("連接埠必須是 1 到 65535 的整數。");
        if(Host.Length>253||!Regex.IsMatch(Host,@"\A[A-Za-z0-9][A-Za-z0-9.-]*\z")||
           Host.Split('.').Any(x=>x.Length<1||x.Length>63||x.StartsWith("-")||x.EndsWith("-"))||
           Uri.CheckHostName(Host)==UriHostNameType.Unknown)
            throw new ArgumentException("請輸入目的地主機的 IPv4 位址或 DNS 名稱。");
    }
    internal string Description {get{return (Reverse?"遠端":"本機")+" 127.0.0.1:"+Source+"  →  "+
        (Reverse?"本機端":"遠端")+" "+Host+":"+Dest;}}
    internal int Apply(Session t,char action){
        string spec=String.Format(CultureInfo.InvariantCulture,"{0}{1}{2:D5}{3:D5}",action,Reverse?'R':'L',Source,Dest);
        var answer=Sftp.Operation(t.Engine,13,Host,spec);
        if(answer.Length!=1||answer[0]>2)throw new IOException("無法確認連接埠狀態。");
        return answer[0];
    }
 }
 internal partial class Workspace {
    void Tunnels(Session t,string host=null,int port=0){
        if(locked||t!=active)return;
        var d=Sheet("Port forwarding   ·   "+t.Target.Name,680,566);
        var root=Body(d);var footer=Footer(root);
        var page=Page("連接埠轉送",t.Target.Endpoint+"    ·    僅限本次連線。自動重連是否重建規則依站台設定。");
        var mode=Choice(page,"方向",new[]{"本機 → 遠端    ·    Local  (−L)","遠端 → 本機    ·    Remote  (−R)"},0);
        var fields=new Grid{Margin=new Thickness(0,4,0,0)};
        TextBox[] boxes=new TextBox[3];
        for(int i=0;i<3;i++){
            fields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(i==1?2:1,GridUnitType.Star)});
            var group=new StackPanel{Margin=new Thickness(0,0,i==2?0:10,0)};
            Grid.SetColumn(group,i);fields.Children.Add(group);
            boxes[i]=Input(group,new[]{"監聽埠","目的地主機","目的埠"}[i],i==1?"127.0.0.1":"",i==1?253:5);
        }
        if(host!=null){boxes[0].Text=LocalPort(port).ToString();boxes[1].Text=host;boxes[2].Text=port.ToString();}
        page.Children.Add(fields);
        var help=Info("");page.Children.Add(help);
        Action explain=()=>help.Text=mode.SelectedIndex==0?
            "只監聽本機 127.0.0.1。目的地由遠端主機連入，例：本機 8888 → 遠端 127.0.0.1:8888。":
            "要求遠端只監聽 127.0.0.1，實際範圍依 SSH 伺服器設定。目的地由本機連入，請只轉送已授權的服務。";
        mode.SelectionChanged+=delegate{explain();};explain();
        var note=Info("停止監聽後，已建立的通道可持續到連線結束。");page.Children.Add(note);
        var list=new StackPanel();page.Children.Add(list);
        root.Children.Add(Scroll(page));
        bool waiting=false,expired=false;
        int epoch=t.Epoch;
        var add=Link("開始轉送",delegate{},true);
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(750)};
        Action render=null;
        Action<Tunnel,char> change=async (rule,action)=>{
            if(waiting||!d.IsVisible||locked||expired)return;
            if(t.Epoch!=epoch||!tabs.Contains(t)||t.Engine.HasExited||t.Retrying){
                expired=true;list.Children.Clear();note.Text="連線已變更，請重新開啟轉送面板。";add.IsEnabled=false;return;
            }
            if(t.Files.Busy){if(action!='?')note.Text="請等目前的傳輸完成。";return;}
            waiting=t.Files.Busy=true;add.IsEnabled=false;
            try{
                int status=await Task.Run(()=>rule.Apply(t,action));
                if(epoch!=t.Epoch||!tabs.Contains(t))return;
                if(status==0){
                    t.Tunnels.Remove(rule);
                    note.Text=action=='-'?(rule.Reverse?"已要求遠端停止監聽，工作台不再接受新連線。":"已停止接受新的連線。"):"伺服器拒絕轉送，或監聽已結束。";
                }else{
                    rule.Pending=status==2;
                    if(!t.Tunnels.Contains(rule))t.Tunnels.Add(rule);
                    note.Text=rule.Pending?"等待伺服器確認…":"已開始監聽。目的服務需另外確認是否可用。";
                }
                render();
            }catch(Exception e){note.Text="未完成，請檢查埠是否已被占用或連線已中斷。 "+e.Message;}
            finally{t.Files.Busy=waiting=false;add.IsEnabled=true;ShowFiles();}
        };
        render=delegate{
            list.Children.Clear();
            foreach(var r in t.Tunnels){
                var row=new DockPanel();
                var stop=Link(r.Pending?"取消等待":"停止",()=>change(r,'-'));
                DockPanel.SetDock(stop,Dock.Right);row.Children.Add(stop);
                row.Children.Add(Info(r.Description,"#DAE7F8"));list.Children.Add(row);
            }
        };
        add.Click+=delegate{
            try{
                var rule=new Tunnel(mode.SelectedIndex==1,boxes[0].Text.Trim(),boxes[1].Text,boxes[2].Text.Trim());
                if(t.Tunnels.Any(x=>x.Reverse==rule.Reverse&&x.Source==rule.Source)){note.Text="此方向已有相同的監聽埠。";return;}
                if(MessageBox.Show(d,t.Target.Endpoint+"\n"+rule.Description+
                   (rule.Reverse?"\n\n遠端使用者可能可以存取此服務。請先確認伺服器的 GatewayPorts 設定。":"")+
                   "\n\n要開始轉送嗎？","確認連接埠轉送",MessageBoxButton.YesNo,MessageBoxImage.Question,
                   MessageBoxResult.No)==MessageBoxResult.Yes)change(rule,'+');
            }catch(Exception e){note.Text=e.Message;}
        };
        footer.Children.Add(PeekAction("偵測網址",()=>{if(!waiting)Services(d,t);}));
        footer.Children.Add(PeekAction("轉送組合",()=>{if(!waiting){timer.Stop();try{Projects(d,t);}finally{render();if(d.IsVisible)timer.Start();}}}));
        footer.Children.Add(Link("關閉",()=>d.Close()));footer.Children.Add(add);
        timer.Tick+=delegate{
            if(expired||waiting||locked)return;
            if(t.Epoch!=epoch||!tabs.Contains(t)||t.Retrying){
                expired=true;list.Children.Clear();note.Text="SSH 已中斷，轉送已結束。";add.IsEnabled=false;return;
            }
            var pending=t.Tunnels.FirstOrDefault(x=>x.Pending);
            if(pending!=null)change(pending,'?');
        };
        render();timer.Start();d.Closed+=delegate{timer.Stop();};d.ShowDialog();
    }
    static string GuiArguments(Site s){
        s.Check();
        return "--distribution Ubuntu --exec /usr/bin/ssh -X -o ForwardX11Trusted=no -o ForwardAgent=no -o ClearAllForwardings=yes -S none -p "+
               s.Port.ToString(CultureInfo.InvariantCulture)+(s.User==""?"":" -l "+s.User)+" -- "+s.Host;
    }
    void LinuxGui(Session t){
        if(!String.IsNullOrEmpty(t.Target.Via)){Warn("獨立的 WSLg 圖形連線無法沿用 PuTTY 跳板。已停止，未嘗試直連。");return;}
        if(t!=active||locked||!Ask("開啟獨立的 Ubuntu / WSLg 圖形連線？\n"+Tag(t.Target)+"   "+t.Target.Endpoint+
            "\n\n使用 WSL 的 OpenSSH、金鑰與主機信任紀錄，可能需再次登入。請核對主機指紋，只對受信任的主機啟用 X11。"+
            "\n\n登入後輸入 gvim 等程式名稱。此視窗獨立於工作台，鎖定工作台不會隱藏它。"))return;
        try{
            var run=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"wsl.exe"),GuiArguments(t.Target)){
                UseShellExecute=true,WindowStyle=ProcessWindowStyle.Normal
            };
            using(var proc=Process.Start(run)){}
        }catch(Exception e){Warn("無法啟動 WSL，請確認 Ubuntu、WSLg、OpenSSH 和 xauth 已安裝。\n"+e.Message);}
    }
    static bool Viewable(RemoteEntry e){
        return e!=null&&!e.Folder&&!e.Special&&Regex.IsMatch(e.Name,@"\.(png|jpe?g|bmp|gif)\z",RegexOptions.IgnoreCase);
    }
    static BitmapSource FetchPreview(Session t,RemoteEntry e,string path){
        const int limit=32*1024*1024;
        if(!Viewable(e)||e.Size>(ulong)limit)throw new IOException("只預覽 32 MiB 以內的 PNG、JPEG、BMP 或 GIF。仍可下載原檔。");
        using(var reader=new Sftp.Reader(t.Engine,path))
        using(var buf=new MemoryStream()){
            var bytes=new byte[65536];int n;
            while((n=reader.Read(bytes,bytes.Length))!=0){
                if(buf.Length+n>limit)throw new IOException("檔案已變更或超過預覽上限。");
                buf.Write(bytes,0,n);
            }
            buf.Position=0;
            var check=BitmapDecoder.Create(buf,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
            if(!(check is PngBitmapDecoder||check is JpegBitmapDecoder||check is BmpBitmapDecoder||check is GifBitmapDecoder))
                throw new IOException("不支援的圖片格式。");
            var frame=check.Frames[0];
            if(frame.PixelWidth<=0||frame.PixelHeight<=0||(long)frame.PixelWidth*frame.PixelHeight>32000000)
                throw new IOException("圖片解析度過高，請下載原檔。");
            var src=new WriteableBitmap(frame);src.Freeze();return src;
        }
    }
    async void PreviewFile(Session t,RemoteEntry e){
        if(active!=t||locked||t.Files.Busy||!Viewable(e))return;
        int epoch=t.Epoch;var state=t.Files;
        state.Busy=true;state.Error=false;state.Note="讀取圖片…";ShowFiles();
        BitmapSource src=null;
        try{
            var path=Sftp.Join(state.Directory,e.Name);
            src=await Task.Run(()=>FetchPreview(t,e,path));
            state.Note="已預覽   "+e.Name;
        }catch(Exception ex){state.Error=true;state.Note="無法預覽。"+ex.Message;}
        finally{FinishRequest(t);}
        if(src==null||locked||t!=active||!tabs.Contains(t)||epoch!=t.Epoch)return;
        await ShowBitmap(w,t,e,src,state.Directory);
    }
    Task ShowBitmap(Window owner,Session t,RemoteEntry e,BitmapSource src,string dir=null){
        var d=Sheet("圖片預覽   ·   "+e.Name,840,590);d.Owner=owner;
        var root=Body(d);var footer=Footer(root);
        var caption=Info(e.Name+"    ·    "+src.PixelWidth+" × "+src.PixelHeight+"    ·    "+t.Target.Endpoint);
        DockPanel.SetDock(caption,Dock.Top);root.Children.Add(caption);
        var img=new Image{Source=src,Stretch=Stretch.Uniform};
        var scroll=new ScrollViewer{Content=img,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        root.Children.Add(scroll);
        var toggle=Link("原尺寸",delegate{});
        toggle.Click+=delegate{
            bool zoom=Double.IsNaN(img.Width);
            scroll.VerticalScrollBarVisibility=scroll.HorizontalScrollBarVisibility=zoom?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
            img.Width=zoom?src.PixelWidth:Double.NaN;img.Height=zoom?src.PixelHeight:Double.NaN;
            toggle.Content=zoom?"符合視窗":"原尺寸";
        };
        int epoch=t.Epoch;
        scroll.PreviewMouseWheel+=(o,args)=>{
            args.Handled=true;
            double scale=Double.IsNaN(img.Width)?Math.Min(scroll.ActualWidth/src.PixelWidth,scroll.ActualHeight/src.PixelHeight):img.Width/src.PixelWidth;
            scale=Math.Max(.02,Math.Min(12,scale*(args.Delta>0?1.25:.8)));
            scroll.VerticalScrollBarVisibility=scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
            img.Width=src.PixelWidth*scale;img.Height=src.PixelHeight*scale;toggle.Content="符合視窗";
        };
        Action<int> browse=async step=>{
            if(dir==null||!Live(t,epoch)||t.Files.Busy)return;
            t.Files.Busy=true;
            try{
                var images=await Task.Run(()=>Sftp.Run(t.Engine,Sftp.List,dir,null).Where(Viewable).OrderBy(x=>x.Name).ToArray());
                int index=Array.FindIndex(images,x=>x.Name==e.Name);
                if(index<0||images.Length<2||!d.IsVisible||!Live(t,epoch))return;
                var next=images[(index+step+images.Length)%images.Length];
                var frame=await Task.Run(()=>FetchPreview(t,next,Sftp.Join(dir,next.Name)));
                if(!Live(t,epoch)||!d.IsVisible)return;
                e=next;src=frame;img.Source=frame;img.Width=img.Height=Double.NaN;
                scroll.VerticalScrollBarVisibility=scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
                toggle.Content="原尺寸";d.Title="圖片預覽   ·   "+e.Name;
                var doc=documents.Find(x=>x.View==d);
                if(doc!=null){doc.Path=Sftp.Join(dir,e.Name);RenderDocuments();}
                caption.Text=e.Name+"    ·    "+src.PixelWidth+" × "+src.PixelHeight+"    ·    "+t.Target.Endpoint;
            }catch(Exception ex){caption.Text=ex.Message;}finally{t.Files.Busy=false;}
        };
        if(dir!=null){
            footer.Children.Add(PeekAction("←",()=>browse(-1)));footer.Children.Add(PeekAction("→",()=>browse(1)));
            d.PreviewKeyDown+=(o,k)=>{if(k.Key==Key.Left||k.Key==Key.Right){k.Handled=true;browse(k.Key==Key.Left?-1:1);}};
        }
        footer.Children.Add(toggle);footer.Children.Add(Link("關閉",()=>d.Close(),true));
        d.Closed+=delegate{img.Source=null;};
        return ShowDocument(d,t,dir==null?e.Name:Sftp.Join(dir,e.Name));
    }
 }
}
