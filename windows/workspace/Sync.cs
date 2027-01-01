using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    // Only apply extended syntax to canonical absolute local paths at the
    // file I/O boundary. Preserve the original names in UI and SSH data.
    internal static string LocalIO(string path){
        if(path==null||path.Length<230||path.StartsWith(@"\\?\",StringComparison.Ordinal))return path;
        string full=Path.GetFullPath(path);
        if(full.Length>32700)throw new PathTooLongException();
        if(full.Length>2&&full[1]==':'&&full[2]=='\\')return @"\\?\"+full;
        if(full.StartsWith(@"\\")&&!full.StartsWith(@"\\.\"))return @"\\?\UNC\"+full.Substring(2);
        return full;
    }
    static void CheckLocalPath(string path){
        path=LocalIO(path);
        for(var node=new DirectoryInfo(Path.GetDirectoryName(path));node!=null;node=node.Parent)
            if(!node.Exists||(node.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("父目錄無法使用或含有連結。");
        if((File.Exists(path)||Directory.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("不跟隨檔案或資料夾連結。");
    }
    static string AvailableName(string name,HashSet<string> taken){
        if(taken.Add(name))return name;
        string ext=Path.GetExtension(name),stem=Path.GetFileNameWithoutExtension(name);
        for(int i=2;i<=10001;i++){
            string next=stem+" ("+i+")"+ext;
            if(!RemoteDrag.ValidName(next))break;
            if(taken.Add(next))return next;
        }
        throw new IOException("無法為同名檔案產生新名稱。");
    }
    sealed class SyncPlan {
        internal Session Tab;
        internal int Epoch,Seen,Same,Skipped;
        internal bool Upload,KeepBoth;
        internal volatile bool Cancel;
        internal List<FileTask> Jobs=new List<FileTask>();
        internal List<string> Notes=new List<string>();
        internal void Check(){
            if(Cancel||locked||Tab.Files.Cancel||Epoch!=Tab.Epoch)throw new OperationCanceledException();
        }
        internal void Scan(string local,string remote,int depth=0,FileTask parent=null){
            Check();
            if(depth>50)throw new IOException("同步最多 50 層。");
            bool missing=parent!=null;
            var disk=new Dictionary<string,FileSystemInfo>(StringComparer.OrdinalIgnoreCase);
            var server=new Dictionary<string,RemoteEntry>(StringComparer.OrdinalIgnoreCase);
            if(Upload||!missing){
                var folder=new DirectoryInfo(LocalIO(local));
                CheckLocalPath(Path.Combine(folder.FullName,"check"));
                foreach(var item in folder.EnumerateFileSystemInfos()){
                    if(Excluded(item.Name)){if(Upload)Skipped++;continue;}
                    if(++Seen>QueueLimit||disk.ContainsKey(item.Name))throw new IOException("項目超過五萬筆或本機名稱重複。");
                    disk.Add(item.Name,item);
                }
            }
            if(!Upload||!missing){
                foreach(var item in Sftp.Run(Tab.Engine,Sftp.List,remote,null,null,-1,true)){
                    if(Excluded(item.Name)){if(!Upload)Skipped++;continue;}
                    if(++Seen>QueueLimit||server.ContainsKey(item.Name))throw new IOException("項目超過五萬筆或遠端檔名僅大小寫不同。");
                    server.Add(item.Name,item);
                }
            }
            var source=Upload?disk.Keys.AsEnumerable():server.Keys.AsEnumerable();
            var taken=new HashSet<string>(disk.Keys.Concat(server.Keys),StringComparer.OrdinalIgnoreCase);
            foreach(var name in source.OrderBy(n=>n,StringComparer.Ordinal)){
                Check();
                FileSystemInfo file;RemoteEntry entry;
                disk.TryGetValue(name,out file);server.TryGetValue(name,out entry);
                if(!RemoteDrag.ValidName(name)||(file!=null&&(file.Attributes&FileAttributes.ReparsePoint)!=0)||
                   (entry!=null&&entry.Special)||(name.StartsWith(".pw-")&&name.EndsWith(".part"))){
                    Skipped++;Notes.Add("略過連結、暫存檔或無效名稱    "+name);continue;
                }
                bool directory=Upload?file is DirectoryInfo:entry.Folder;
                string localPath=Path.Combine(local,file==null?name:file.Name);
                string remotePath=Sftp.Join(remote,entry==null?name:entry.Name);
                if(file!=null&&entry!=null){
                    if(directory&&entry.Folder&&file is DirectoryInfo){
                        Scan(localPath,remotePath,depth+1);continue;
                    }
                    if(!directory&&!entry.Folder&&file is FileInfo&&entry.Size==(ulong)((FileInfo)file).Length){
                        using(var input=File.OpenRead(LocalIO(localPath)))
                            if(FileTask.Hash(input)==FileTask.Inspect(Tab,"stage",remotePath).key){Same++;continue;}
                    }
                    if(!KeepBoth){Skipped++;Notes.Add("略過同名    "+remotePath);continue;}
                    string other=AvailableName(name,taken);
                    if(Upload)remotePath=Sftp.Join(remote,other);else localPath=Path.Combine(local,other);
                }
                if(localPath.Length>=32767)throw new IOException("Windows 路徑過長。");
                var job=Upload?new FileTask{To=Tab,Source=localPath,Dest=remotePath}:
                               new FileTask{From=Tab,Source=remotePath,Dest=localPath};
                job.NewFolder=directory;job.Parent=parent;
                Jobs.Add(job);
                if(Jobs.Count>QueueLimit)throw new IOException("本次差異超過 50,000 項，請分目錄同步。尚未寫入。");
                Notes.Add((directory?"建立目錄    ":"傳送    ")+job.Route(true));
                if(directory)Scan(localPath,remotePath,depth+1,job);
            }
        }
    }
    static async Task AddBatchAsync(IList<FileTask> items){
        if(items.Count<=PageJobs){AddBatch(items);return;}
        if(items.Count+queue.Count>QueueLimit)throw new IOException("傳輸佇列最多 50,000 筆。");
        var endpoints=items.SelectMany(j=>j.Hosts).Distinct().ToDictionary(t=>t,t=>t.Epoch);
        var keys=endpoints.Keys.ToDictionary(t=>t,t=>Receipt.SiteKey(t));
        var groups=new List<QueueGroup>();
        // Capture login identities and assign order on the dispatcher. Only the
        // immutable receipt copies and unopened leases cross into the worker.
        var records=new List<Receipt>(items.Count);
        foreach(var j in items){
            j.FromKey=j.From==null?"":keys[j.From];j.ToKey=j.To==null?"":keys[j.To];
            records.Add(Receipt.Make(j,-1));
        }
        try{
            await Task.Run(()=>{
                for(int i=0;i<records.Count;i+=PageJobs){
                    if(locked||endpoints.Keys.Any(t=>t.Files.Cancel))throw new OperationCanceledException();
                    var g=new QueueGroup();groups.Add(g);
                    g.Entries=records.GetRange(i,Math.Min(PageJobs,records.Count-i));g.Write();
                }
            });
            if(queue.Count+items.Count>QueueLimit||endpoints.Any(p=>!Live(p.Key,p.Value)||p.Key.Files.Cancel||Receipt.SiteKey(p.Key)!=keys[p.Key]))
                throw new IOException("連線或佇列已變更，請重新確認。");
        }catch{
            foreach(var g in groups)try{g.Delete();}catch(IOException){}finally{g.Dispose();}
            throw;
        }
        for(int i=0;i<items.Count;i++)groups[i/PageJobs].Attach(items[i]);
        AddBatch(items);
    }
    static void AddBatch(IList<FileTask> items){
        if(items.Count+queue.Count>QueueLimit)throw new IOException("傳輸佇列最多 50,000 筆，請先清除已完成項目。");
        if(items.Count>PageJobs&&items[0].Group==null)StartGroups(items);
        int start=queue.Count;
        try{foreach(var job in items)EnqueueFile(job);}
        catch{
            foreach(var job in items)job.Release(true);
            queue.RemoveRange(start,queue.Count-start);throw;
        }
    }
    void SyncFolder(Window owner,Session t,int epoch){
        if(!Live(t,epoch)||t.Files.Busy)return;
        using(var dir=new System.Windows.Forms.FolderBrowserDialog()){
            if(dir.ShowDialog()!=System.Windows.Forms.DialogResult.OK||!Live(t,epoch))return;
            string local=dir.SelectedPath,remote=t.Files.Directory;
            var d=Sheet("資料夾同步",760,590);d.Owner=owner;
            var root=Body(d);var foot=Footer(root);
            var page=Page("資料夾同步",local+"\n"+t.Target.Endpoint+"    "+remote+
                "\n包含子目錄及隱藏檔。相同大小會核對 SHA-256。僅新增，略過連結，不刪除或覆寫。");
            DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
            var direction=Choice(page,"方向",new[]{"本機 → 遠端","遠端 → 本機"},0);
            var conflict=Choice(page,"同名且內容不同",new[]{"略過","兩份都保留（新增編號）"},0);
            var note=Info("請先預覽。最多 50,000 項，每批顯示 100 項，遠端需 Python 3。");page.Children.Add(note);
            var box=ReadOnlyText();root.Children.Add(box);
            SyncPlan plan=null;bool busy=false;
            var submit=Link("加入背景佇列",async delegate{
                if(plan==null||busy||!Live(t,epoch)||t.Files.Directory!=remote)return;
                try{
                    busy=true;note.Text="正在儲存傳輸佇列…";await AddBatchAsync(plan.Jobs);d.Close();
                }catch(Exception ex){busy=false;note.Text=ex.Message;}
            },true);
            submit.IsEnabled=false;
            var scan=Link("預覽差異",delegate{});
            scan.Click+=async delegate{
                if(busy||!Live(t,epoch)||t.Files.Busy||t.Files.Directory!=remote){note.Text="連線已變更或忙碌中。";return;}
                plan=new SyncPlan{Tab=t,Epoch=epoch,Upload=direction.SelectedIndex==0,KeepBoth=conflict.SelectedIndex==1};
                t.Files.Busy=busy=true;t.Files.Cancel=false;
                scan.IsEnabled=direction.IsEnabled=conflict.IsEnabled=submit.IsEnabled=false;
                box.Text="";note.Text="正在比對…";
                try{
                    await Task.Run(()=>plan.Scan(local,remote));
                    if(!d.IsVisible||!Live(t,epoch))return;
                    note.Text="新增 "+plan.Jobs.Count+"    相同 "+plan.Same+"    略過 "+plan.Skipped;
                    box.Text=String.Join("\r\n",plan.Notes);
                    submit.IsEnabled=plan.Jobs.Count>0;
                }catch(Exception ex){note.Text=ex.Message;}
                finally{busy=false;FinishRequest(t);scan.IsEnabled=direction.IsEnabled=conflict.IsEnabled=true;}
            };
            SelectionChangedEventHandler reset=delegate{submit.IsEnabled=false;box.Text="";note.Text="請重新預覽。";};
            direction.SelectionChanged+=reset;conflict.SelectionChanged+=reset;
            d.Closed+=delegate{if(busy)plan.Cancel=true;};
            foot.Children.Add(PeekAction("取消",()=>d.Close()));foot.Children.Add(scan);foot.Children.Add(submit);d.ShowDialog();
        }
    }
 }
}
