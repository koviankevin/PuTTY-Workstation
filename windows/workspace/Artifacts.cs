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
        internal bool Recursive;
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
                var a=record.Read<string[]>();
                if(a.Length!=4||a.Any(x=>x==null))throw new InvalidDataException();
                return new ArtifactRules{Folder=a[0],Patterns=a[1],Local=a[2],Recursive=a[3]=="1"}.Validate();
            }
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
        internal List<FileTask> Jobs(Session t,IEnumerable<RemoteEntry> files){
            CheckLocalPath(Path.Combine(Local,"example.bin"));
            var taken=new HashSet<string>(Directory.EnumerateFileSystemEntries(Local).Select(x=>Path.GetFileName(x)),StringComparer.OrdinalIgnoreCase);
            foreach(var j in queue.Where(j=>j.To==null&&Path.GetDirectoryName(j.Dest).Equals(Local,StringComparison.OrdinalIgnoreCase)))
                taken.Add(Path.GetFileName(j.Dest));
            return files.Select(e=>new FileTask{From=t,Source=e.Remote,Dest=Path.Combine(Local,AvailableName(e.Name,taken)),
                ExpectedSize=checked((long)e.Size)}).ToList();
        }
    }
    internal sealed class ArtifactMonitor {
        internal ArtifactRules Rules;
        internal DateTime Next;
        internal int Misses;
        internal volatile bool Stop;
        HashSet<string> known;
        Dictionary<string,ulong> last;
        internal RemoteEntry[] Observe(List<RemoteEntry> files){
            var now=files.ToDictionary(e=>e.Remote,e=>e.Size);
            var hits=new List<RemoteEntry>();
            if(known==null)known=new HashSet<string>(now.Keys);
            else{
                known.IntersectWith(now.Keys);
                foreach(var e in files){
                    ulong size;
                    if(!known.Contains(e.Remote)&&last.TryGetValue(e.Remote,out size)&&size==e.Size){
                        known.Add(e.Remote);hits.Add(e);
                    }
                }
            }
            last=now;return hits.ToArray();
        }
    }
    static void StopArtifacts(Session t){
        if(t.Artifacts!=null)t.Artifacts.Stop=true;t.Artifacts=null;
    }
    async void ArtifactTick(Session t){
        var watch=t.Artifacts;
        if(watch==null||t.Files.Busy||DateTime.UtcNow<watch.Next||!Live(t,t.Epoch)||Phase(t)!=7)return;
        int epoch=t.Epoch;t.Files.Busy=true;
        try{
            var files=await Task.Run(()=>watch.Rules.Scan(t,()=>watch.Stop||locked||t.Files.Cancel));
            if(!Live(t,epoch)||t.Artifacts!=watch)return;
            watch.Misses=0;
            var arrivals=watch.Observe(files);
            if(arrivals.Length>0)Announce("新的編譯產物",Tag(t.Target)+"    ·    "+arrivals.Length+" 個新檔案",t,null,
                (host,tab)=>host.ShowArtifacts(tab,watch.Rules,arrivals,files.Where(IsBuildLog).Take(100).ToArray()));
        }catch(OperationCanceledException){}
        catch(Exception ex){
            if(watch==t.Artifacts&&++watch.Misses>=3){
                StopArtifacts(t);RecordNotice("已停止產物監看",Tag(t.Target)+"   "+ex.Message,t);
            }
        }finally{watch.Next=DateTime.UtcNow.AddSeconds(10);FinishRequest(t);}
    }
    static bool IsBuildLog(RemoteEntry f){
        return new[]{".log",".out",".err"}.Contains(Path.GetExtension(f.Name),StringComparer.OrdinalIgnoreCase);
    }
    void ArtifactSettings(Session t){
        int epoch=t.Epoch;
        ArtifactRules rule;
        try{rule=ArtifactRules.Load(t);}catch(Exception ex){Warn(ex.Message);rule=null;}
        var d=Sheet("編譯產物與檔案通知",670,545);var root=Body(d);var foot=Footer(root);
        var page=Page("編譯產物","依站台與帳號儲存。監看只在本次連線生效，每 10 秒檢查一次，新檔連續兩次大小相同才通知。");
        var folder=Input(page,"遠端目錄",rule==null?t.Files.Directory??".":rule.Folder,1024);
        var pattern=Input(page,"檔名，用逗號分隔",rule==null?"*.tflite, *.bin, *.zip, *.log":rule.Patterns,512);
        var local=Input(page,"下載位置（可留空，只接收通知）",rule==null?"":rule.Local,1024);
        local.IsReadOnly=true;
        var dirbar=new WrapPanel();page.Children.Add(dirbar);
        dirbar.Children.Add(PeekAction("選擇目錄",()=>{var dir=ArtifactDirectory();if(dir!=null)local.Text=dir;}));
        dirbar.Children.Add(PeekAction("清除",()=>local.Text=""));
        var recurse=Flag(page,"包含子目錄，下載時集中在同一層，同名自動編號",rule!=null&&rule.Recursive);
        var enabled=Flag(page,"監看新檔案（不自動下載）",t.Artifacts!=null);
        var note=Info("略過連結、排除項目、.part 和 Windows 不支援的檔名。");page.Children.Add(note);
        root.Children.Add(Scroll(page));
        Action<bool> save=collect=>{
            if(!Live(t,epoch))return;
            try{
                var r=new ArtifactRules{Folder=folder.Text.Trim(),Local=local.Text,Patterns=pattern.Text,Recursive=recurse.IsChecked==true}.Validate();
                if(collect&&r.Local==""){note.Text="請先選擇下載位置。";return;}
                using(var store=ArtifactRules.Record(t))store.Write(new[]{r.Folder,r.Patterns,r.Local,r.Recursive?"1":"0"});
                StopArtifacts(t);if(enabled.IsChecked==true)t.Artifacts=new ArtifactMonitor{Rules=r};
                d.Close();if(collect)CollectArtifacts(t);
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
            var rule=ArtifactRules.Load(t);
            if(rule==null||rule.Local==""){ArtifactSettings(t);return;}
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
            r=new ArtifactRules{Local=dest};
        }
        var jobs=r.Jobs(t,files);
        await AddBatchAsync(jobs);
        RecordNotice("收集編譯產物",jobs.Count+" 項已排入傳輸佇列",t);
    }
    void ShowArtifacts(Session t,ArtifactRules rule,RemoteEntry[] arrivals,RemoteEntry[] logs){
        int epoch=t.Epoch;var d=Sheet("新的編譯產物",740,470);var root=Body(d);var foot=Footer(root);
        var list=StudioList();root.Children.Add(list);
        Action<RemoteEntry[]> show=files=>{
            list.Items.Clear();foreach(var file in files)list.Items.Add(StudioItem(file,file.Name+"    "+file.DisplaySize,file.Remote));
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
        foot.Children.Add(PeekAction("下載全部新檔",()=>download(arrivals)));
        foot.Children.Add(PeekAction("下載選取",()=>{if(selected()!=null)download(new[]{selected()});}));
        foot.Children.Add(Link("預覽",async ()=>await preview(),true));d.ShowDialog();
    }
 }
}
