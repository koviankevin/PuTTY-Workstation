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
            if(!h.Success||lines.Length<3||lines.Length>129)throw new InvalidDataException();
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
        internal bool Inside;
        internal int X=-1,Y=-1;
        PaneBox shown;
        Popup outline;
        readonly DispatcherTimer timer;
        internal PaneRoute(Session t,Window w,byte[] start){
            tab=t;owner=w;source=new PaneFile(start);
            var engine=t.Engine;
            Lookup=Task.Run(delegate{
                try{return new PaneGrid(Sftp.Operation(engine,Sftp.PaneMap));}
                catch(Exception){return null;}
            });
            timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(85)};
            timer.Tick+=delegate{Hover();};timer.Start();
        }
        int GridWord(int op){
            IntPtr value;
            return SendMessageTimeoutW(tab.Handle,0x8017,(IntPtr)op,IntPtr.Zero,2,100,out value)==IntPtr.Zero?
                0:unchecked((int)value.ToInt64());
        }
        bool Hit(Pixel point,out Pixel origin,out int cw,out int ch){
            origin=new Pixel();cw=ch=0;
            IntPtr hit=WindowFromPoint(point);
            // WindowFromPoint can miss a hosted child (or return NULL on
            // a private desktop). Respect z order, including other apps.
            if(hit==IntPtr.Zero||hit==new WindowInteropHelper(owner).Handle){
                hit=GetDesktopWindow();
                for(int i=0;i<8&&hit!=IntPtr.Zero&&hit!=tab.Handle;i++){
                    Pixel local=point;
                    if(!ScreenToClient(hit,ref local))return false;
                    var next=ChildWindowFromPointEx(hit,local,5); // skip invisible and transparent
                    if(next==hit)break;
                    hit=next;
                }
            }
            if(hit!=tab.Handle){
                var host=outline==null?null:PresentationSource.FromVisual(outline.Child) as HwndSource;
                if(host==null||hit!=host.Handle)return false;
            }
            if(!Terminal.Owns(tab)||!ClientToScreen(tab.Handle,ref origin))return false;
            int grid=GridWord(10),size=GridWord(11),offset=GridWord(12);
            cw=size&65535;ch=size>>16;
            origin.Offset((short)offset,(short)(offset>>16));
            X=Y=-1;
            if(cw>0&&ch>0&&(grid&65535)==source.Cols&&(grid>>16)==source.Height&&
                point.X>=origin.X&&point.Y>=origin.Y){
                X=(point.X-origin.X)/cw;Y=(point.Y-origin.Y)/ch;
            }
            return true;
        }
        internal bool Release(){
            Pixel point,origin;int cw,ch;
            Inside=GetCursorPos(out point)&&Hit(point,out origin,out cw,out ch);
            Hide();return Inside;
        }
        internal bool Hover(){
            if(!Lookup.IsCompleted||Lookup.Result==null||!owner.IsVisible)return false;
            try{
                Pixel point,origin;int cw,ch;
                var grid=Lookup.Result;
                if(!GetCursorPos(out point)||!Hit(point,out origin,out cw,out ch)){CloseOutline();return false;}
                var box=grid.At(X,Y);
                var from=grid.Source(source);
                if(box==null||from==null||box==from){CloseOutline();return false;}
                if(shown==box)return true;
                CloseOutline();
                var root=(FrameworkElement)owner.Content;
                var a=root.PointFromScreen(new Point(origin.X+cw*box.Left,origin.Y+ch*box.Top));
                var b=root.PointFromScreen(new Point(origin.X+cw*(box.Left+box.Width),origin.Y+ch*(box.Top+box.Height)));
                var hint=Label("複製到  "+box.Directory,"#A2F6DC",13);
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
        internal void Hide(){timer.Stop();CloseOutline();}
        public void Dispose(){Hide();}
    }

    sealed class PaneJob {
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
        internal string Run(Session t,int policy,Func<bool> current){
            var tokens=new List<string>{Grid.Digest,Target.Id,new[]{"rename","skip","replace"}[policy]};
            foreach(var item in Items){
                if(!current())throw new OperationCanceledException();
                var box=Grid.Source(item.Snapshot);
                var entry=item.Entry;
                if(box==null||box.Directory!=item.Hit.PaneDirectory||!FilePick.Absolute(entry.Remote)||
                    !SameSource(item,ReadPaneItem(t,item.Snapshot)))
                    throw new IOException("來源或窗格目錄已變更，請重新選取。");
                if(entry.Folder&&(Target.Directory==entry.Remote||Target.Directory.StartsWith(entry.Remote+"/",StringComparison.Ordinal)))
                    throw new IOException("不能將資料夾複製到自己或自己的子目錄。");
                tokens.Add((entry.Folder?"d":entry.Size.ToString(CultureInfo.InvariantCulture))+":"+
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.Remote)));
            }
            if(!current())throw new OperationCanceledException();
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
              case "ok":return "已複製 "+parts[2]+" 項"+(parts[3]=="0"?"":"，略過 "+parts[3]+" 項")+
                  (parts[4]=="0"?"":"，改名 "+parts[4]+" 項")+(parts[5]=="0"?"":"，覆寫 "+parts[5]+" 項");
              default:throw new IOException("複製未完成，請檢查權限、可用空間及目標路徑。");
            }
        }
    }
    static PaneJob PlanPaneCopy(Session t,PaneGrid grid,int x,int y,byte[] start,PaneItem[] batch){
        if(grid==null)return null;
        var origin=grid.Source(start);var dest=grid.At(x,y);
        if(origin==null||dest==null||dest==origin)return null;
        var now=ReadPaneItem(t,start);
        if(now==null||origin.Directory!=now.Hit.PaneDirectory||batch!=null&&!batch.Any(i=>SameSource(i,now)))
            throw new IOException("無法核對拖曳的來源，請重新選取。");
        var items=batch??new[]{now};
        if(items.Length==0||items.Length>32||items.Any(i=>!FilePick.Absolute(i.Entry.Remote)))
            throw new IOException("請從目前窗格選取可辨識的檔案或資料夾。");
        var location=PaneLocation.Decode(Sftp.Operation(t.Engine,Sftp.PaneDrop,
            String.Format(CultureInfo.InvariantCulture,"{0} {1} {2} {3}",grid.Cols,grid.Rows,x,y)),true);
        if(!location.Identity.EndsWith(" "+dest.Id,StringComparison.Ordinal)||location.Path!=dest.Directory)
            throw new IOException("目標窗格或目錄已變更，請重新拖曳。");
        return new PaneJob(grid,dest,items);
    }
    async Task CopyBetweenPanes(Session t,int epoch,PaneRoute route,byte[] start,PaneItem[] batch,Func<bool> current){
        var files=t.Files;
        files.Note="正在核對窗格…";
        try{
            var job=await Task.Run(()=>PlanPaneCopy(t,route.Lookup.Result,route.X,route.Y,start,batch));
            if(job==null||!current()||!Live(t,epoch)){files.Note="未複製。";return;}
            PaneCopyPrompt(t,job,current);
        }catch(Exception ex){
            files.Note="未複製。"+ex.Message;
            if(current())Warn(files.Note);
        }
    }
    void PaneCopyPrompt(Session t,PaneJob job,Func<bool> current){
        var files=t.Files;
        files.Note="已取消複製。";
        var d=Sheet("遠端複製",565,412);
        var root=Body(d);var foot=Footer(root);
        var page=Page("複製 "+job.Items.Length+" 個項目",Tag(t.Target)+"   ·   tmux "+job.Target.Id);
        var dest=Input(page,"目的地",job.Target.Directory,4096);
        dest.IsReadOnly=true;dest.ToolTip=job.Target.Directory;
        var conflict=Choice(page,"同名項目",new[]{"自動重新命名","略過","覆寫一般檔案，略過同名資料夾"},0);
        page.Children.Add(Info("保留來源。略過連結、特殊檔案和已在目的地的項目。"));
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
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=delegate{
            note.Text=files.Cancel?"正在取消…":job.Status;
            bar.IsIndeterminate=job.Percent<0;bar.Value=Math.Max(0,job.Percent);
        };
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(busy){files.Cancel=true;stop.IsEnabled=false;e.Cancel=true;}
        };
        d.Closed+=delegate{timer.Stop();};
        start.Click+=async delegate{
            if(busy||!current())return;
            int policy=conflict.SelectedIndex;
            if(policy==2&&MessageBox.Show(d,"確定覆寫目的地的同名一般檔案？已覆寫的內容無法復原。",
                "確認覆寫",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            busy=true;start.IsEnabled=conflict.IsEnabled=false;
            files.Note="正在遠端複製…";
            note.Visibility=bar.Visibility=Visibility.Visible;timer.Start();
            try{
                files.Note=await Task.Run(()=>job.Run(t,policy,current));
                files.Loaded=false;
                if(!files.Note.Contains("略過")&&!files.Note.Contains("改名")){
                    busy=false;d.Close();
                }
            }catch(OperationCanceledException){
                files.Note="已取消複製，已完成的項目會保留。";
            }catch(Exception ex){files.Error=true;files.Note=ex.Message+" 已完成的項目可能保留。";}
            finally{
                busy=false;timer.Stop();bar.Visibility=Visibility.Collapsed;
                note.Text=files.Note;stop.Content="關閉";stop.IsEnabled=true;start.Visibility=Visibility.Collapsed;
                LogTransfer(t,files.Note+"   ·   "+job.Target.Directory);
                if((locked||closing)&&d.IsVisible)d.Close();
            }
        };
        d.ShowDialog();
    }
 }
}
