using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    internal sealed class ArtifactRules {
        internal string Folder,Patterns,Local;
        internal bool Recursive,DetectChanges,Incremental,Tree,Versioned;
        internal string[] Masks;
        internal static LocalRecord Record(Session t){
            using(var sha=SHA256.Create()){
                string id=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Receipt.SiteKey(t)))).Replace("-","");
                return new LocalRecord("Artifacts",Path.Combine(HomePath,"Artifacts",id+".dat"));
            }
        }
        internal static ArtifactRules Load(Session t){
            using(var record=Record(t)){
                if(!File.Exists(record.FileName))return null;
                return Parse(record.Read<string[]>());
            }
        }
        internal static ArtifactRules Parse(string[] a){
                if((a.Length!=4&&a.Length!=8)||a.Any(x=>x==null))throw new InvalidDataException();
                return new ArtifactRules{Folder=a[0],Patterns=a[1],Local=a[2],Recursive=a[3]=="1",
                    DetectChanges=a.Length>4&&a[4]=="1",Incremental=a.Length>4&&a[5]=="1",Tree=a.Length>4&&a[6]=="1",Versioned=a.Length>4&&a[7]=="1"}.Validate();
        }
        internal ArtifactRules Validate(){
            if(Folder!="."&&!FilePick.Absolute(Folder)&&!(Folder.StartsWith("./")&&FilePick.Absolute(Folder.Substring(1))))
                throw new IOException("目錄請用完整路徑、. 或 ./子目錄。");
            Masks=Patterns.Split(',', '，').Select(m=>m.Trim()).Where(m=>m!="").Distinct().ToArray();
            if(Masks.Length==0||Masks.Length>16||Masks.Any(m=>m.Count(c=>c=='*')>1||m.Contains("/")||m.Contains("\\")))
                throw new IOException("請填 1 到 16 個檔名規則，每個可用一個 *。");
            if(Local!=""){
                if(!Path.IsPathRooted(Local)||!Directory.Exists(Local))throw new IOException("請選取存在的本機目錄。");
                CheckLocalPath(Path.Combine(Local,"example.bin"));
            }
            return this;
        }
        internal bool Match(string name){
            if(!RemoteDrag.ValidName(name)||name.EndsWith(".part",StringComparison.OrdinalIgnoreCase)||Excluded(name))return false;
            foreach(var m in Masks){
                int star=m.IndexOf('*');
                if(star<0?name.Equals(m,StringComparison.OrdinalIgnoreCase):name.Length>=m.Length-1&&
                   name.StartsWith(m.Substring(0,star),StringComparison.OrdinalIgnoreCase)&&
                   name.EndsWith(m.Substring(star+1),StringComparison.OrdinalIgnoreCase))return true;
            }
            return false;
        }
        internal List<RemoteEntry> Scan(Session t,Func<bool> cancel){
            var folders=new Queue<string>();folders.Enqueue(Folder);
            int dirs=0,seen=0;
            var rows=new List<RemoteEntry>();
            while(folders.Count>0){
                if(cancel())throw new OperationCanceledException();
                if(++dirs>128)throw new IOException("子目錄過多，請縮小範圍（最多 128 個目錄）。");
                string dir=folders.Dequeue();
                foreach(var e in Sftp.Run(t.Engine,Sftp.List,dir,null,null,-1,true)){
                    if(++seen>20000||rows.Count>=5001)throw new IOException("項目過多，請縮小範圍。");
                    if(e.Special||Excluded(e.Name)||!RemoteDrag.ValidName(e.Name))continue;
                    e.Remote=Sftp.Join(dir,e.Name);
                    if(e.Folder){if(Recursive)folders.Enqueue(e.Remote);continue;}
                    if(e.Size<=Int64.MaxValue&&Match(e.Name))rows.Add(e);
                }
            }
            if(rows.Count>5000)throw new IOException("相符項目超過 5,000 筆，請縮小範圍。");
            return rows.OrderBy(e=>e.Remote,StringComparer.Ordinal).ToList();
        }
        internal ArtifactRules At(string path){
            var copy=(ArtifactRules)MemberwiseClone();copy.Local=path;return copy;
        }
        internal static void Fingerprints(Session t,List<RemoteEntry> rows,Dictionary<string,RemoteEntry> previous,Func<bool> cancel){
            for(int start=0;start<rows.Count;){
                var args=new List<string>{"fingerprints"};
                int end=start,bytes=0;
                while(end<rows.Count&&end-start<32&&bytes<64000){
                    var row=rows[end++];RemoteEntry old=null;
                    if(previous!=null)previous.TryGetValue(row.Remote,out old);
                    args.Add(row.Remote);bytes+=Encoding.UTF8.GetByteCount(row.Remote);
                    args.Add(old==null?"":old.Identity??"");
                }
                if(cancel())throw new OperationCanceledException();
                var response=FileTask.Inspect(t,args.ToArray()).hits;
                if(response==null||response.Length!=end-start)throw new InvalidDataException();
                for(int n=start;n<end;n++){
                    var f=rows[n];var hit=response[n-start];RemoteEntry old;
                    if(hit==null||hit.size!=(long)f.Size||!ValidDigest(hit.kind))throw new IOException("檔案正在變更，請稍後重試。");
                    f.Identity=hit.kind;f.ContentHash=hit.value;
                    if(hit.value==null&&previous!=null&&previous.TryGetValue(f.Remote,out old)&&old.Identity==hit.kind)
                        f.ContentHash=old.ContentHash;
                    if(!ValidDigest(f.ContentHash))throw new InvalidDataException();
                }
                start=end;
            }
        }
        internal static LocalRecord Index(string key){
            return new LocalRecord("Collected",Path.Combine(HomePath,"Collected",key+".dat"));
        }
        string IndexKey(Session t,RemoteEntry row){
            using(var data=new MemoryStream(Encoding.UTF8.GetBytes(Receipt.SiteKey(t)+"\n"+Local+"\n"+Tree+"\n"+row.Remote)))
                return FileTask.Hash(data);
        }
        bool SameCopy(RemoteEntry row,string key,string relative){
            string path=Path.Combine(Local,relative);
            try{
                using(var store=Index(key)){
                    if(File.Exists(store.FileName))path=store.Read<string>();
                }
                if(String.IsNullOrEmpty(path)||!Path.GetFullPath(path).StartsWith(Path.GetFullPath(Local).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))return false;
                CheckLocalPath(path);
                using(var file=new FileStream(LocalIO(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                    return file.Length==(long)row.Size&&FileTask.Hash(file)==row.ContentHash;
            }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
        }
        static string FolderUnder(string parent,string relative){
            foreach(var name in relative.Split(new[]{'/'},StringSplitOptions.RemoveEmptyEntries)){
                if(!RemoteDrag.ValidName(name))throw new IOException("子目錄名稱無法使用。");
                string next=Path.Combine(parent,name);
                CheckLocalPath(next);
                Directory.CreateDirectory(LocalIO(next));parent=next;
                CheckLocalPath(Path.Combine(parent,"example.bin"));
            }
            return parent;
        }
        internal List<FileTask> Jobs(Session t,IEnumerable<RemoteEntry> files){
            return Plan(t,files,queue.Where(j=>j.To==null).Select(j=>j.Dest).ToArray(),()=>false);
        }
        internal List<FileTask> Plan(Session t,IEnumerable<RemoteEntry> files,string[] queued,Func<bool> cancel){
            CheckLocalPath(Path.Combine(Local,"example.bin"));
            var taken=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var jobs=new List<FileTask>();string batch=null;
            foreach(var row in files){
                if(cancel())throw new OperationCanceledException();
                string rel=row.Name;
                if(Tree){
                    string prefix=Folder.TrimEnd('/')+"/";
                    if(!row.Remote.StartsWith(prefix,StringComparison.Ordinal))throw new IOException("檔案不在指定目錄。");
                    rel=row.Remote.Substring(prefix.Length);
                }
                if(rel.Split('/').Any(x=>!RemoteDrag.ValidName(x))||Path.GetFileName(rel)!=row.Name)throw new InvalidDataException();
                string key=IndexKey(t,row);
                if(Incremental&&ValidDigest(row.ContentHash)&&SameCopy(row,key,rel.Replace('/','\\')))continue;
                if(batch==null)batch=Versioned?FolderUnder(Local,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")):Local;
                int slash=rel.LastIndexOf('/');
                string dir=slash<0?batch:FolderUnder(batch,rel.Substring(0,slash));
                HashSet<string> names;
                if(!taken.TryGetValue(dir,out names)){
                    names=new HashSet<string>(Directory.EnumerateFileSystemEntries(LocalIO(dir)).Select(x=>Path.GetFileName(x)),StringComparer.OrdinalIgnoreCase);
                    foreach(var path in queued)if(String.Equals(Path.GetDirectoryName(path),dir,StringComparison.OrdinalIgnoreCase))names.Add(Path.GetFileName(path));
                    taken[dir]=names;
                }
                jobs.Add(new FileTask{From=t,Source=row.Remote,Dest=Path.Combine(dir,AvailableName(row.Name,names)),
                    CollectionKey=key,Digest=row.ContentHash,ExpectedSize=checked((long)row.Size)});
            }
            return jobs;
        }
    }
    internal sealed class ArtifactMonitor {
        internal ArtifactRules Rules;
        internal DateTime Next;
        internal int Misses;
        internal volatile bool Stop;
        internal string Login,Project;
        internal bool CatchingUp;
        internal Dictionary<string,RemoteEntry> last;
        Dictionary<string,string> known;
        internal RemoteEntry[] Observe(List<RemoteEntry> files){
            // Retain the sampled values, independent of later listing or UI updates.
            var now=files.ToDictionary(e=>e.Remote,e=>new RemoteEntry{
                Remote=e.Remote,Size=e.Size,Identity=e.Identity,ContentHash=e.ContentHash});
            var hits=new List<RemoteEntry>();
            Func<RemoteEntry,string> stamp=e=>e.ContentHash??e.Size.ToString();
            if(known==null)known=files.ToDictionary(e=>e.Remote,stamp);
            else{
                foreach(string gone in known.Keys.Where(x=>!now.ContainsKey(x)).ToArray())known.Remove(gone);
                foreach(var e in files){
                    string prior;RemoteEntry old;
                    bool existing=known.TryGetValue(e.Remote,out prior);
                    if(existing&&prior==stamp(e))continue;
                    if(last.TryGetValue(e.Remote,out old)&&stamp(old)==stamp(e)){
                        e.Replaced=existing;known[e.Remote]=stamp(e);hits.Add(e);
                    }
                }
            }
            last=now;return hits.ToArray();
        }
    }
    static void RebindArtifacts(Session t,bool disconnected,bool recovered){
        var watch=t.Artifacts;
        if(watch==null)return;
        if((!disconnected&&!recovered)||String.IsNullOrEmpty(t.Target.User)||watch.Login!=Receipt.SiteKey(t)){
            StopArtifacts(t);
            RecordNotice("已停止產物監看","請確認原站台與登入帳號後重新啟用。",t);return;
        }
        watch.CatchingUp=true;watch.Next=DateTime.MinValue;watch.Misses=0;
    }
    static void StopArtifacts(Session t){
        if(t.Artifacts!=null)t.Artifacts.Stop=true;t.Artifacts=null;
    }
    async void ArtifactTick(Session t){
        var watch=t.Artifacts;
        if(watch==null||t.Files.Busy||DateTime.UtcNow<watch.Next||!Live(t,t.Epoch)||Phase(t)!=7)return;
        int epoch=t.Epoch;t.Files.Busy=true;
        try{
            bool catchup=watch.CatchingUp;
            Func<bool> cancel=()=>watch.Stop||locked||t.Files.Cancel||epoch!=t.Epoch;
            var files=await Task.Run(()=>{
                var rows=watch.Rules.Scan(t,cancel);
                if(watch.Rules.DetectChanges)ArtifactRules.Fingerprints(t,rows,catchup?null:watch.last,cancel);
                return rows;
            });
            if(!Live(t,epoch)||t.Artifacts!=watch)return;
            watch.Misses=0;
            var arrivals=watch.Observe(files);
            if(arrivals.Length>0){
                string title=arrivals.Any(e=>e.Replaced)?"編譯產物已更新":"新的編譯產物";
                var logs=files.Where(IsBuildLog).Take(100).ToArray();var rule=watch.Rules;
                Announce((catchup?"重連補查 · ":"")+title,Tag(t.Target)+"    ·    "+arrivals.Length+" 個檔案",t,null,
                    (host,tab)=>host.ShowArtifacts(tab,rule,arrivals,logs),async (host,tab)=>{
                        int revision=tab.Epoch;
                        if(!host.Ask("下載這次通知的 "+arrivals.Length+" 個產物？\n"+rule.Folder+" → "+(rule.Local==""?"選擇本機目錄":rule.Local))||
                            !Live(tab,revision)||host.active!=tab)return;
                        try{await QueueArtifacts(tab,rule,arrivals);}catch(Exception ex){if(Live(tab,revision))host.Warn(ex.Message);}
                    });
            }
            if(catchup&&watch.Next!=DateTime.MinValue)watch.CatchingUp=false;
        }catch(OperationCanceledException){}
        catch(Exception ex){
            if(Live(t,epoch)&&watch==t.Artifacts&&++watch.Misses>=3){
                StopArtifacts(t);RecordNotice("已停止產物監看",Tag(t.Target)+"   "+ex.Message,t);
            }
        }finally{if(t.Epoch==epoch)watch.Next=DateTime.UtcNow.AddSeconds(watch.CatchingUp?2:10);FinishRequest(t);}
    }
    static bool IsBuildLog(RemoteEntry f){
        return new[]{".log",".out",".err"}.Contains(Path.GetExtension(f.Name),StringComparer.OrdinalIgnoreCase);
    }
    async void ArtifactSettings(Session t){
        int epoch=t.Epoch;
        ArtifactRules rule;FolderProfile project;
        try{
            project=await ActiveProfile(t,epoch);
            if(active!=t||!Live(t,epoch)||!w.IsEnabled)return;
            rule=project==null?ArtifactRules.Load(t):project.Artifacts==null?null:ArtifactRules.Parse(project.Artifacts);
        }catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);return;}
        var d=Sheet("編譯產物與檔案通知",690,655);var root=Body(d);var foot=Footer(root);
        var page=Page("編譯產物",(project==null?"依站台與帳號儲存。":"專案    "+project.Root+"    ·    ")+"每 10 秒檢查，連續兩次穩定才通知。指定帳號後，同分頁自動重連會補查。");
        var folder=Input(page,"遠端目錄",rule==null?(project==null?t.Files.Directory??".":project.Root):rule.Folder,1024);
        var pattern=Input(page,"檔名，用逗號分隔",rule==null?"*.tflite, *.bin, *.zip, *.log":rule.Patterns,512);
        var local=Input(page,"下載位置（可留空，只接收通知）",rule==null?"":rule.Local,1024);
        local.IsReadOnly=true;
        var dirbar=new WrapPanel();page.Children.Add(dirbar);
        dirbar.Children.Add(PeekAction("選擇目錄",()=>{var dir=ArtifactDirectory();if(dir!=null)local.Text=dir;}));
        dirbar.Children.Add(PeekAction("清除",()=>local.Text=""));
        var recurse=Flag(page,"包含子目錄",rule!=null&&rule.Recursive);
        var tree=Flag(page,"保留子目錄結構",rule!=null&&rule.Tree);
        var incremental=Flag(page,"只收集新增或內容有變更的檔案",rule!=null&&rule.Incremental);
        var versions=Flag(page,"依收集時間分資料夾",rule!=null&&rule.Versioned);
        var updates=Flag(page,"監看同名更新（遠端 SHA-256，需 Python 3）",rule==null||rule.DetectChanges);
        string scope=project==null?null:project.Root;
        bool other=t.Artifacts!=null&&t.Artifacts.Project!=scope;
        var enabled=Flag(page,other?"改為監看此專案（每個分頁只能監看一組）":"啟用監看（不自動下載）",t.Artifacts!=null&&!other);
        var note=Info(other?"目前監看    "+t.Artifacts.Rules.Folder+"    ·    未勾選會維持原監看。":"略過連結、排除項目、.part 和 Windows 不支援的檔名。");page.Children.Add(note);
        root.Children.Add(Scroll(page));
        Action<bool> save=collect=>{
            if(!Live(t,epoch))return;
            try{
                var r=new ArtifactRules{Folder=folder.Text.Trim(),Local=local.Text,Patterns=pattern.Text,Recursive=recurse.IsChecked==true,
                    Tree=tree.IsChecked==true,Incremental=incremental.IsChecked==true,Versioned=versions.IsChecked==true,DetectChanges=updates.IsChecked==true}.Validate();
                if(collect&&r.Local==""){note.Text="請先選擇下載位置。";return;}
                var fields=new[]{r.Folder,r.Patterns,r.Local,r.Recursive?"1":"0",r.DetectChanges?"1":"0",r.Incremental?"1":"0",r.Tree?"1":"0",r.Versioned?"1":"0"};
                if(project==null){using(var store=ArtifactRules.Record(t))store.Write(fields);}
                else{
                    if(!FilePick.Absolute(r.Folder))throw new IOException("專案產物請用絕對路徑。");
                    project.Artifacts=fields;StoreProfile(t,project,false);
                }
                if(!other||enabled.IsChecked==true)StopArtifacts(t);
                if(enabled.IsChecked==true)t.Artifacts=new ArtifactMonitor{Rules=r,Login=Receipt.SiteKey(t),Project=scope};
                d.Close();if(collect)CollectRule(t,r);
            }catch(Exception ex){note.Text=ex.Message;}
        };
        if(t.Artifacts!=null)foot.Children.Add(PeekAction("停止監看",()=>{StopArtifacts(t);d.Close();}));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));foot.Children.Add(PeekAction("儲存",()=>save(false)));
        foot.Children.Add(Link("儲存並收集",()=>save(true),true));d.ShowDialog();
    }
    static string ArtifactDirectory(){
        using(var dir=new System.Windows.Forms.FolderBrowserDialog()){
            return dir.ShowDialog()==System.Windows.Forms.DialogResult.OK?dir.SelectedPath:null;
        }
    }
    async void CollectArtifacts(Session t){
        int epoch=t.Epoch;
        try{
            var project=await ActiveProfile(t,epoch);
            if(active!=t||!Live(t,epoch))return;
            var rule=project==null?ArtifactRules.Load(t):project.Artifacts==null?null:ArtifactRules.Parse(project.Artifacts);
            if(rule==null||rule.Local==""){ArtifactSettings(t);return;}
            CollectRule(t,rule);
        }catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
    }
    async void CollectRule(Session t,ArtifactRules rule){
        int epoch=t.Epoch;
        try{
            if(!Live(t,epoch)||t.Files.Busy)throw new IOException("請等待目前的傳輸完成。");
            t.Files.Busy=true;List<RemoteEntry> files;
            try{files=await Task.Run(()=>rule.Scan(t,()=>t.Files.Cancel||locked));}finally{FinishRequest(t);}
            if(!Live(t,epoch))return;
            if(files.Count==0){Warn("目前沒有符合規則的檔案。");return;}
            await QueueArtifacts(t,rule,files);
        }catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
    }
    static async Task QueueArtifacts(Session t,ArtifactRules r,IEnumerable<RemoteEntry> files){
        int epoch=t.Epoch;
        if(r.Local==""){
            var dest=ArtifactDirectory();if(dest==null||!Live(t,epoch))return;
            r=r.At(dest);
        }
        if(!Live(t,epoch)||t.Files.Busy)throw new IOException("請等待目前的傳輸完成。");
        var rows=files.ToList();
        var reserved=queue.Where(j=>j.To==null).Select(j=>j.Dest).ToArray();
        Func<bool> cancel=()=>t.Files.Cancel||locked||t.Epoch!=epoch;
        t.Files.Busy=true;List<FileTask> jobs;
        try{
            jobs=await Task.Run(()=>{
                if(r.Incremental)ArtifactRules.Fingerprints(t,rows.Where(f=>f.ContentHash==null).ToList(),null,cancel);
                return r.Plan(t,rows,reserved,cancel);
            });
        }finally{FinishRequest(t);}
        if(!Live(t,epoch))return;
        if(jobs.Count==0){RecordNotice("收集編譯產物","本機內容均已核對，無需下載。",t);return;}
        await AddBatchAsync(jobs);
        RecordNotice("收集編譯產物",jobs.Count+" 項已排入傳輸佇列",t);
    }
    void ShowArtifacts(Session t,ArtifactRules rule,RemoteEntry[] arrivals,RemoteEntry[] logs){
        int epoch=t.Epoch;var d=Sheet(arrivals.Any(e=>e.Replaced)?"編譯產物已更新":"新的編譯產物",740,470);var root=Body(d);var foot=Footer(root);
        var list=StudioList();root.Children.Add(list);
        Action<RemoteEntry[]> show=files=>{
            list.Items.Clear();foreach(var file in files)list.Items.Add(StudioItem(file,(file.Replaced?"已更新    ":"")+file.Name+"    "+file.DisplaySize,file.Remote));
            list.SelectedIndex=0;
        };
        show(arrivals);
        Func<RemoteEntry> selected=()=>list.SelectedItem==null?null:(RemoteEntry)((ListBoxItem)list.SelectedItem).Tag;
        Func<Task> preview=async ()=>{
            var e=selected();if(e==null||!Live(t,epoch))return;d.Close();
            try{await OpenRemote(w,t,epoch,e.Remote);}catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
        };
        Action<IEnumerable<RemoteEntry>> download=async files=>{
            if(!Live(t,epoch))return;d.Close();
            try{await QueueArtifacts(t,rule,files);}catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
        };
        list.MouseDoubleClick+=async delegate{await preview();};
        if(logs.Length!=0)foot.Children.Add(PeekAction("相關日誌",()=>show(logs)));
        foot.Children.Add(PeekAction("下載全部產物",()=>download(arrivals)));
        foot.Children.Add(PeekAction("下載選取",()=>{if(selected()!=null)download(new[]{selected()});}));
        foot.Children.Add(Link("預覽",async ()=>await preview(),true));d.ShowDialog();
    }
 }
}
