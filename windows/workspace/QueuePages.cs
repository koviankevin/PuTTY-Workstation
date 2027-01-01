using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    const int QueueLimit=50000,PageJobs=100;
    // One exclusive lease per group. A running file keeps the same part name,
    // size and SHA-256 across restarts. Completed entries are removed atomically.
    internal sealed class QueueGroup : IDisposable {
        const string Folder="QueuePages";
        readonly LocalRecord file;
        internal List<Receipt> Entries;
        int holds;
        internal QueueGroup(string path=null){
            file=new LocalRecord(Folder,path);
            try{
                if(path==null){Entries=new List<Receipt>();return;}
                using(var stream=new MemoryStream(file.Read<byte[]>()))
                    Entries=(List<Receipt>)new DataContractJsonSerializer(typeof(List<Receipt>)).ReadObject(stream);
                if(Entries.Count<1||Entries.Count>PageJobs)throw new InvalidDataException();
                foreach(var row in Entries)row.Validate();
            }catch{Dispose();throw;}
        }
        internal static IEnumerable<string> Paths(){
            var root=Path.Combine(HomePath,Folder);
            return !Directory.Exists(root)?new string[0]:Directory.EnumerateFiles(root,"*.dat")
                .Where(x=>Regex.IsMatch(Path.GetFileName(x),@"\A[a-f0-9]{32}\.dat\z")).Take(QueueLimit);
        }
        internal void Write(){
            if(Entries.Count==0){file.Delete();return;}
            using(var stream=new MemoryStream()){
                new DataContractJsonSerializer(typeof(List<Receipt>)).WriteObject(stream,Entries);
                file.Write(stream.ToArray());
            }
        }
        internal void Begin(IList<FileTask> tasks){
            foreach(var q in tasks){
                q.FromKey=Receipt.SiteKey(q.From);q.ToKey=Receipt.SiteKey(q.To);
                Entries.Add(Receipt.Make(q,-1));
            }
            Write();foreach(var q in tasks)Attach(q);
        }
        internal void Attach(FileTask q){q.Group=this;holds++;}
        internal void Checkpoint(FileTask q,long total){
            lock(this){
                var row=Entries.First(x=>x.Part==q.Part);
                row.Digest=q.Digest;row.Size=total;
                Write();
            }
        }
        internal void Release(FileTask q,bool forget){
            lock(this){
                try{
                    if(forget){
                        Entries.RemoveAll(x=>x.Part==q.Part);
                        Write();
                    }
                }finally{if(--holds==0)Dispose();}
            }
        }
        internal void Delete(){file.Delete();}
        public void Dispose(){file.Dispose();}
    }
    internal sealed partial class FileTask {
        internal QueueGroup Group;
    }
    static void StartGroups(IList<FileTask> jobs){
        var groups=new List<QueueGroup>();
        try{
            for(int i=0;i<jobs.Count;i+=PageJobs){
                var group=new QueueGroup();groups.Add(group);
                var slice=new List<FileTask>(PageJobs);
                for(int j=i;j<Math.Min(i+PageJobs,jobs.Count);j++)slice.Add(jobs[j]);
                group.Begin(slice);
            }
        }catch{
            foreach(var g in groups)try{g.Delete();}finally{g.Dispose();}
            throw;
        }
    }
    void RecoverGroups(Window owner,Session tab){
        var pages=new List<QueueGroup>();
        try{
            var d=Sheet("找回大型批次",840,570);d.Owner=owner;
            var body=Body(d);var foot=Footer(body);
            var head=Page("找回大型批次","勾選要找回的批次，先核對路徑。每批最多 100 項，保留已傳進度。");
            DockPanel.SetDock(head,Dock.Top);body.Children.Add(head);
            var list=StudioList();list.SelectionMode=SelectionMode.Extended;body.Children.Add(list);
            var note=Info("");head.Children.Add(note);
            foreach(string path in QueueGroup.Paths()){
                try{pages.Add(new QueueGroup(path));}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            foreach(var g in pages.OrderBy(x=>x.Entries.First().Order)){
                var row=g.Entries.First();
                list.Items.Add(StudioItem(g,g.Entries.Count+" 項    "+row.Label.Replace("\n","    "),"最後一項    "+g.Entries.Last().Dest,false));
            }
            note.Text=pages.Count==0?"沒有可找回的批次。":"可複選，請包含尚未建立的上層資料夾。";
            Action<bool> take=remove=>{
                var chosen=list.SelectedItems.Cast<ListBoxItem>().Select(x=>(QueueGroup)x.Tag).OrderBy(g=>g.Entries.First().Order).ToArray();
                if(chosen.Length==0||locked)return;
                try{
                    var count=chosen.Sum(g=>g.Entries.Count);
                    if(!remove&&count+queue.Count>QueueLimit)throw new IOException("請分批處理或清除已完成項目。");
                    var confirm=Sheet(remove?"移除批次":"核對批次",800,540);confirm.Owner=d;
                    var panel=Body(confirm);var buttons=Footer(panel);
                    var text=ReadOnlyText();panel.Children.Add(text);
                    text.Text=String.Join("\r\n\r\n",chosen.SelectMany(g=>g.Entries).Select(r=>r.Label));
                    buttons.Children.Add(Link("取消",()=>confirm.Close()));
                    buttons.Children.Add(Link((remove?"移除紀錄 ":"確認傳輸 ")+count+" 項",()=>confirm.DialogResult=true,true));
                    if(confirm.ShowDialog()!=true||locked)return;
                    if(remove){foreach(var g in chosen)g.Delete();d.Close();return;}
                    var dirs=queue.Where(x=>x.NewFolder).ToDictionary(x=>x.Part);
                    var parents=new HashSet<string>(pages.SelectMany(x=>x.Entries).Where(r=>r.DirectoryJob).Select(r=>r.Part));
                    var batch=new List<FileTask>();
                    foreach(var g in chosen)foreach(var r in g.Entries){
                        var q=r.Bind(tab);
                        if(!q.Hosts.All(t=>Live(t,t.Epoch)&&Phase(t)==7))throw new IOException("請登入原來的站台。");
                        if(r.Parent!=null&&!dirs.TryGetValue(r.Parent,out q.Parent)&&parents.Contains(r.Parent))
                            throw new IOException("請一併選取上層資料夾。");
                        if(q.NewFolder)dirs.Add(q.Part,q);
                        batch.Add(q);
                    }
                    if(queue.Count+batch.Count>QueueLimit)throw new IOException("佇列已滿。");
                    int i=0;
                    foreach(var g in chosen){
                        foreach(var r in g.Entries){var q=batch[i++];g.Attach(q);EnqueueFile(q);}
                        pages.Remove(g);
                    }
                    d.Close();
                }catch(Exception ex){note.Text=ex.Message;}
            };
            foot.Children.Add(PeekAction("全選",()=>list.SelectAll()));
            foot.Children.Add(PeekAction("移除紀錄",()=>take(true)));
            foot.Children.Add(Link("關閉",()=>d.Close()));foot.Children.Add(Link("核對並續傳",()=>take(false),true));
            d.ShowDialog();
        }catch(Exception ex){Warn(ex.Message);}
        finally{foreach(var g in pages)g.Dispose();}
    }
 }
}
