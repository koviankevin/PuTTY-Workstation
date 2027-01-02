using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Workstation {
 internal partial class Workspace {
    static Uri WebAddress(string value){
        if(String.IsNullOrEmpty(value)||value.Length>4096||Regex.IsMatch(value,@"[\p{Cc}\p{Cf}\s\\]"))return null;
        string token=value.TrimStart('(','[','<','\'','"').TrimEnd('>',',','.',';','\'','"');
        if(token.EndsWith(")")&&token.Count(c=>c==')')>token.Count(c=>c=='('))token=token.TrimEnd(')');
        if(token.EndsWith("]")&&!token.Contains("://["))token=token.TrimEnd(']');
        Uri uri;
        if(!Regex.IsMatch(token,@"\Ahttps?://",RegexOptions.IgnoreCase)||
           !Uri.TryCreate(token,UriKind.Absolute,out uri)||uri.UserInfo!=""||
           uri.Host==""||uri.Port<1||uri.Port>65535)return null;
        return uri;
    }
    // Physical cells stay local. Only numeric coordinates go over SSH.
    internal abstract class PaneSnapshot {
        protected readonly string[] rows;
        protected readonly int row,column;
        protected readonly int[] fields;
        protected PaneSnapshot(byte[] data){
            if(data.Length<=28||data.Length%2!=0)throw new InvalidDataException();
            fields=Enumerable.Range(0,7).Select(i=>FilePick.Number(data,i*4)).ToArray();
            rows=Encoding.Unicode.GetString(data,28,data.Length-28).TrimEnd('\0').Split(new[]{"\r\n"},StringSplitOptions.None);
            row=fields[5]-fields[4];column=fields[6]-1;
            if(fields.Any(x=>x<0||x>99999)||row<0||row>=rows.Length||column<0||column>=rows[row].Length)
                throw new InvalidDataException();
        }
        protected string Request(int extra){
            return String.Join(" ",fields.Take(6).Concat(new[]{extra}).Select(x=>x.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        protected int LastRow {get{return fields[4]+rows.Length-1;}}
    }
    internal sealed class PaneFile : PaneSnapshot {
        internal int Cols {get{return fields[0];}}
        internal int Height {get{return fields[1];}}
        internal int Left {get{return fields[2];}}
        internal int Width {get{return fields[3];}}
        internal int Row {get{return fields[5];}}
        internal readonly List<int[]> Marks=new List<int[]>();
        internal PaneFile(byte[] data):base(data){}
        internal string Coordinates {get{return Request(LastRow);}}
        internal string Fragment {get{return FilePick.Reference(rows[row],column);}}
        internal FilePick Confirmed(byte[] reply){
            if(reply.Length>5600)return null;
            var m=Regex.Match(Encoding.ASCII.GetString(reply),
                @"\APW-FILE-1 ([0-9]{1,5}) ([0-9]{1,5}) ([a-f0-9]{64}) ([A-Za-z0-9+/]{1,5464}={0,2})\r?\n?\z");
            if(!m.Success)return null;
            int prefix=Int32.Parse(m.Groups[1].Value),length=Int32.Parse(m.Groups[2].Value);
            int first=row,remaining=prefix;
            while(first>0&&remaining>0)remaining-=rows[--first].Length;
            if(remaining!=0||length<=prefix+column)return null;
            string visible=String.Concat(rows.Skip(first));
            if(length>visible.Length)return null;
            string line=visible.Substring(0,length);
            using(var sha=System.Security.Cryptography.SHA256.Create()){
                var hash=sha.ComputeHash(Encoding.UTF8.GetBytes(line));
                if(BitConverter.ToString(hash).Replace("-","").ToLowerInvariant()!=m.Groups[3].Value)return null;
            }
            // The remainder of the physical end row must still be blank.
            int end=length-prefix;
            for(int i=row;i<rows.Length;i++){
                if(end<=rows[i].Length){
                    if(rows[i].Substring(end).Trim(' ').Length!=0)return null;
                    break;
                }
                end-=rows[i].Length;
            }
            // Split the logical name back into the original physical rows.
            // Offsets are UTF-16 units, converted to cells by the terminal.
            Marks.Clear();
            int start,size;
            FilePick.Token(line,prefix+column,out start,out size);
            for(int i=first,pos=0;i<rows.Length&&pos<start+size;i++){
                int from=Math.Max(0,start-pos),to=Math.Min(rows[i].Length,start+size-pos);
                if(from<to)Marks.Add(new[]{fields[4]+i,fields[2],from,to});
                pos+=rows[i].Length;
            }
            return new FilePick{Name=FilePick.Reference(line,prefix+column),
                PaneDirectory=PaneLocation.DirectoryName(m.Groups[4].Value)};
        }
    }
    sealed class PaneLink : PaneSnapshot {
        internal readonly string Coordinates;
        readonly int hit,skip;
        internal PaneLink(byte[] data):base(data){
            var start=Regex.Match(rows[0],@"(?:^|\s)[(<\[""']*(https?://[^\s│┃║]*)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(!start.Success)throw new InvalidDataException();
            skip=start.Groups[1].Index;
            hit=rows.Take(row).Sum(s=>s.Length)+column-skip;
            Coordinates=Request(skip);
        }
        internal Uri Confirmed(byte[] reply){
            if(reply.Length>22000)return null;
            var m=Regex.Match(Encoding.ASCII.GetString(reply),@"\APW-URL-1 ([A-Za-z0-9+/]+={0,2})\r?\n?\z");
            if(!m.Success)return null;
            string value=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(m.Groups[1].Value));
            if(hit<0||hit>=value.Length||!String.Concat(rows).Substring(skip).StartsWith(value,StringComparison.Ordinal))
                return null;
            // A shorter link is valid only at whitespace or a real line end.
            int end=skip+value.Length;
            foreach(string row in rows){
                if(end<=row.Length)
                    return end==row.Length||Char.IsWhiteSpace(row[end])?WebAddress(value):null;
                end-=row.Length;
            }
            return null;
        }
    }
    async void Visit(Session t,Uri uri){
        if(uri==null||locked||t!=active||!tabs.Contains(t))return;
        int epoch=t.Epoch;
        try{
            if(uri.IsLoopback){
                if(uri.HostNameType==UriHostNameType.IPv6){
                    Warn("目前自動轉送只支援 IPv4 本機服務。");return;
                }
                var rule=t.Tunnels.FirstOrDefault(x=>!x.Reverse&&!x.Pending&&x.Dest==uri.Port&&x.Host=="127.0.0.1");
                int local=rule==null?LocalPort(uri.Port):rule.Source;
                var dest=new UriBuilder(uri){Host="127.0.0.1",Port=local}.Uri;
                if(!Ask((rule==null?"建立本機 SSH 轉送並開啟瀏覽器？":"使用現有的 SSH 轉送開啟瀏覽器？")+
                    "\n\n"+(local!=uri.Port?"使用替代本機埠 "+local+"\n":"")+t.Target.Endpoint+"    ·    遠端 127.0.0.1:"+uri.Port+"\n"+dest.AbsoluteUri))return;
                if(!Live(t,epoch)||active!=t)return;
                if(rule==null){
                    if(t.Files.Busy)throw new IOException("此分頁忙碌，請稍後重試。");
                    rule=new Tunnel(false,local.ToString(),"127.0.0.1",uri.Port.ToString());
                    t.Files.Busy=true;
                    int result;
                    try{result=await Task.Run(()=>rule.Apply(t,'+'));}
                    finally{t.Files.Busy=false;}
                    if(!Live(t,epoch))return;
                    if(result!=1)throw new IOException("未能建立轉送，請檢查本機連接埠。");
                    t.Tunnels.Add(rule);
                }
                uri=dest;
            }else if(!Ask("用預設瀏覽器開啟下列網址？\n\n"+uri.AbsoluteUri))return;
            if(Live(t,epoch)&&active==t)
                using(var browser=Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true})){}
        }catch(Exception ex){Warn("無法開啟連結。"+ex.Message);}
    }
    static string InsertPaths(string[] targets){
        if(targets.Length==0||targets.Any(x=>!FilePick.Absolute(x)))throw new IOException("請指定絕對路徑。");
        var text=String.Join(" ",targets.Select(p=>Regex.IsMatch(p,@"\A[/a-zA-Z0-9_.-]+\z")?
            p:"'"+p.Replace("'","'\\''")+"'"));
        if(Encoding.UTF8.GetByteCount(text)>8192)throw new IOException("路徑過長，請分批上傳。");
        return text;
    }
    static void CheckDropSources(string[] paths){
        if(paths.Length==0||paths.Length>32||paths.Any(p=>!Regex.IsMatch(p,@"\A[A-Za-z]:\\")||
           p.IndexOf(':',2)>=0||Regex.IsMatch(p,@"[\p{Cc}\p{Cf}]")||!RemoteDrag.ValidName(Path.GetFileName(p))))
            throw new IOException("請拖入 1 至 32 個本機檔案或資料夾。");
        if(paths.Any(p=>(File.GetAttributes(LocalIO(p))&FileAttributes.ReparsePoint)!=0))
            throw new IOException("請直接選取本機檔案或資料夾，不能拖入連結。");
    }
    static string[] DropTargets(string dir,string[] paths){
        if(!FilePick.Absolute(dir)||dir.Split('/').Any(x=>x==".."||x=="."))
            throw new IOException("請輸入遠端絕對目錄。");
        CheckDropSources(paths);
        return Destinations(dir,paths);
    }
    sealed class DropLocation {
        internal readonly string Directory,Label;
        internal readonly PaneLocation Pane;
        internal bool CanPaste {get{return Directory!=""&&(Pane==null||Pane.Active);}}
        internal DropLocation(string path,string label,PaneLocation pane=null){Directory=path;Label=label;Pane=pane;}
    }
    static string DropPoint(byte[] data){
        if(data.Length<16)throw new InvalidDataException();
        int cols=FilePick.Number(data,0),rows=FilePick.Number(data,4);
        int x=FilePick.Number(data,8),y=FilePick.Number(data,12);
        if(cols>4096||rows>4096||x<0||y<0||x>=cols||y>=rows)return null;
        return String.Format(System.Globalization.CultureInfo.InvariantCulture,"{0} {1} {2} {3}",cols,rows,x,y);
    }
    static async Task<DropLocation> DropDirectory(Session t,int epoch,string point){
        if(point!=null)try{
            var reply=await Query(t,epoch,Sftp.PaneDrop,point);
            if(Encoding.ASCII.GetString(reply).StartsWith("PW-CWD-1 ",StringComparison.Ordinal)){
                string path=PaneLocation.LookupDirectory(reply);
                if(t.Target.PaneMode!=3)return new DropLocation(path,"目前 Shell 目錄");
                return new DropLocation(FilePick.Absolute(t.Files.Directory)?t.Files.Directory:"",
                    "固定的 SFTP 目錄，請確認絕對路徑");
            }
            var pane=PaneLocation.Decode(reply,true);
            return new DropLocation(pane.Path,"放開滑鼠的 tmux 窗格目錄",pane);
        }catch(IOException){}
        catch(InvalidDataException){}
        catch(FormatException){}
        catch(DecoderFallbackException){}
        return new DropLocation("","無法確認落點，請輸入遠端絕對目錄");
    }
    async Task DropTransfer(Session t,int epoch,string[] paths,string[] targets,bool insert,PaneLocation pane=null,DropProgress drop=null){
        if(insert&&pane!=null&&!pane.Active)throw new IOException("非作用中窗格僅能上傳。");
        if(!Live(t,epoch)||t!=active||t.Files.Busy)throw new IOException("請先確認目前分頁和連線。");
        if(t.Files.Cancel)throw new OperationCanceledException();
        string text=insert?InsertPaths(targets):null;
        if(drop==null)drop=new DropProgress(t,epoch);
        var f=t.Files;f.Busy=f.Transferring=true;f.Cancel=f.Error=false;
        f.Progress="正在掃描…";f.Note="終端上傳   ";
        try{
            int count=await Task.Run(()=>SendTree(t,paths,targets,drop));
            drop.Check();
            f.Note="已上傳 "+count+" 個項目"+(drop.Skipped==0?"":"，略過 "+drop.Skipped+" 個連結、重新分析點或排除項目");
            // Paste only the original roots and only after the whole batch succeeds.
            if(insert)await PasteUpload(t,epoch,text,pane);
        }catch(OperationCanceledException){
            f.Note="已取消上傳，遠端可能保留部分檔案。";throw;
        }catch(Exception ex){
            f.Error=true;f.Note="終端上傳未完成。"+ex.Message;throw;
        }finally{f.Loaded=false;LogTransfer(t,f.Note);FinishRequest(t);}
    }
    async Task PasteUpload(Session t,int epoch,string text,PaneLocation pane){
        if(!Live(t,epoch)||active!=t||t.Files.Cancel)return;
        bool ready=pane==null||await pane.StillActive(t);
        if(!Live(t,epoch)||active!=t||t.Files.Cancel)return;
        if(!ready){LogTransfer(t,"已上傳，無法核對原窗格，未填入路徑。");return;}
        await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Paste,".",text));
    }
    void DropPrompt(Session t,int epoch,string[] paths,DropLocation location){
        var d=Sheet("拖入終端",625,465);var root=Body(d);var foot=Footer(root);
        var page=Page("上傳到終端",Tag(t.Target)+"    ·    "+t.Target.Endpoint);
        var where=Input(page,location.Label,location.Directory,4096);
        var paste=Flag(page,location.CanPaste?"傳輸成功後填入此分頁，不按 Enter":
            "只上傳，不在作用中窗格填入路徑",location.CanPaste);
        paste.IsEnabled=location.CanPaste;
        var resume=Flag(page,"可續傳上傳（含資料夾，需 Python 3，不填入路徑）",false);
        bool restorePaste=false;
        resume.Checked+=delegate{restorePaste=paste.IsChecked==true;paste.IsChecked=false;paste.IsEnabled=false;};
        resume.Unchecked+=delegate{paste.IsEnabled=location.CanPaste;paste.IsChecked=restorePaste;};
        page.Children.Add(Info("資料夾包含子目錄與隱藏檔，略過連結及排除項目。遇到同名項目會停止，不覆寫。"));
        page.Children.Add(Info(String.Join("\n",paths)));
        var status=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(4,0,8,0)};
        var note=Info("");note.TextWrapping=TextWrapping.NoWrap;note.TextTrimming=TextTrimming.CharacterEllipsis;
        var bar=new ProgressBar{Height=4,BorderThickness=new Thickness(0),Foreground=ColorOf("#60E1BE"),Background=ColorOf("#253447")};
        status.Children.Add(note);status.Children.Add(bar);DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);
        root.Children.Add(Scroll(page));
        bool busy=false;
        DropProgress drop=null;
        var start=Link("確認上傳",delegate{},true);var cancel=Link("取消",()=>{if(busy)t.Files.Cancel=true;else d.Close();});
        foot.Children.Add(cancel);foot.Children.Add(start);
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(busy){t.Files.Cancel=true;e.Cancel=!locked;}
        };
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};
        timer.Tick+=delegate{
            if(!busy)return;
            bool stopping=t.Files.Cancel;
            note.Text=stopping?"正在取消…":t.Files.Progress;
            int percent=drop.Percent;
            bar.IsIndeterminate=percent<0;
            bar.Value=Math.Max(0,percent);
        };
        d.Closed+=delegate{timer.Stop();};
        start.Click+=async delegate{
            if(busy||!Live(t,epoch))return;
            busy=true;where.IsEnabled=start.IsEnabled=paste.IsEnabled=resume.IsEnabled=false;
            drop=new DropProgress(t,epoch);
            status.Visibility=bar.Visibility=Visibility.Visible;bar.IsIndeterminate=true;
            note.Text="正在掃描…";note.ToolTip=null;timer.Start();
            try{
                var targets=DropTargets(where.Text,paths);
                if(resume.IsChecked==true){
                    if(t!=active||t.Files.Busy)throw new IOException("請先核對分頁與目的地。");
                    await QueueLocalTree(t,paths,targets,drop);
                    busy=false;d.Close();QueuePanel(t);return;
                }
                await DropTransfer(t,epoch,paths,targets,location.CanPaste&&paste.IsChecked==true,location.Pane,drop);
                busy=false;d.Close();
            }catch(OperationCanceledException){
                note.Text="已取消上傳，遠端可能保留部分檔案。";
            }catch(Exception ex){
                note.Text="未完成。"+ex.Message+" 遠端可能保留部分檔案。";note.ToolTip=note.Text;
            }finally{
                busy=false;timer.Stop();bar.Visibility=Visibility.Collapsed;
                where.IsEnabled=start.IsEnabled=resume.IsEnabled=true;paste.IsEnabled=location.CanPaste&&resume.IsChecked!=true;
            }
        };
        d.ShowDialog();
    }
    void Floating(Session t,int epoch,string value){
        if(!t.Target.SelectionMenu||String.IsNullOrWhiteSpace(value))return;
        var menu=new ContextMenu();
        Func<bool> valid=()=>active==t&&Live(t,epoch);
        Menu(menu,"複製",delegate{if(valid())try{Clipboard.SetText(value);}catch(Exception){Warn("剪貼簿忙碌中。");}});
        Menu(menu,"另存文字…",()=>{if(valid())SaveText(w,"selection.txt",value);});
        string line=value.Trim();
        if(ReadyForFiles(t)&&line.Length<=256&&!line.Contains("\n"))Menu(menu,"搜尋終端",()=>{if(valid())SearchOutput(t,line);});
        var uri=WebAddress(line);
        if(uri!=null)Menu(menu,"開啟網址…",()=>{if(valid())Visit(t,uri);});
        else if(ReadyForFiles(t)&&line.Length<=4096){
            BuildIssue issue=null;
            try{issue=BuildIssue.FromLine(line);}catch(RegexMatchTimeoutException){}
            if(issue!=null)Menu(menu,"跳至來源第 "+issue.Line+" 行",()=>{if(valid())PickedFile(t,new FilePick{Name=issue.Path+":"+issue.Line});});
            else if((line.Contains("/")||line.Contains(".")||FilePick.Line(line)>0)&&!Regex.IsMatch(line,@"[\p{Cc}\p{Cf}]"))
                Menu(menu,"預覽檔案…",()=>{if(valid())PromptCurrent(t,line);});
        }
        if(popup!=null)popup.IsOpen=false;
        popup=menu;menu.Placement=PlacementMode.MousePoint;
        menu.Closed+=delegate{if(popup==menu)popup=null;};menu.IsOpen=true;
    }
    static RemoteEntry TerminalFile(Session t,byte[] bytes,bool inPane){
        FilePick hit;
        if(inPane){
            var pane=new PaneFile(bytes);
            hit=pane.Confirmed(Sftp.Operation(t.Engine,Sftp.PaneFile,pane.Coordinates));
        }else hit=FilePick.Decode(bytes);
        return ResolveHit(t,hit,inPane);
    }
    static RemoteEntry ResolveHit(Session t,FilePick hit,bool inPane){
        const string unresolved="無法核對來源，請讓完整路徑留在即時畫面，或從 SFTP 拖出檔案。";
        if(hit==null||hit.Scrolled||String.IsNullOrWhiteSpace(hit.Name)||hit.Name.Contains("://"))
            throw new IOException(unresolved);
        string name=FilePick.Line(hit.Name)>0?FilePick.Suggest(hit.Name):hit.Name;
        bool directory=name.EndsWith("/");
        name=name.TrimEnd('/');
        if(name==""||name=="~"||name.Contains("\\")||name.Length>4096)
            throw new IOException("請拖曳具名的檔案或資料夾。");
        string dir=hit.PaneDirectory;
        if(!name.StartsWith("/")&&!name.StartsWith("~/")&&!FilePick.Absolute(dir)){
            // An ordinary shell may supply OSC 7. Never borrow the SFTP
            // browser directory or an unrelated foreground tmux pane.
            if(inPane)throw new IOException(unresolved);
            if(t.Target.Follow&&FilePick.Absolute(hit.Hint))dir=hit.Hint;
            else{
                var reply=Sftp.Operation(t.Engine,Sftp.Locate);
                if(!Encoding.ASCII.GetString(reply).StartsWith("PW-CWD-1 ",StringComparison.Ordinal))
                    throw new IOException(unresolved);
                dir=PaneLocation.LookupDirectory(reply);
            }
        }
        string path=RemotePath(dir,name);
        int slash=path.LastIndexOf('/');
        string leaf=path.Substring(slash+1);
        if(slash<0||!RemoteDrag.ValidName(leaf))
            throw new IOException("Windows 不支援此檔名，請從 SFTP 另存新檔。");
        string parent=slash==0?"/":path.Substring(0,slash);
        var file=Sftp.Run(t.Engine,Sftp.List,parent,null).FirstOrDefault(e=>e.Name==leaf);
        if(file==null||directory&&!file.Folder)throw new IOException("找不到檔案或資料夾，請確認路徑或從 SFTP 拖出。");
        if(file.Special||!file.Folder&&file.Size>Int64.MaxValue)
            throw new IOException("只能拖出一般檔案或資料夾，不跟隨連結。");
        file.Remote=Sftp.Join(parent,leaf);
        return file;
    }
    bool StartTerminalDrag(RemoteDrag drag){
        // Explorer interprets Shift as move and Ctrl+Shift as link. Our
        // virtual file is copy-only. Leave all physical key states alone.
        if(GetAsyncKeyState(16)>=0)return drag.Start();
        var tip=new Popup{IsHitTestVisible=false,AllowsTransparency=true,PlacementTarget=w,
            Placement=PlacementMode.MousePoint,HorizontalOffset=14,VerticalOffset=16,
            Child=new Border{Background=ColorOf("#162334"),Padding=new Thickness(10,6,10,6),
                Child=Label("放開 Ctrl + Shift，繼續按住左鍵", "#DDEAF6",13)}};
        drag.ShiftReleased=()=>tip.IsOpen=false;
        try{tip.IsOpen=true;return drag.Start();}
        finally{tip.IsOpen=false;drag.ShiftReleased=null;}
    }
    async Task DragTerminalFile(Session t,int epoch,byte[] bytes,bool inPane,bool automatic,PaneItem[] batch=null,bool insert=false){
        int button=System.Windows.Forms.SystemInformation.MouseButtonsSwapped?2:1;
        if(GetAsyncKeyState(button)>=0||GetAsyncKeyState(27)<0)return;
        var state=t.Files;int revision=t.DirectoryRevision;
        state.Busy=state.Transferring=true;state.Error=state.Cancel=false;
        state.Note="準備從終端下載…";
        var hoverTabs=new TabHover();
        Func<bool> current=()=>!locked&&!closing&&(t==active||(active!=null&&active==hoverTabs.Activated))&&!state.Cancel&&!t.Retrying&&
            epoch==t.Epoch&&revision==t.DirectoryRevision;
        try{
            var source=!inPane?Task.Run(()=>TerminalFile(t,bytes,false)):null;
            using(var route=new PaneRoute(t,w,inPane?bytes:null))
            using(var drag=!inPane?new RemoteDrag(t,source,current):
                RoutedDrag(t,route,batch,bytes,current)){
                route.Insert=insert;route.Tabs=hoverTabs;drag.Route=route;
                bool copied=false;Exception failure=null;
                // OLE may return immediately on Escape. Keep the tab's
                // bridge reserved until any outstanding metadata call ends.
                try{copied=StartTerminalDrag(drag);}
                catch(Exception ex){failure=ex;}
                finally{if(route!=null)route.Hide();}
                if(route!=null){
                    await route.Drain();
                    if(route.Inside&&failure==null&&current()&&!drag.UserCancelled&&!drag.Requested){
                        if(drag.Manifest!=null){
                            drag.Cancel();
                            try{await drag.Manifest;}catch(Exception){}
                            if(!current())return;
                        }
                        if(!inPane||route.Valid&&(route.Lookup.Result==null||route.Maps[route.Receiver].Result==null)){
                            if(route.Receiver==t||!route.Valid||route.X<0||route.Y<0||
                                route.X>=route.Cols||route.Y>=route.Rows)return;
                            var receiver=route.Receiver;
                            var point=String.Format(System.Globalization.CultureInfo.InvariantCulture,
                                "{0} {1} {2} {3}",route.Cols,route.Rows,route.X,route.Y);
                            var location=await Task.Run(()=>{
                                var reply=Sftp.Operation(receiver.Engine,Sftp.PaneDrop,point);
                                return new DropLocation(PaneLocation.LookupDirectoryForDrop(reply),"放開滑鼠的位置");
                            });
                            var items=batch==null?new[]{source==null?await Task.Run(()=>TerminalFile(t,bytes,true)):await source}:
                                await Task.Run(()=>batch.Select(i=>{
                                    var now=ReadPaneItem(t,i.Snapshot);
                                    if(!SameSource(i,now))throw new IOException("來源已變更。");
                                    return now.Entry;
                                }).ToArray());
                            if(current()&&route.Valid)await OfferRelay(new RemoteClip{From=t,Epoch=epoch,Items=items},
                                receiver,receiver.Epoch,location,()=>current()&&route.Valid);
                        }else await CopyBetweenPanes(t,epoch,route,bytes,batch,current);
                        return;
                    }
                    if(drag.Manifest==null){
                        if(failure!=null)throw failure;
                        state.Note="已取消拖曳。";return;
                    }
                }
                bool interrupted=failure!=null&&!drag.UserCancelled;
                if(!copied&&!drag.Manifest.IsCompleted)drag.Cancel();
                RemoteEntry[] entries=null;
                try{entries=await drag.Manifest;}
                catch{
                    // Unresolved plain text is a normal miss in automatic mode.
                    // Errors after resolving a real item still reach the user.
                    if(automatic&&source!=null&&source.IsFaulted){state.Note="未確認下載來源。";return;}
                    if(!drag.UserCancelled&&current())throw;
                }
                if(interrupted&&current())throw new IOException(failure.Message,failure);
                if(!current()||drag.UserCancelled){
                    state.Note=drag.Requested?"已停止下載，已複製的項目可能保留。":"已取消拖曳。";
                    if(drag.Requested)LogTransfer(t,state.Note);
                    return;
                }
                if(drag.Failed)throw new IOException("下載中斷，請核對本機檔案。");
                string label=batch==null?entries[0].Name:batch.Length+" 個項目";
                state.Note=copied?"已交給檔案總管下載   ·   "+label+drag.Summary:"已取消拖曳。";
                if(copied)LogTransfer(t,state.Note);
            }
        }catch(Exception ex){
            if(!current()){state.Note="已取消拖曳。";return;}
            state.Error=true;state.Note=ex.Message;LogTransfer(t,state.Note);
            Warn("無法拖出檔案。"+ex.Message);
        }finally{FinishRequest(t);}
    }
    async void SmartAction(Session t,int kind){
        int epoch=t.Epoch;
        if(locked||!w.IsEnabled||!Live(t,epoch))return;
        // 16/17 are Ctrl clicks, 18/19 are Ctrl drags. The explicit
        // Ctrl+Shift actions retain their manual fallback and token menu.
        bool automatic=kind>=16;
        TaskCompletionSource<bool> hover=null;
        try{
            if(kind==9&&t!=active&&!Select(t))return;
            if(active!=t)return;
            if(kind!=11){
                t.HoverRevision++;
                if(t.Picks.Tail!=null)await t.Picks.Tail;
                if(t.HoverRead!=null)await t.HoverRead.Task;
                if(!Live(t,epoch)||t!=active||!w.IsEnabled||locked)return;
            }
            if((automatic||kind==8||kind==12||kind==11)&&t.RemotePriority)return;
            if(t.Files.Busy){if(kind==9)Warn("正在傳輸或查詢，請稍後再拖入檔案。");return;}
            if(kind==11)t.HoverRead=hover=new TaskCompletionSource<bool>();
            t.Files.Busy=true;
            byte[] bytes;
            try{bytes=await Task.Run(()=>Sftp.Operation(t.Engine,15,".",((char)kind).ToString()));}
            finally{t.Files.Busy=false;}
            if(!Live(t,epoch)||t!=active||!w.IsEnabled)return;
            if(kind==26){
                await DragTerminalFile(t,epoch,bytes,true,false,null,true);
            }else if(kind==25||kind==28){
                await TerminalMenu(t,epoch,bytes,kind==25);
            }else if(kind==14||kind==15||kind==18||kind==19){
                await DragTerminalFile(t,epoch,bytes,kind==15||kind==19,automatic);
            }else if(kind==13||kind==17){
                int revision=t.DirectoryRevision;
                var pane=new PaneFile(bytes);
                FilePick file=null;
                try{file=pane.Confirmed(await Query(t,epoch,Sftp.PaneFile,pane.Coordinates));}
                catch(IOException){}
                catch(InvalidDataException){}
                catch(FormatException){}
                catch(DecoderFallbackException){}
                if(!Live(t,epoch)||active!=t||!w.IsEnabled||locked||t.DirectoryRevision!=revision)return;
                if(file==null){
                    if(!automatic&&pane.Fragment!="")FilePrompt(w,t,pane.Fragment,null,true);
                    return;
                }
                var uri=WebAddress(file.Name);
                if(uri!=null)Visit(t,uri);
                else if(automatic)PickedFile(t,file,true);
                else if(file.Name!=""&&!SmartToken(t,file))PickedFile(t,file);
            }else if(kind==12){
                Uri url=null;
                try{
                    var link=new PaneLink(bytes);
                    url=link.Confirmed(await Query(t,epoch,Sftp.PaneUrl,link.Coordinates));
                }catch(IOException){}
                catch(InvalidDataException){}
                catch(FormatException){}
                catch(DecoderFallbackException){}
                if(!Live(t,epoch)||active!=t||!w.IsEnabled||locked)return;
                if(url!=null)Visit(t,url);
                else Warn("無法核對完整網址。請放大 tmux 窗格後再點一次。");
            }else if(kind==9){
                string point=DropPoint(bytes);
                string[] paths=Encoding.Unicode.GetString(bytes,16,bytes.Length-16).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
                CheckDropSources(paths);
                int revision=t.DirectoryRevision;
                var location=await DropDirectory(t,epoch,point);
                if(!Live(t,epoch)||t!=active||!w.IsEnabled||revision!=t.DirectoryRevision)return;
                DropPrompt(t,epoch,paths,location);
            }else if(kind==10)Floating(t,epoch,Encoding.Unicode.GetString(bytes).TrimEnd('\0'));
            else{
                var hit=FilePick.Decode(bytes);
                if(kind==11){
                    if(!t.Target.Hover||hit.Scrolled||!ControlHeld())return;
                    if(t.Target.PaneMode!=0)hit.Hint=ProjectRoot(t);
                    await HoverFile(t,epoch,hit);return;
                }
                var uri=WebAddress(hit.Name);
                if(uri!=null)Visit(t,uri);
                else if(kind==16)PickedFile(t,hit,true);
                else if(kind==7){
                    if(t.Target.PaneMode!=0)hit.Hint=ProjectRoot(t);
                    if(!SmartToken(t,hit))PickedFile(t,hit);
                }
            }
        }catch(Exception e){if(!automatic&&Live(t,epoch)&&t==active&&kind!=10&&kind!=11)Warn(e.Message);}
        finally{if(hover!=null){t.HoverRead=null;hover.TrySetResult(true);}}
    }
 }
}
