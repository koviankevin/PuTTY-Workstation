using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Workstation {
 internal class RemoteEntry {
    public string Name;
    public ulong Size;
    public bool Folder,Special;
    public string DisplayName {get{return Name;}}
    public string Glyph {get{return Folder?"\uE8B7":"\uE8A5";}}
    public string GlyphColor {get{return Folder?"#F0C887":"#91B5D4";}}
    public string Relative,Remote;
    internal string Identity,ContentHash;
    internal bool Replaced;
    public string DisplaySize {get{
        if(Folder||Size==UInt64.MaxValue)return "";
        if(Size<1024)return Size+" B";
        if(Size<1048576)return (Size/1024.0).ToString("0.#")+" KiB";
        if(Size<1073741824)return (Size/1048576.0).ToString("0.#")+" MiB";
        return (Size/1073741824.0).ToString("0.##")+" GiB";
    }}
 }
 internal class FileState {
    public string Directory=".", Note="";
    internal string Reveal;
    public bool Open, Busy, Error, Loaded, PendingOpen;
#if TEST_BUILD
    internal Action<long> ProgressProbe;
#endif
    public volatile bool Cancel;
    public volatile string Progress="";
    public bool Transferring;
    public List<RemoteEntry> Entries=new List<RemoteEntry>();
 }
 internal static class Sftp {
    internal const int List=1,Get=2,Put=3,Frame=256*1024;
    static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
    static void Number(Stream stream,int value){
        for(int i=24;i>=0;i-=8)stream.WriteByte((byte)(value>>i));
    }
    static uint Next(Stream input){
        uint v=0;
        for(int i=0;i<4;i++){int b=input.ReadByte();if(b<0)throw new EndOfStreamException();v=(v<<8)|(byte)b;}
        return v;
    }
    static byte[] Bytes(Stream input,uint limit){
        uint n=Next(input);
        if(n>limit)throw new InvalidDataException("SFTP 回應超過大小限制。");
        byte[] data=new byte[n];
        int offset=0;
        while(offset<data.Length){
            int got=input.Read(data,offset,data.Length-offset);
            if(got==0)throw new EndOfStreamException();offset+=got;
        }
        return data;
    }
    static void Validate(string path){
        if(String.IsNullOrEmpty(path)||utf8.GetByteCount(path)>4096||Regex.IsMatch(path,@"[\p{Cc}\p{Cf}]"))
            throw new InvalidDataException("遠端路徑無效或太長。");
    }
    public static string Join(string dir,string name){
        if(String.IsNullOrEmpty(name)||name.Contains("/")||name.Contains("\\")||name=="."||name=="..")throw new InvalidDataException();
        string result=dir.TrimEnd('/')+"/"+name;Validate(result);return result;
    }
    public static string Parent(string dir){
        dir=dir.TrimEnd('/');
        if(dir=="")return "/";
        if(dir==".")return "..";
        if(dir==".."||dir.EndsWith("/.."))return dir+"/..";
        int i=dir.LastIndexOf('/');return i<0?".":i==0?"/":dir.Substring(0,i);
    }
    internal const int Mkdir=6,Clean=7,Paste=8,Inspect=9,History=10,Preview=11;
    internal const int Screen=20,Health=24,Studio=28,KeyTest=29,Ready=30,Locate=39,PaneUrl=40,PaneFile=41,PaneDrop=42,PaneMap=43,PaneCopy=44;
    internal const int WorkspacePoint=45,RememberPoint=46,PaneHistory=47,PaneSearch=48;
    internal static string CopyStream(Process engine,string request,Func<bool> stop,Action<string> progress){
        byte[] data=utf8.GetBytes(request);
        if(data.Length==0||data.Length>=Frame)throw new InvalidDataException("路徑清單太長，請分批複製。");
        int op=PaneCopy;bool more=false;
        try{
            for(;;){
                var reply=Exchange(engine,op,op==PaneCopy?".":"",data,data.Length,out more);
                string text=utf8.GetString(reply).TrimEnd('\n');
                if(!more)return text;
                progress(text);
                op=Continue;
                data=new[]{(byte)(stop()?'-':'+')};
            }
        }finally{if(more)Cancel(engine);}
    }
    internal static byte[] Operation(Process engine,int op,string path=".",string text=""){
        Validate(path);bool extra;var body=utf8.GetBytes(text);
        if(body.Length>(op==Studio?Frame-1:8192))throw new InvalidDataException();
        var answer=Exchange(engine,op,path,body,body.Length,out extra);
        if(extra){Cancel(engine);throw new IOException("回應不完整。");}
        return answer;
    }
    internal static void Image(Process engine,string remote,byte[] bytes,Action<long,long> report){
        using(var input=new MemoryStream(bytes,false))SendStream(engine,remote,input,report);
    }
    const int More=6,Continue=4,Abort=5;
    static readonly byte[] Empty=new byte[0];

    // The UI owns the local file handle. Each response acknowledges exactly
    // one frame, so the server cannot get ahead of the reader or writer.
    static byte[] Exchange(Process engine,int op,string path,byte[] data,int count,out bool more){
        if(op<=Put)Validate(path);
        var name=utf8.GetBytes(path);
        Stream writer=engine.StandardInput.BaseStream,reader=engine.StandardOutput.BaseStream;
        writer.WriteByte((byte)op);Number(writer,name.Length);Number(writer,count);
        writer.Write(name,0,name.Length);
        if(count!=0)writer.Write(data,0,count);
        writer.Flush();
        int status=reader.ReadByte();if(status<0)throw new EndOfStreamException();
        var reply=Bytes(reader,op==List?4096u*4112:op==Preview?16777217u:op==History||op==32?2097152u:Frame);
        more=status==More;
        if(status!=0&&!more){
            string[] errors={"","請先登入並確認主機支援 SFTP。","無法開啟，請檢查權限、路徑或同名檔案。",
                "目錄超過 65,536 項或清單過大，請輸入子目錄路徑。","SFTP 操作未完成。","SFTP 逾時。"};
            if(status==1||status==4||status==5)throw new Workspace.RetryTransfer(errors[status]);
            throw new IOException(status<errors.Length?errors[status]:errors[4]);
        }
        return reply;
    }
    static void Cancel(Process engine){
        try{bool ignored;Exchange(engine,Abort,"",Empty,0,out ignored);}catch(IOException){}
        catch(InvalidOperationException){}
    }
    internal sealed class Reader : IDisposable {
        readonly Process engine;
        readonly string path;
        bool started,more,disposed;
        byte[] frame=Empty;
        int index;
        public long Position {get;private set;}
        public Reader(Process owner,string remote){engine=owner;path=remote;Validate(path);}
        public void Seek(long pos){
            if(pos<0||disposed)throw new IOException();
            if(Position==pos)return;
            if(more)Cancel(engine);
            Position=pos;index=0;frame=Empty;more=started=false;
        }
        bool Fill(){
            if(started&&!more)return false;
            byte[] offset=Empty;
            if(!started&&Position!=0){
                offset=BitConverter.GetBytes(Position);if(BitConverter.IsLittleEndian)Array.Reverse(offset);
            }
            more=false;
            frame=Exchange(engine,started?Continue:Get,started?"":path,offset,offset.Length,out more);
            started=true;index=0;
            if(more&&frame.Length==0)throw new InvalidDataException();
            return frame.Length!=0;
        }
        public int Read(byte[] buffer,int count,Func<bool> cancelled=null){
            if(disposed)throw new ObjectDisposedException("SFTP");
            if(count<0||count>buffer.Length)throw new ArgumentOutOfRangeException();
            int done=0;
            while(done<count){
                if(cancelled!=null&&cancelled())throw new OperationCanceledException();
                if(index==frame.Length&&!Fill())break;
                int n=Math.Min(count-done,frame.Length-index);
                Buffer.BlockCopy(frame,index,buffer,done,n);
                index+=n;Position=checked(Position+n);done+=n;
            }
            return done;
        }
        public void Dispose(){
            if(disposed)return;
            if(more)Cancel(engine);
            disposed=true;frame=Empty;
        }
    }
    static void Send(Process engine,string remote,string local,Action<long,long> report){
        using(var file=new FileStream(Workspace.LocalIO(local),FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan)){
            SendStream(engine,remote,file,report);
        }
    }
    internal static void ResumeWrite(Process engine,string remote,long start,Func<byte[],int,int> read){
        Validate(remote);
        if(!Regex.IsMatch(remote,@"\/\.pw-[a-f0-9]{32}\.part\z")||start<0)throw new InvalidDataException();
        var buffer=new byte[Frame];bool first=true,more=false;
        try{
            do{
                bool seek=first&&start!=0;int prefix=seek?8:0;
                int count=read(buffer,prefix);
                if(seek){
                    if(count==0)throw new EndOfStreamException();
                    for(int i=0;i<8;i++)buffer[i]=(byte)(start>>(56-8*i));
                }
                more=false;
                Exchange(engine,first?(seek?31:Put):Continue,first?remote:"",buffer,count+prefix,out more);
                if(more!=(count>0))throw new IOException("區塊回應不一致。");
                first=false;
            }while(more);
        }finally{if(more)Cancel(engine);}
    }
    static void SendStream(Process engine,string remote,Stream file,Action<long,long> report){
        {
            byte[] buffer=new byte[Frame];
            bool more=false,first=true;
            try{
                do{
                    int n=file.Read(buffer,0,buffer.Length);
                    more=false;
                    Exchange(engine,first?Put:Continue,first?remote:"",buffer,n,out more);
                    if(more!=(n>0))throw new InvalidDataException();
                    first=false;
                    if(report!=null)report(file.Position,file.Length);
                }while(more);
            }finally{if(more)Cancel(engine);}
        }
    }
    static void Save(Process engine,string remote,string local,Action<long,long> report,long length){
        var destination=Workspace.LocalIO(Path.GetFullPath(local));
        if(File.Exists(destination))throw new IOException("本機已有同名檔案。");
        string tmp=Workspace.LocalIO(Path.Combine(Path.GetDirectoryName(destination),".putty-"+Guid.NewGuid().ToString("N")+".part"));
        bool created=false;
        try{
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan)){
                created=true;
                using(var input=new Reader(engine,remote)){
                    byte[] buffer=new byte[Frame];int n;
                    while((n=input.Read(buffer,buffer.Length))!=0){
                        if(length>=0&&input.Position>length)throw new IOException("遠端檔案大小已改變，請重新整理。");
                        output.Write(buffer,0,n);
                        if(report!=null)report(input.Position,length);
                    }
                    if(length>=0&&input.Position!=length)throw new IOException("檔案長度不符，請重新整理。");
                }
            }
            if(report!=null)report(new FileInfo(tmp).Length,length);
            File.Move(tmp,destination);created=false;
        }finally{if(created)File.Delete(tmp);}
    }
    public static List<RemoteEntry> Run(Process engine,int op,string remote,string local,Action<long,long> report=null,long length=-1,bool strict=false){
        if(op==Put){Send(engine,remote,local,report);return null;}
        if(op==Get){Save(engine,remote,local,report,length);return null;}
        bool more;
        byte[] reply=Exchange(engine,List,remote,Empty,0,out more);
        var result=new List<RemoteEntry>();
        using(var stream=new MemoryStream(reply)){
            while(stream.Position<stream.Length){
                var name=Bytes(stream,4096);
                uint mode=Next(stream);
                ulong size=((ulong)Next(stream)<<32)|Next(stream);
                string s;
                try{s=utf8.GetString(name);}catch(DecoderFallbackException){if(strict)throw;continue;}
                if(s=="."||s=="..")continue;
                if(s==""||s.Contains("/")||s.Contains("\\")||Regex.IsMatch(s,@"[\p{Cc}\p{Cf}]")){
                    if(strict)throw new InvalidDataException("目錄含無效檔名。");continue;
                }
                result.Add(new RemoteEntry{Name=s,Size=size,Folder=(mode&0xF000)==0x4000,Special=(mode&0xF000)!=0x4000&&(mode&0xF000)!=0x8000&&(mode&0xF000)!=0});
            }
        }
        return result.OrderByDescending(e=>e.Folder).ThenBy(e=>e.Name).ToList();
    }
 }
 internal partial class Workspace {
    ListBox Entries {get{return Get<ListBox>("Entries");}}
    RemoteEntry Chosen {get{return Entries.SelectedItem as RemoteEntry;}}
    static bool EditableItem(RemoteEntry entry){
        return Previewable(entry)&&!entry.Folder&&entry.Size<=EditLimit&&!Viewable(entry)&&
            !Regex.IsMatch(entry.Name,@"(?i)\.(pdf|tflite|onnx|bin|zip|7z|gz|xz|tar|so|o|exe|dll|mp4|mp3|wav|pyc)$");
    }
    static bool ReadyForFiles(Session t){
        return t!=null&&Live(t,t.Epoch)&&t.Docked&&Phase(t)==7&&!t.Files.Busy;
    }
    void SetupFiles(){
        SetupDrop();
        Get<Border>("Browser").PreviewKeyDown+=(o,e)=>{
            if(active!=null&&Keyboard.Modifiers==ModifierKeys.Alt&&(e.SystemKey==Key.Left||e.SystemKey==Key.Right)){
                e.Handled=true;HistoryMove(active,e.SystemKey==Key.Left?-1:1);
            }
        };
        Text("Destination").Cursor=Cursors.Hand;
        Text("Destination").MouseLeftButtonUp+=delegate{
            if(active==null||locked)return;
            var menu=new ContextMenu();PaneMenu(menu,active);ShowPopup(menu,active);
        };
        var context=new ContextMenu();
        Menu(context,"預覽",()=>{if(ReadyForFiles(active))PreviewEntry(active,Chosen);});
        Menu(context,"複製遠端項目",()=>{if(active!=null)CopyRemoteItems(active,Entries.SelectedItems.Cast<RemoteEntry>().ToArray(),active.Files.Directory);});
        Menu(context,"貼上遠端項目…",()=>{if(active!=null)PasteRemote(active,active.Files.Directory);});
        Menu(context,"搜尋此目錄…",()=>{
            if(ReadyForFiles(active))SearchRemote(active,"",Chosen!=null&&Chosen.Folder?
                Sftp.Join(active.Files.Directory,Chosen.Name):active.Files.Directory);
        });
        Menu(context,"跨主機比較…",delegate{
            if(active!=null)CompareHosts(active,Chosen==null?active.Files.Directory:Sftp.Join(active.Files.Directory,Chosen.Name));
        });
        Menu(context,"找回編輯草稿…",()=>{if(active!=null)RecoverDrafts(active);});
        Menu(context,"遠端編輯歷史…",()=>{if(active!=null)EditVersions(active);});
        Menu(context,"本機編輯器同步…",delegate{
            if(active!=null&&!active.Files.Busy&&Entries.SelectedItems.Count==1&&Chosen!=null&&!Chosen.Folder&&!Chosen.Special)
                EditRemote(w,active,Sftp.Join(active.Files.Directory,Chosen.Name),true);
            else Warn("請選取一個一般文字檔。");
        });
        Menu(context,"可續傳下載…",delegate{
            if(active==null||active.Files.Busy)return;
            var files=Entries.SelectedItems.Cast<RemoteEntry>().ToArray();
            if(files.Length==0||files.Any(f=>f.Special)){Warn("請選取一般檔案或資料夾。");return;}
            QueueDownloads(active,files.Select(f=>Sftp.Join(active.Files.Directory,f.Name)).ToArray());
        });
        Menu(context,"傳輸佇列與資料夾同步…",()=>{if(active!=null)QueuePanel(active);});
        Menu(context,"比較檔案",delegate{
            var t=active;if(t==null||t.Files.Busy||Entries.SelectedItems.Count!=2)return;
            var pair=Entries.SelectedItems.Cast<RemoteEntry>().Select(e=>new PaneItem{Entry=new RemoteEntry{
                Remote=Sftp.Join(t.Files.Directory,e.Name),Name=e.Name,Size=e.Size,Special=e.Special,Folder=e.Folder}}).ToArray();
            CompareFiles(t,t.Epoch,pair);
        });
        var actions=context.Items.OfType<MenuItem>().ToDictionary(x=>x.Header.ToString());
        Entries.PreviewMouseRightButtonDown+=(o,e)=>{
            var row=ItemsControl.ContainerFromElement(Entries,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row==null)Entries.UnselectAll();
            else if(!row.IsSelected)Entries.SelectedItem=row.Content;
        };
        context.Opened+=delegate{
            var pair=Entries.SelectedItems.Cast<RemoteEntry>().ToArray();
            bool ready=ReadyForFiles(active),valid=ready&&pair.Length>0&&pair.All(x=>!x.Special);
            bool one=valid&&pair.Length==1;
            foreach(var action in actions.Values)action.Visibility=Vis(ready&&pair.Length==0);
            var preview=actions["預覽"];preview.Visibility=Vis(one);
            preview.Header=one&&Chosen.Folder?"預覽資料夾":one&&Chosen.Name.EndsWith(".tflite",StringComparison.OrdinalIgnoreCase)?"預覽模型 · Netron":"預覽";
            actions["複製遠端項目"].Visibility=actions["可續傳下載…"].Visibility=Vis(valid);
            actions["貼上遠端項目…"].Visibility=Vis(ready&&pair.Length==0&&RemoteAvailable());
            actions["搜尋此目錄…"].Visibility=Vis(ready&&(pair.Length==0||one&&Chosen.Folder));
            actions["本機編輯器同步…"].Visibility=Vis(one&&EditableItem(Chosen));
            actions["跨主機比較…"].Visibility=Vis(ready&&(one||pair.Length==0)&&ConnectedTabs().Length>1);
            actions["傳輸佇列與資料夾同步…"].Visibility=Visibility.Visible;
            var compare=actions["比較檔案"];
            compare.Visibility=Vis(valid&&pair.Length==2&&pair.All(e=>!e.Folder));
            compare.Header=PairAction(pair);
        };
        Entries.ContextMenu=context;
        ActionOn("MakeFolder",CreateRemoteFolder);
        ActionOn("Transfers",delegate{if(active!=null)QueuePanel(active);});
        ActionOn("StopFile",delegate{
            if(active==null)return;
            active.Files.Cancel=true;Btn("StopFile").IsEnabled=false;
        });
        ActionOn("Files",delegate{if(active!=null)ToggleFiles(!active.Files.Open);});
        ActionOn("Dismiss",delegate{ToggleFiles(false);});
        ActionOn("Reload",Browse);
        ActionOn("Up",delegate{if(active!=null)BrowseTo(active,Sftp.Parent(active.Files.Directory));});
        ActionOn("Send",Upload);
        ActionOn("Receive",Download);
        ActionOn("PreviewFile",delegate{if(active!=null)PreviewEntry(active,Chosen);});
        Field("Remote").KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;Browse();}};
        Entries.SelectionChanged+=delegate{
            Btn("PreviewFile").Visibility=Vis(Entries.SelectedItems.Count==1&&Previewable(Chosen)&&active!=null&&!active.Files.Busy);
            Btn("Receive").IsEnabled=Entries.SelectedItems.Count==1&&Chosen!=null&&!Chosen.Special&&active!=null&&!active.Files.Busy;};
        Entries.MouseDoubleClick+=delegate(object o,MouseButtonEventArgs e){
            var row=ItemsControl.ContainerFromElement(Entries,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row!=null&&row.IsSelected)EnterEntry();
        };
        Entries.PreviewKeyDown+=delegate(object o,KeyEventArgs e){
            if(e.Key==Key.F2&&Entries.SelectedItems.Count==1&&active!=null&&Previewable(Chosen)&&!Chosen.Folder){
                e.Handled=true;EditRemote(w,active,Sftp.Join(active.Files.Directory,Chosen.Name));return;
            }
            if(e.Key==Key.Space&&Entries.SelectedItems.Count==1&&active!=null&&Previewable(Chosen)){
                e.Handled=true;PreviewEntry(active,Chosen);return;
            }
            if(e.Key==Key.Enter){e.Handled=true;EnterEntry();}
        };
    }
    void EnterEntry(){
        var entry=Chosen;
        if(entry==null||active==null)return;
        if(Viewable(entry)||(!entry.Folder&&Regex.IsMatch(entry.Name,@"(?i)\.(pdf|csv|tsv|md|markdown|txt|log|py|js|ts|c|cpp|h|cs|v|sv|vhd|tcl|sh|json|xml|yaml|yml|svg|vcd|bin|zip|gz|tgz|tar|toml|ini|rpt|out|err)$"))){
            PreviewEntry(active,entry);return;
        }
        if(!entry.Folder){Download();return;}
        try{BrowseTo(active,Sftp.Join(active.Files.Directory,entry.Name));}
        catch(Exception e){Warn(e.Message);}
    }
    void Browse(){if(active!=null)BrowseTo(active,Field("Remote").Text);}
    void ToggleFiles(bool show){
        if(active==null)return;
        var f=active.Files;
        f.Open=show;
        f.PendingOpen=show&&(!f.Loaded||f.Busy||f.Error||f.Entries.Count==0);
        if(!LoadPendingDirectory(active))ShowFiles();
    }
    bool LoadPendingDirectory(Session t){
        var f=t.Files;
        if(!f.PendingOpen||!f.Open||active!=t||f.Busy||!t.Docked||!Live(t,t.Epoch)||Phase(t)!=7)return false;
        f.PendingOpen=false;
        Request(t,Sftp.List,f.Directory,null);
        return true;
    }
    void ShowFiles(){
        pendingDrag=null;
        bool show=active!=null&&active.Files.Open;
        Get<Border>("Browser").Visibility=Vis(show);
        Btn("Files").Background=ColorOf(show?"#23423F":"Transparent");
        if(!show)return;
        var state=active.Files;
        PaneCaption(active);
        Field("Remote").Text=state.Directory;
        Text("FileNote").Text=state.PendingOpen&&!state.Transferring?"等待連線可用後讀取目錄…":state.Note;
        Btn("StopFile").Visibility=Vis(state.Transferring);
        Btn("StopFile").IsEnabled=!state.Cancel;
        Text("FileNote").Foreground=ColorOf(state.Error?"#FFAF9B":"#A8CBD0");
        foreach(string name in new[]{"Send","Up","Reload","MakeFolder"})Btn(name).IsEnabled=!state.Busy;
        Btn("Receive").IsEnabled=false;
        Field("Remote").IsEnabled=Entries.IsEnabled=!state.Busy;
        Entries.ItemsSource=null;
        Entries.ItemsSource=state.Entries;
        if(!state.Busy&&state.Reveal!=null){
            var row=state.Error?null:state.Entries.FirstOrDefault(e=>e.Name==state.Reveal);
            state.Reveal=null;
            if(row!=null){Entries.SelectedItem=row;Entries.ScrollIntoView(row);}
        }
    }

    void Upload(){
        var t=active;if(t==null||t.Files.Busy)return;
        var dialog=new OpenFileDialog{Title="上傳到 "+t.Target.Endpoint+"   "+t.Files.Directory,CheckFileExists=true,Multiselect=true};
        if(dialog.ShowDialog(w)!=true||active!=t)return;
        UploadHere(t,dialog.FileNames);
    }
    void Download(){
        var t=active;var entry=Chosen;
        if(entry==null||t==null||t.Files.Busy)return;
        if(entry.Folder){DownloadFolder(t,entry);return;}
        if(entry.Special){Warn("不下載連結或特殊檔案。");return;}
        string file=RemoteDrag.ValidName(entry.Name)?entry.Name:"download.bin";
        var dialog=new SaveFileDialog{Title="下載新檔案   ·   "+t.Target.Endpoint,FileName=file,OverwritePrompt=false,AddExtension=false};
        string source=t.Files.Directory;int epoch=t.Epoch;
        if(dialog.ShowDialog(w)!=true||active!=t||!Live(t,epoch))return;
        try{
            if(File.Exists(dialog.FileName)||dialog.FileName.IndexOf(':',2)>=0)throw new IOException("請選擇新的檔名。");
            Request(t,Sftp.Get,Sftp.Join(source,entry.Name),dialog.FileName,null,entry.Size<=Int64.MaxValue?(long)entry.Size:-1);
        }catch(Exception e){Warn(e.Message);}
    }
    static void FinishRequest(Session t){
        var state=t.Files;
        state.Busy=state.Transferring=state.Cancel=false;state.Progress="";
        foreach(var v in windows)if(v.active==t&&!v.closing)v.ShowFiles();
    }
    void FileProgress(){
        if(active==null||!active.Files.Transferring||!active.Files.Open)return;
        var state=active.Files;
        Text("FileNote").Text=state.Cancel?"正在取消…":state.Note+state.Progress;
    }
    async void Request(Session t,int op,string remote,string local,string[] batch=null,long length=-1,int historyStep=0){
        var state=t.Files;
        if(state.Busy||!tabs.Contains(t)||closing)return;
        if(op==Sftp.List)state.PendingOpen=false;
        state.Busy=true;state.Error=false;state.Cancel=false;state.Transferring=op!=Sftp.List;
        state.Note=op==Sftp.List?"讀取目錄中…":op==Sftp.Put?"上傳中…":"下載中…";
        if(t==active)ShowFiles();
        int finished=0;
        try{
            if(op==Sftp.List){
                int epoch=t.Epoch;
                var entries=await Task.Run(()=>Sftp.Run(t.Engine,op,remote,null));
                // The initial SSH ready event can arrive during this listing.
                // A disconnect or reconnect invalidates the reply.
                if(epoch!=t.Epoch&&!(epoch==0&&t.Epoch==1&&!t.Retrying)){
                    FinishRequest(t);return;
                }
                state.PendingOpen=false;
                state.Loaded=true;state.Directory=remote;state.Entries=entries;
                t.Trail.Accept(remote,historyStep);
                state.Note=entries.Count==0?"目錄是空的":entries.Count+" 個項目";
            }else{
                string[] paths=batch??new[]{local};
                string[] targets=batch==null?new[]{remote}:Destinations(state.Directory,paths);
                await Task.Run(delegate{
                    for(int i=0;i<paths.Length;i++){
                        if(state.Cancel)throw new OperationCanceledException();
                        string label="  "+(paths.Length==1?"":(i+1)+" / "+paths.Length+"  ")+Path.GetFileName(paths[i]);
                        state.Progress=label;
                        Sftp.Run(t.Engine,op,targets[i],paths[i],delegate(long sent,long total){
                            if(state.Cancel)throw new OperationCanceledException();
#if TEST_BUILD
                            if(state.ProgressProbe!=null)state.ProgressProbe(sent);
                            if(state.Cancel)throw new OperationCanceledException();
#endif
                            state.Progress=label+"\n"+(sent/1048576.0).ToString("0.##")+" MiB"+
                                (total>0?"   ·   "+(100.0*sent/total).ToString("0")+"%":"");
                        },length);
                        finished++;
                    }
                });
                state.Note=(op==Sftp.Put?"已上傳   ":"已下載   ")+(paths.Length>1?paths.Length+" 個檔案":Path.GetFileName(local));
            }
        }catch(OperationCanceledException){
            state.Note=op==Sftp.Put?"已取消，遠端可能有未完成的檔案。":"已取消下載。";
        }catch(Exception e){
            state.Error=true;state.Note=(finished>0?"已完成 "+finished+" 個。":"")+
                (e is IOException?e.Message:"無法完成傳輸，請檢查連線與檔案權限。");
        }
        try{
            if(op==Sftp.Put){
                state.Transferring=false;
                try{state.Entries=await Task.Run(()=>Sftp.Run(t.Engine,Sftp.List,state.Directory,null));state.Loaded=true;}
                catch(Exception){state.Note+="，請重新整理目錄。";}
            }
        }finally{if(op!=Sftp.List)LogTransfer(t,state.Note);FinishRequest(t);}
    }
 }
}
