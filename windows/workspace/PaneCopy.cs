using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Pixel=System.Drawing.Point;

namespace Workstation {
 internal partial class Workspace {
    internal sealed class PaneBox {
        internal int Left,Top,Width,Height;
        internal string Id,Directory;
        internal bool Contains(int x,int y){
            return x>=Left&&x<Left+Width&&y>=Top&&y<Top+Height;
        }
    }
    internal sealed class PaneGrid {
        internal readonly int Cols,Rows;
        internal readonly string Digest;
        readonly List<PaneBox> panes=new List<PaneBox>();
        internal PaneGrid(byte[] bytes){
            string[] lines=Encoding.ASCII.GetString(bytes).TrimEnd('\n').Split('\n');
            var h=Regex.Match(lines[0],@"\APW-MAP-1 [0-9]+ [0-9]+ @[0-9]+ ([0-9]{1,4}) ([0-9]{1,4})\z");
            if(!h.Success||lines.Length<2||lines.Length>129)throw new InvalidDataException();
            Cols=Int32.Parse(h.Groups[1].Value);Rows=Int32.Parse(h.Groups[2].Value);
            if(Cols>4096||Rows>4096)throw new InvalidDataException();
            foreach(var line in lines.Skip(1)){
                var p=line.Split(' ');
                if(p.Length!=6||!Regex.IsMatch(p[0],@"\A%[0-9]{1,10}\z")||
                    p.Skip(1).Take(4).Any(x=>!Regex.IsMatch(x,@"\A[0-9]{1,4}\z")))
                    throw new InvalidDataException();
                var box=new PaneBox{Id=p[0],Left=Int32.Parse(p[1]),Top=Int32.Parse(p[2]),
                    Width=Int32.Parse(p[3]),Height=Int32.Parse(p[4]),Directory=PaneLocation.DirectoryName(p[5])};
                if(box.Width<=0||box.Height<=0||box.Left+box.Width>Cols||box.Top+box.Height>Rows||
                    panes.Any(x=>x.Id==box.Id||(x.Left<box.Left+box.Width&&box.Left<x.Left+x.Width&&
                        x.Top<box.Top+box.Height&&box.Top<x.Top+x.Height)))throw new InvalidDataException();
                panes.Add(box);
            }
            using(var sha=System.Security.Cryptography.SHA256.Create())
                Digest=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        internal PaneBox At(int x,int y){return panes.FirstOrDefault(p=>p.Contains(x,y));}
        internal IEnumerable<PaneBox> Boxes {get{return panes;}}
        internal PaneBox Source(byte[] snapshot){return Source(new PaneFile(snapshot));}
        internal PaneBox Source(PaneFile file){
            var box=At(file.Left,file.Row);
            return file.Cols==Cols&&file.Height==Rows&&box!=null&&box.Left==file.Left&&
                box.Width==file.Width?box:null;
        }
    }

    // The terminal lives in another process. The drag source knows the
    // release point, including when there is no OLE drop target under it.
    internal sealed class PaneRoute : IDisposable {
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Pixel point);
        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr parent,Pixel point,uint flags);
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h,ref Pixel p);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h,ref Pixel p);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel p);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h,int message,IntPtr arg,IntPtr param,
            uint flags,uint timeout,out IntPtr answer);
        readonly Session tab;
        readonly Window owner;
        readonly PaneFile source;
        internal readonly Task<PaneGrid> Lookup;
        internal bool Inside,Insert;
        internal Session Receiver;
        internal int Cols,Rows;
        internal readonly Dictionary<Session,Task<PaneGrid>> Maps=new Dictionary<Session,Task<PaneGrid>>();
        readonly Dictionary<Session,int> epochs=new Dictionary<Session,int>();
        internal Task<PaneItem> Probe;
        internal bool External;
        internal TabHover Tabs;
        Popup tabPopup;
        Workspace tabHost;
        void CloseTabPopup(){
            if(tabPopup!=null)tabPopup.IsOpen=false;
            tabPopup=null;tabHost=null;
        }
        // A transient popup over the client area avoids resizing the
        // source terminal (which would invalidate the tmux grid snapshot).
#if TEST_BUILD
        internal WrapPanel TemporaryTabs {get{return tabPopup==null?null:(WrapPanel)tabPopup.Child;}}
#endif
        internal bool CompactTabs(Workspace host,Point screen,IntPtr hit){
            if(host.RailOpen||host.tabs.Count<2||host.active==null||!host.w.IsEnabled||locked)return false;
            var content=(FrameworkElement)host.w.Content;
            var local=content.PointFromScreen(screen);
            if(local.X<0||local.X>=content.ActualWidth)return false;
            bool caption=local.Y>=-SystemParameters.CaptionHeight-6&&local.Y<0;
            if(tabHost==host&&tabPopup!=null){
                var strip=(WrapPanel)tabPopup.Child;
                if(Workspace.Inside(strip,screen)){
                    var popupSource=PresentationSource.FromVisual(strip) as HwndSource;
                    if(hit!=IntPtr.Zero&&hit!=new WindowInteropHelper(host.w).Handle&&
                        (popupSource==null||popupSource.Handle!=hit)&&!host.tabs.Any(t=>t.Handle==hit))return false;
                    var cell=strip.Children.OfType<Border>().FirstOrDefault(x=>Workspace.Inside(x,screen));
                    Tabs.Over(host,cell==null?null:cell.Tag as Session,DateTime.UtcNow);
                    return true;
                }
            }
            if(!caption||hit!=IntPtr.Zero&&hit!=new WindowInteropHelper(host.w).Handle)return false;
            if(tabHost!=host){
                CloseTabPopup();
                var strip=new WrapPanel{Width=content.ActualWidth,Background=ColorOf("#101B29")};
                foreach(var session in host.tabs){
                    var title=Label(Tag(session.Target),session==host.active?"#7AE2C4":"#E5ECF7",13);
                    title.MaxWidth=170;
                    strip.Children.Add(new Border{Tag=session,Child=title,Margin=new Thickness(2),
                        Padding=new Thickness(12,7,12,7),Background=ColorOf("#233447"),CornerRadius=new CornerRadius(5)});
                }
                tabHost=host;
                tabPopup=new Popup{PlacementTarget=content,Placement=PlacementMode.Relative,AllowsTransparency=true,
                    IsHitTestVisible=false,StaysOpen=true,Child=strip,IsOpen=true};
            }
            Tabs.Over(null,null,DateTime.UtcNow);return true;
        }
        bool OnTab(Pixel point){
            if(Tabs==null||Insert)return false;
            var screen=new Point(point.X,point.Y);
            var hit=WindowFromPoint(point);
            foreach(var host in windows.OrderByDescending(v=>v.w.IsActive).ToArray())
                if(!host.closing&&host.w.IsVisible&&CompactTabs(host,screen,hit))return true;
            CloseTabPopup();
            foreach(var host in windows.ToArray()){
                if(host.closing||!host.w.IsVisible||hit!=IntPtr.Zero&&hit!=new WindowInteropHelper(host.w).Handle||
                    !Workspace.Inside(host.Get<ScrollViewer>("TabView"),screen))continue;
                foreach(var row in host.Get<StackPanel>("Tabs").Children.OfType<Border>())
                    if(row.Tag is Session&&Workspace.Inside(row,screen))
                        return Tabs.Over(host,(Session)row.Tag,DateTime.UtcNow);
            }
            return Tabs.Over(null,null,DateTime.UtcNow);
        }
        Session dwellTab;
        int dx,dy;
        DateTime since;
        string caption;
        internal bool SameCell {get{return Receiver==dwellTab&&X==dx&&Y==dy;}}
        internal bool Valid {get{return Receiver!=null&&epochs.ContainsKey(Receiver)&&Receiver.Epoch==epochs[Receiver]&&!Receiver.Retrying;}}
        internal PaneItem Folder {get{return !Insert&&SameCell&&Probe!=null&&Probe.IsCompleted?Probe.Result:null;}}
        internal int X=-1,Y=-1;
        PaneBox shown;
        Popup outline;
        readonly DispatcherTimer timer;
        internal PaneRoute(Session t,Window w,byte[] start){
            tab=Receiver=t;owner=w;source=start==null?null:new PaneFile(start);
            Lookup=source==null?Task.FromResult<PaneGrid>(null):Map(t);
            timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(85)};
            timer.Tick+=delegate{Hover();};timer.Start();
        }
        Task<PaneGrid> Map(Session t){
            Task<PaneGrid> result;
            if(Maps.TryGetValue(t,out result))return result;
            if(t!=tab){
                if(t.Files.Busy||!Live(t,t.Epoch))return null;
                t.Files.Busy=true;t.Files.Cancel=false;
            }
            epochs[t]=t.Epoch;
            var engine=t.Engine;
            return Maps[t]=Task.Run(delegate{
                try{return new PaneGrid(Sftp.Operation(engine,Sftp.PaneMap));}
                catch(Exception){return null;}
            });
        }
        internal async Task Drain(){
            await Task.WhenAll(Maps.Values);
            if(Probe!=null)await Probe;
            foreach(var other in Maps.Keys.Where(s=>s!=tab&&s!=Receiver).ToArray()){
                Maps.Remove(other);FinishRequest(other);
            }
        }
        int GridWord(int op){return Word(Receiver,op,0);}
        static int Word(Session t,int op,int param){
            IntPtr value;
            return SendMessageTimeoutW(t.Handle,0x8017,(IntPtr)op,(IntPtr)param,2,150,out value)==IntPtr.Zero?
                0:unchecked((int)value.ToInt64());
        }
        bool Hit(Pixel point,out Pixel origin,out int cw,out int ch){
            origin=new Pixel();cw=ch=0;
            IntPtr hit=WindowFromPoint(point);
            // WindowFromPoint can miss a hosted child (or return NULL on
            // a private desktop). Respect z order, including other apps.
            if(hit==IntPtr.Zero||windows.Any(v=>hit==new WindowInteropHelper(v.w).Handle)){
                hit=GetDesktopWindow();
                for(int i=0;i<8&&hit!=IntPtr.Zero&&hit!=tab.Handle;i++){
                    Pixel local=point;
                    if(!ScreenToClient(hit,ref local))return false;
                    var next=ChildWindowFromPointEx(hit,local,5); // skip invisible and transparent
                    if(next==hit)break;
                    hit=next;
                }
            }
            var host=outline==null?null:PresentationSource.FromVisual(outline.Child) as HwndSource;
            if(host!=null&&hit==host.Handle)hit=Receiver.Handle;
            var nextTab=hit==tab.Handle?tab:ConnectedTabs().FirstOrDefault(t=>t.Handle==hit);
            if(nextTab==null||!Terminal.Owns(nextTab)||!ClientToScreen(nextTab.Handle,ref origin))return false;
            Receiver=nextTab;
            int grid=GridWord(10),size=GridWord(11),offset=GridWord(12);
            Cols=grid&65535;Rows=grid>>16;
            cw=size&65535;ch=size>>16;
            origin.Offset((short)offset,(short)(offset>>16));
            X=Y=-1;
            if(cw>0&&ch>0&&Cols>0&&Rows>0&&(Receiver!=tab||source!=null&&Cols==source.Cols&&Rows==source.Height)&&
                point.X>=origin.X&&point.Y>=origin.Y){
                X=(point.X-origin.X)/cw;Y=(point.Y-origin.Y)/ch;
            }
            return true;
        }
        internal bool Release(){
            Pixel point,origin;int cw,ch;
            if(GetCursorPos(out point)&&OnTab(point)){Inside=false;Hide();return true;}
            Inside=GetCursorPos(out point)&&Hit(point,out origin,out cw,out ch);
            if(Inside&&(!Insert||Receiver==tab)&&(source!=null||Receiver!=tab))Map(Receiver);
            Hide();return Inside;
        }
        internal void Dwell(){
            if(!SameCell){
                dx=X;dy=Y;dwellTab=Receiver;since=DateTime.UtcNow;
                if(Probe!=null&&!Probe.IsCompleted){dwellTab=null;return;}
                Probe=null;
            }
            if(External||Insert||Probe!=null||(DateTime.UtcNow-since).TotalMilliseconds<480)return;
            var dest=Receiver;
            if(Word(dest,13,(Y<<16)|X)!=1)return;
            Probe=Task.Run(delegate{
                try{
                    var snap=Sftp.Operation(dest.Engine,15,".",((char)29).ToString());
                    var item=ReadPaneItem(dest,snap);
                    return item!=null&&item.Entry.Folder?item:null;
                }catch(Exception){return null;}
            });
        }
        internal bool Hover(){
            if(!owner.IsVisible)return false;
            try{
                Pixel point,origin;int cw,ch;
                if(!GetCursorPos(out point)||OnTab(point)||!Lookup.IsCompleted||Lookup.Result==null||
                   !Hit(point,out origin,out cw,out ch)||Insert&&Receiver!=tab){
                    dwellTab=null;CloseOutline();return false;
                }
                var task=Map(Receiver);
                if(task==null||!task.IsCompleted||task.Result==null||!Valid){CloseOutline();return false;}
                var grid=task.Result;
                var box=grid.At(X,Y);
                var from=Lookup.Result.Source(source);
                if(box==null||from==null||grid.Cols!=Cols||grid.Rows!=Rows){dwellTab=null;CloseOutline();return false;}
                Dwell();
                var folder=Folder;
                if(box==from&&folder==null&&!Insert){CloseOutline();return false;}
                string label=Insert?"填入路徑  ·  "+box.Id:"複製到  "+(Receiver==tab?"":Receiver.Target.Endpoint+"   ")+
                    (folder==null?box.Directory:folder.Entry.Remote);
                if(shown==box&&caption==label)return true;
                caption=label;
                CloseOutline();
                var target=Receiver==tab?owner:windows.First(v=>v.tabs.Contains(Receiver)).w;
                var root=(FrameworkElement)target.Content;
                var a=root.PointFromScreen(new Point(origin.X+cw*box.Left,origin.Y+ch*box.Top));
                var b=root.PointFromScreen(new Point(origin.X+cw*(box.Left+box.Width),origin.Y+ch*(box.Top+box.Height)));
                var hint=Label(label,"#A2F6DC",13);
                hint.Background=ColorOf("#152D32");hint.Padding=new Thickness(8,4,8,4);
                hint.VerticalAlignment=VerticalAlignment.Bottom;hint.TextWrapping=TextWrapping.NoWrap;
                hint.TextTrimming=TextTrimming.CharacterEllipsis;
                outline=new Popup{PlacementTarget=root,IsHitTestVisible=false,AllowsTransparency=true,
                    Placement=PlacementMode.Relative,HorizontalOffset=a.X,VerticalOffset=a.Y,
                    Child=new Border{Width=b.X-a.X,Height=b.Y-a.Y,BorderThickness=new Thickness(2),
                        BorderBrush=ColorOf("#60E1BE"),Child=hint}};
                shown=box;outline.IsOpen=true;return true;
            }catch(Exception){CloseOutline();return false;}
        }
        void CloseOutline(){if(outline!=null)outline.IsOpen=false;outline=null;shown=null;}
        internal void Hide(){timer.Stop();CloseOutline();CloseTabPopup();}
        public void Dispose(){
            Hide();
            foreach(var t in Maps.Keys)if(t!=tab)FinishRequest(t);
        }
    }

    sealed partial class PaneJob {
        internal Session Peer,Owner;
        internal PaneGrid OtherGrid;
        internal PaneItem Folder;
        internal bool Insert;
        internal string Destination {get{return Folder==null?Target.Directory:Folder.Entry.Remote;}}
        internal bool Background;
        internal string Progress {get{var file=RelayFile;return file==null?Status:Status+"   "+file.Progress;}}
        internal readonly PaneGrid Grid;
        internal readonly PaneBox Target;
        internal readonly PaneItem[] Items;
        internal volatile int Percent=-1;
        internal volatile string Status="正在核對來源…";
        internal PaneJob(PaneGrid grid,PaneBox dest,PaneItem[] items){
            Grid=grid;Target=dest;Items=items;
        }
        internal void Report(string line){
            var p=line.Split(' ');
            if(p.Length!=6||p[0]!="PW-MORE-1"||(p[1]!="scan"&&p[1]!="copy")||
               p.Skip(2).Any(x=>!Regex.IsMatch(x,@"\A[0-9]{1,23}\z")))throw new InvalidDataException();
            decimal count=Decimal.Parse(p[2]),done=Decimal.Parse(p[3]),bytes=Decimal.Parse(p[4]),total=Decimal.Parse(p[5]);
            if(count>10000||done>count||bytes>total)throw new InvalidDataException();
            if(p[1]=="scan"){Status="掃描中   ·   "+count+" 個項目";return;}
            Percent=total>0?(int)(bytes*100/total):count==0?0:(int)(done*100/count);
            Status=Percent+"%   ·   "+done+" / "+count+" 項   ·   "+(bytes/1048576).ToString("0.##")+
                " / "+(total/1048576).ToString("0.##")+" MiB";
        }
        internal bool QueueInstead;
        internal List<FileTask> Prepared;
        internal string Run(Session t,int policy,Func<bool> current){
            var tokens=new List<string>{Grid.Digest,Target.Id,Insert?"insert":new[]{"rename","skip","replace","smart"}[policy]};
            if(Folder!=null){
                if(!Folder.Entry.Folder||Folder.Hit.PaneDirectory!=Target.Directory||
                    !SameSource(Folder,ReadPaneItem(Peer??t,Folder.Snapshot)))
                    throw new IOException("目標資料夾已變更，請重新拖曳。");
                tokens.Add("to:"+Convert.ToBase64String(Encoding.UTF8.GetBytes(Destination)));
            }
            foreach(var item in Items){
                if(!current())throw new OperationCanceledException();
                var box=Grid.Source(item.Snapshot);
                var entry=item.Entry;
                if(box==null||box.Directory!=item.Hit.PaneDirectory||!FilePick.Absolute(entry.Remote)||
                    !SameSource(item,ReadPaneItem(t,item.Snapshot)))
                    throw new IOException("來源或窗格目錄已變更，請重新選取。");
                if(!Insert&&Peer==null&&entry.Folder&&(Destination==entry.Remote||Destination.StartsWith(entry.Remote+"/",StringComparison.Ordinal)))
                    throw new IOException("不能將資料夾複製到自己或自己的子目錄。");
                tokens.Add((entry.Folder?"d":entry.Size.ToString(CultureInfo.InvariantCulture))+":"+
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.Remote)));
            }
            if(!current())throw new OperationCanceledException();
            if(QueueInstead){
                if(Insert||policy==2)throw new IOException("可續傳複製不支援直接覆寫。");
                Peer=Peer??t;
                CheckMaps(t);
                Prepared=PrepareRelay(t,Items.Select(i=>i.Entry).ToArray(),Destination,policy,current);
                CheckMaps(t);
                return PlanSummary;
            }
            if(Peer!=null)return Relay(t,policy,current);
            string result=Sftp.CopyStream(t.Engine,String.Join(" ",tokens),()=>!current(),Report);
            var parts=result.Split(' ');
            if(parts.Length!=6||parts[0]!="PW-COPY-1"||
                parts.Skip(2).Any(x=>!Regex.IsMatch(x,@"\A[0-9]{1,6}\z")))
                throw new IOException("無法核對複製結果，請檢查目標目錄。");
            switch(parts[1]){
              case "cancel":throw new OperationCanceledException();
              case "pane":case "changed":throw new IOException("窗格、目錄或檔案已變更，請重新拖曳。");
              case "recursive":throw new IOException("不能將資料夾複製到自己或自己的子目錄。");
              case "limit":throw new IOException("每批上限為 10,000 項、50 層子目錄。");
              case "path":throw new IOException("無法核對來源的絕對路徑。");
              case "ok":return Insert?"已填入路徑。":"已複製 "+parts[2]+" 項"+(parts[3]=="0"?"":"，略過 "+parts[3]+" 項")+
                  (parts[4]=="0"?"":"，改名 "+parts[4]+" 項")+(parts[5]=="0"?"":"，覆寫 "+parts[5]+" 項");
              default:throw new IOException("複製未完成，請檢查權限、可用空間及目標路徑。");
            }
        }
    }
    static PaneJob PlanPaneCopy(Session t,PaneGrid grid,int x,int y,byte[] start,PaneItem[] batch){
        return PlanDrop(t,grid,x,y,start,batch,t,grid,null,false);
    }
    static PaneJob PlanDrop(Session t,PaneGrid grid,int x,int y,byte[] start,PaneItem[] batch,
                            Session receiver,PaneGrid other,PaneItem folder,bool insert){
        if(grid==null||other==null||insert&&receiver!=t)return null;
        var origin=grid.Source(start);var dest=other.At(x,y);
        if(origin==null||dest==null||!insert&&dest==origin&&folder==null)return null;
        if(folder!=null&&other.Source(folder.Snapshot)!=dest)throw new IOException("無法核對目標資料夾。");
        var now=ReadPaneItem(t,start);
        if(now==null||origin.Directory!=now.Hit.PaneDirectory||batch!=null&&!batch.Any(i=>SameSource(i,now)))
            throw new IOException("無法核對拖曳的來源，請重新選取。");
        var items=batch??new[]{now};
        if(items.Length==0||items.Length>32||items.Any(i=>!FilePick.Absolute(i.Entry.Remote)))
            throw new IOException("請從目前窗格選取可辨識的檔案或資料夾。");
        var location=PaneLocation.Decode(Sftp.Operation(receiver.Engine,Sftp.PaneDrop,
            String.Format(CultureInfo.InvariantCulture,"{0} {1} {2} {3}",other.Cols,other.Rows,x,y)),true);
        if(!location.Identity.EndsWith(" "+dest.Id,StringComparison.Ordinal)||location.Path!=dest.Directory)
            throw new IOException("目標窗格或目錄已變更，請重新拖曳。");
        return new PaneJob(grid,dest,items){Folder=folder,Insert=insert,Peer=receiver==t?null:receiver,OtherGrid=other};
    }
    async Task CopyBetweenPanes(Session t,int epoch,PaneRoute route,byte[] start,PaneItem[] batch,Func<bool> current){
        var files=t.Files;
        files.Note="正在核對窗格…";
        try{
            if(route.Insert&&route.Receiver!=t){files.Note="路徑只能填入同一條連線。";return;}
            if(!route.Valid)throw new IOException("目標忙碌或連線已變更。");
            PaneGrid other=route.Maps[route.Receiver].Result;
            if(other==null||other.Cols!=route.Cols||other.Rows!=route.Rows)
                throw new IOException("無法核對目標 tmux 窗格。");
            var job=await Task.Run(()=>PlanDrop(t,route.Lookup.Result,route.X,route.Y,start,batch,
                route.Receiver,other,route.Folder,route.Insert));
            if(job==null||!current()||!Live(t,epoch)){files.Note="未複製。";return;}
            if(!route.Valid)throw new IOException("目標連線已變更。");
            if(job.Insert){
                files.Note=await Task.Run(()=>job.Run(t,0,current));
                return;
            }
            await PaneCopyPrompt(t,job,current);
        }catch(Exception ex){
            files.Note="未複製。"+ex.Message;
            if(current())Warn(files.Note);
        }
    }
    static readonly List<PaneJob> paneRuns=new List<PaneJob>();
    Task PaneCopyPrompt(Session t,PaneJob job,Func<bool> current){
        var files=t.Files;
        var finished=new TaskCompletionSource<bool>();
        job.Owner=t;
        var peer=job.Peer;
        int epoch=t.Epoch,remoteEpoch=peer==null?0:peer.Epoch;
        Func<bool> valid=()=>!locked&&!files.Cancel&&!t.Retrying&&t.Epoch==epoch&&
            (peer==null||!peer.Retrying&&peer.Epoch==remoteEpoch&&!peer.Files.Cancel);
        files.Note="已取消複製。";
        var d=Sheet("遠端複製",565,412);
        var root=Body(d);var foot=Footer(root);
        var page=Page("複製 "+job.Items.Length+" 個項目",t.Target.Endpoint+
            (peer==null?"":"   →   "+peer.Target.Endpoint)+"   ·   tmux "+job.Target.Id);
        var dest=Input(page,"目的地",job.Destination,4096);
        dest.IsReadOnly=true;dest.ToolTip=job.Destination;
        var choices=new List<string>{"自動重新命名","略過"};
        if(peer==null)choices.Add("覆寫一般檔案，略過同名資料夾");
        choices.Add("智慧複製，合併目錄、略過相同內容、不同則改名");
        var conflict=Choice(page,"同名項目",choices.ToArray(),0);
        var queued=Flag(page,"可續傳佇列（含資料夾，不覆寫，最多 50,000 項）",false);
        if(excludes.Length>0&&job.Items.Any(x=>x.Entry.Folder)){
            queued.IsChecked=true;queued.IsEnabled=false;
            page.Children.Add(Info("已啟用排除規則，資料夾使用可續傳佇列。"));
        }
        page.Children.Add(Info(peer==null?"保留來源。略過連結、特殊檔案和已在目的地的項目。":
            "跨連線使用本機記憶體中繼。保留來源，不覆寫目標。"));
        page.Children.Add(Info(String.Join("\n",job.Items.Select(i=>i.Entry.Remote))));
        var bar=new ProgressBar{Height=4,BorderThickness=new Thickness(0),Foreground=ColorOf("#60E1BE"),
            Background=ColorOf("#253447"),Visibility=Visibility.Collapsed};
        var note=Info("");note.Visibility=Visibility.Collapsed;
        DockPanel.SetDock(bar,Dock.Bottom);root.Children.Add(bar);
        DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);root.Children.Add(Scroll(page));
        bool busy=false;
        var stop=Link("取消",()=>d.Close());
        var start=Link("確認複製",delegate{},true);
        foot.Children.Add(stop);foot.Children.Add(start);
        var background=Link("轉到背景",()=>{if(busy){job.Background=true;d.Close();}});
        background.Visibility=Visibility.Collapsed;foot.Children.Add(background);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=delegate{
            note.Text=files.Cancel?"正在取消…":job.Progress;
            bar.IsIndeterminate=job.Percent<0;bar.Value=Math.Max(0,job.Percent);
        };
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(busy&&!job.Background){files.Cancel=true;stop.IsEnabled=false;background.IsEnabled=false;e.Cancel=true;}
        };
        d.Closed+=delegate{timer.Stop();};
        start.Click+=async delegate{
            if(busy||!current())return;
            if(!valid()){Warn("連線已變更，請重新拖曳。");return;}
            int policy=conflict.SelectedIndex==choices.Count-1?3:conflict.SelectedIndex;
            if(queued.IsChecked==true&&policy==2){Warn("可續傳複製不覆寫，請改選智慧複製或自動重新命名。");return;}
            job.QueueInstead=queued.IsChecked==true;queued.IsEnabled=false;
            if(policy==2&&MessageBox.Show(d,"確定覆寫目的地的同名一般檔案？已覆寫的內容無法復原。",
                "確認覆寫",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            busy=true;start.IsEnabled=conflict.IsEnabled=false;
            start.Visibility=Visibility.Collapsed;background.Visibility=Visibility.Visible;
            paneRuns.Add(job);
            if(peer!=null){peer.Files.Transferring=true;peer.Files.Note="接收跨主機複製…";}
            files.Note="正在遠端複製…";
            note.Visibility=bar.Visibility=Visibility.Visible;timer.Start();
            try{
                files.Note=await Task.Run(()=>job.Run(t,policy,valid));
                if(job.QueueInstead){
                    if(!valid())throw new OperationCanceledException();
                    await AddBatchAsync(job.Prepared);
                    RecordNotice("窗格複製",job.PlanSummary,t);
                }
                files.Loaded=false;
                if(!job.Background&&!files.Note.Contains("略過")&&!files.Note.Contains("改名")){
                    busy=false;d.Close();
                }
            }catch(OperationCanceledException){
                files.Note="已取消複製，已完成的項目會保留。";
            }catch(Exception ex){files.Error=true;files.Note=ex.Message+" 已完成的項目可能保留。";}
            finally{
                paneRuns.Remove(job);background.Visibility=Visibility.Collapsed;
                files.Loaded=false;
                busy=false;timer.Stop();bar.Visibility=Visibility.Collapsed;
                note.Text=files.Note;stop.Content="關閉";stop.IsEnabled=true;start.Visibility=Visibility.Collapsed;
                LogTransfer(t,files.Note+"   ·   "+job.Destination);
                if(peer!=null){
                    peer.Files.Transferring=false;peer.Files.Loaded=false;peer.Files.Note=files.Note;
                    LogTransfer(peer,files.Note+"   ·   "+job.Destination);
                }
                if(job.Background)Notify("窗格複製",files.Note,t);
                finished.TrySetResult(true);
                if((locked||closing)&&d.IsVisible)d.Close();
            }
        };
        d.ShowDialog();
        return busy?finished.Task:Task.FromResult(true);
    }
 }
}
