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
    abstract class PaneSnapshot {
        protected readonly string[] rows;
        protected readonly int row,column;
        readonly int[] fields;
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
    sealed class PaneFile : PaneSnapshot {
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
        if(paths.Length==0||paths.Length>32||paths.Any(p=>!Regex.IsMatch(p,@"\A[A-Za-z]:\\")||Regex.IsMatch(p,@"[\p{Cc}\p{Cf}]")))
            throw new IOException("請拖入 1 至 32 個本機一般檔案。");
        if(paths.Any(p=>!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))
            throw new IOException("終端只接受一般檔案。資料夾請用 SFTP 檔案總管。");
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
    async Task DropTransfer(Session t,int epoch,string[] paths,string[] targets,bool insert,PaneLocation pane=null){
        if(insert&&pane!=null&&!pane.Active)throw new IOException("非作用中窗格僅能上傳。");
        if(!Live(t,epoch)||t!=active||t.Files.Busy)throw new IOException("請先確認目前分頁和連線。");
        if(t.Files.Cancel)throw new OperationCanceledException();
        string text=insert?InsertPaths(targets):null;
        var f=t.Files;f.Busy=f.Transferring=true;f.Cancel=false;
        try{
            for(int i=0;i<paths.Length;i++){
                if(!Live(t,epoch)||f.Cancel)throw new OperationCanceledException();
                var local=paths[i];var remote=targets[i];
                await Task.Run(()=>Sftp.Run(t.Engine,Sftp.Put,remote,local,delegate(long sent,long total){
                    if(f.Cancel)throw new OperationCanceledException();
                    f.Progress=Path.GetFileName(local)+"    "+(sent/1048576.0).ToString("0.##")+" MiB";
                }));
            }
            f.Loaded=false;
            LogTransfer(t,"終端上傳   ·   "+paths.Length+" 個檔案");
            if(insert)await PasteUpload(t,epoch,text,pane);
        }finally{FinishRequest(t);}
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
        var note=Info("使用 SFTP 建立新檔，不覆寫。請確認上傳目錄，傳輸期間請勿切換遠端程式。");
        page.Children.Add(note);
        page.Children.Add(Info(String.Join("\n",paths)));
        root.Children.Add(Scroll(page));
        bool busy=false;
        var start=Link("確認上傳",delegate{},true);var cancel=Link("取消",()=>{if(busy)t.Files.Cancel=true;else d.Close();});
        foot.Children.Add(cancel);foot.Children.Add(start);
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(busy){t.Files.Cancel=true;e.Cancel=!locked;}
        };
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        timer.Tick+=delegate{if(busy)note.Text=t.Files.Cancel?"正在取消…":"上傳中…  "+t.Files.Progress;};
        d.Closed+=delegate{timer.Stop();};
        start.Click+=async delegate{
            if(busy||!Live(t,epoch))return;
            busy=true;where.IsEnabled=start.IsEnabled=paste.IsEnabled=false;timer.Start();
            try{
                var targets=DropTargets(where.Text,paths);
                await DropTransfer(t,epoch,paths,targets,location.CanPaste&&paste.IsChecked==true,location.Pane);
                busy=false;d.Close();
            }catch(Exception ex){
                note.Text="未完成。遠端可能已有部分檔案。"+ex.Message;
            }finally{busy=false;timer.Stop();where.IsEnabled=start.IsEnabled=true;paste.IsEnabled=location.CanPaste;}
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
        if(line.Length<=256&&!line.Contains("\n"))Menu(menu,"搜尋終端",()=>{if(valid())SearchOutput(t,line);});
        var uri=WebAddress(line);
        if(uri!=null)Menu(menu,"開啟網址…",()=>{if(valid())Visit(t,uri);});
        else if(line.Length<=4096&&!Regex.IsMatch(line,@"[\p{Cc}\p{Cf}]"))
            Menu(menu,"預覽檔案…",()=>{if(valid())PromptCurrent(t,line);});
        if(popup!=null)popup.IsOpen=false;
        popup=menu;menu.Placement=PlacementMode.MousePoint;
        menu.Closed+=delegate{if(popup==menu)popup=null;};menu.IsOpen=true;
    }
    async void SmartAction(Session t,int kind){
        int epoch=t.Epoch;
        if(locked||!w.IsEnabled||!Live(t,epoch))return;
        try{
            if(kind==9&&t!=active&&!Select(t))return;
            if(active!=t)return;
            if(t.Files.Busy){if(kind==9)Warn("正在傳輸或查詢，請稍後再拖入檔案。");return;}
            t.Files.Busy=true;
            byte[] bytes;
            try{bytes=await Task.Run(()=>Sftp.Operation(t.Engine,15,".",((char)kind).ToString()));}
            finally{t.Files.Busy=false;}
            if(!Live(t,epoch)||t!=active||!w.IsEnabled)return;
            if(kind==13){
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
                    if(pane.Fragment!="")FilePrompt(w,t,pane.Fragment,null,true);
                    return;
                }
                var uri=WebAddress(file.Name);
                if(uri!=null)Visit(t,uri);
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
                else if(kind==7){
                    if(t.Target.PaneMode!=0)hit.Hint=ProjectRoot(t);
                    if(!SmartToken(t,hit))PickedFile(t,hit);
                }
            }
        }catch(Exception e){if(Live(t,epoch)&&t==active&&kind!=10&&kind!=11)Warn(e.Message);}
    }
 }
}
