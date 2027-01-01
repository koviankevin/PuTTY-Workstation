using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    // A receipt is not a request to execute. Recovery always requires a
    // matching logged-in tab and explicit approval of both paths.
    [DataContract] internal sealed class Receipt {
        [DataMember] internal string From,To,Source,Dest,Part,Digest;
        [DataMember] internal long Size;
        [DataMember] internal string Parent;
        [DataMember] internal string ReplaceDigest,Planned;
        [DataMember] internal bool SameSession;
        [DataMember] internal bool DirectoryJob;
        [DataMember] internal long Order;
        static long sequence;
        internal static string SiteKey(Session t){
            return t==null?"":t.Target.LoginId+"\n"+t.Target.Profile;
        }
        internal static string Root{get{return Path.Combine(HomePath,"Transfers");}}
        static readonly byte[] purpose=Encoding.UTF8.GetBytes("PuTTY Workstation transfer 1");
        internal static Receipt Make(FileTask q,long length){
            if(q.Order==0)q.Order=sequence=Math.Max(DateTime.UtcNow.Ticks,sequence+1);
            var record=new Receipt{From=q.FromKey,To=q.ToKey,Source=q.Source,Dest=q.Dest,
                Digest=length<0?null:q.Digest,Size=length,Part=q.Part,Order=q.Order,
                DirectoryJob=q.NewFolder,Parent=q.Parent==null?null:q.Parent.Part,Planned=q.Digest,
                ReplaceDigest=q.ReplaceDigest,SameSession=q.From==q.To};
            return record;
        }
        internal static FileStream Save(FileTask q,long length){
            var record=Make(q,length);
            byte[] bytes;
            using(var ms=new MemoryStream()){
                new DataContractJsonSerializer(typeof(Receipt)).WriteObject(ms,record);
                bytes=ProtectedData.Protect(ms.ToArray(),purpose,DataProtectionScope.CurrentUser);
            }
            if(bytes.Length>131072)throw new IOException("傳輸紀錄過大。");
            Directory.CreateDirectory(Root);
            var file=new FileStream(Path.Combine(Root,q.Part+(length<0?".wait":".dat")),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            try{file.Write(bytes,0,bytes.Length);file.Flush(true);return file;}
            catch{Release(file,true);throw;}
        }
        internal static void Release(FileStream file,bool forget){
            if(file==null)return;
            string path=file.Name;
            file.Dispose();
            if(forget)try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        internal static Receipt Read(FileStream file){
            if(file.Length<=0||file.Length>131072)throw new InvalidDataException();
            file.Position=0;
            var data=new BinaryReader(file).ReadBytes((int)file.Length);
            using(var ms=new MemoryStream(ProtectedData.Unprotect(data,purpose,DataProtectionScope.CurrentUser))){
                var r=(Receipt)new DataContractJsonSerializer(typeof(Receipt)).ReadObject(ms);
                r.Validate();
                if(Path.GetFileName(file.Name)!=r.Part+(r.Size<0?".wait":".dat"))throw new InvalidDataException();
                return r;
            }
        }
        internal void Validate(){
                var r=this;
                if(r.From==null||r.To==null||r.From+r.To==""||r.Size< -1||
                   !Regex.IsMatch(r.Part??"",@"\A\.pw-[a-f0-9]{32}\.part\z")||
                   (r.Size<0?r.Digest!=null:r.DirectoryJob||!ValidDigest(r.Digest))||
                   (r.Parent!=null&&!Regex.IsMatch(r.Parent,@"\A\.pw-[a-f0-9]{32}\.part\z"))||
                   r.Planned!=null&&!ValidDigest(r.Planned)||
                   r.ReplaceDigest!=null&&(!ValidDigest(r.ReplaceDigest)||!ValidDigest(r.Planned)||r.DirectoryJob||r.SameSession)||
                   r.SameSession&&(r.From!=r.To||r.Source==r.Dest)||
                   String.IsNullOrEmpty(r.Source)||String.IsNullOrEmpty(r.Dest))throw new InvalidDataException();
        }
        static Session Match(string key,Session active){
            if(key=="")return null;
            var list=ConnectedTabs().Where(t=>SiteKey(t)==key&&Live(t,t.Epoch)).ToArray();
            if(list.Contains(active))return active;
            if(list.Length!=1)throw new IOException("請連線到記錄中的站台，每端保留一個可辨識的分頁。");
            return list[0];
        }
        internal FileTask Bind(Session active){
            var job=new FileTask{From=Match(From,active),To=Match(To,active),Source=Source,
                Dest=Dest,Part=Part,Digest=Digest??Planned,ReplaceDigest=ReplaceDigest,ExpectedSize=Size,Order=Order,NewFolder=DirectoryJob};
            if((job.From==job.To)!=SameSession)throw new IOException("無法區分來源與目的分頁。");
            return job;
        }
        internal string Label {get{return (ReplaceDigest==null?"":"[更新既有檔案] ")+(From==""?"本機":From.Split('\n')[0])+"   "+Source+
            "\n→   "+(To==""?"本機":To.Split('\n')[0])+"   "+Dest;}}
    }

    static bool ValidDigest(string value){return Regex.IsMatch(value??"",@"\A[a-f0-9]{64}\z");}

    static List<FileTask> DownloadPlan(Session t,string[] paths,string directory){
        var all=new List<RemoteEntry>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string path in paths){
            var parent=Sftp.Parent(path);
            var entry=FindRemote(t,parent,path.Substring(path.LastIndexOf('/')+1));
            RemoteBranch(t,all,seen,parent,"",entry,0,null);
            if(all.Count>QueueLimit)throw new IOException("可續傳佇列最多 50,000 項。");
        }
        var jobs=new List<FileTask>();var dirs=new Dictionary<string,FileTask>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in all){
            string dest=Path.Combine(directory,entry.Relative);
            FileTask parent;
            dirs.TryGetValue(Path.GetDirectoryName(dest),out parent);
            var task=new FileTask{From=t,Source=entry.Remote,Dest=dest,Parent=parent,NewFolder=entry.Folder};
            if(entry.Folder)dirs.Add(dest,task);
            jobs.Add(task);
        }
        return jobs;
    }
    async void QueueDownloads(Session t,string[] paths){
        int epoch=t.Epoch;
        var names=paths.Select(p=>p.Substring(p.LastIndexOf('/')+1)).ToArray();
        if(names.Any(n=>!RemoteDrag.ValidName(n))||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length){
            Warn("請分開下載同名項目，或確認檔名可用於 Windows。");return;
        }
        using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="可續傳下載至新檔案，需遠端 Python 3。"}){
            if(dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK||!Live(t,epoch)||active!=t||t.Files.Busy)return;
            try{
                var folder=dialog.SelectedPath;
                t.Files.Busy=true;t.Files.Cancel=false;
                try{
                    var plan=await Task.Run(()=>DownloadPlan(t,paths,folder));
                    if(!Live(t,epoch)||t.Files.Cancel)return;
                    await AddBatchAsync(plan);
                }finally{FinishRequest(t);}
                QueuePanel(t);
            }catch(Exception ex){if(!locked)Warn(ex.Message);}
        }
    }

    void RecoverFiles(Window owner,Session activeTab){
        var d=Sheet("找回中斷傳輸",790,480);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var note=Info("選取同一批的目錄與檔案。核對後才開始傳送，已開始的檔案會驗證雜湊。");
        DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
        var list=StudioList();list.SelectionMode=SelectionMode.Extended;root.Children.Add(list);
        Action render=delegate{
            list.Items.Clear();
            try{
                var records=new List<Receipt>();
                if(Directory.Exists(Receipt.Root))foreach(string path in Directory.EnumerateFiles(Receipt.Root,".pw-*.part.*").Take(2000)){
                    try{
                        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
                        if(path.EndsWith(".wait")&&File.Exists(Path.ChangeExtension(path,"dat")))continue;
                        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None))records.Add(Receipt.Read(f));
                    }catch(Exception){continue;}
                }
                foreach(var item in records.OrderBy(r=>r.Order)){
                    var row=StudioItem(item,item.Label.Replace("\n","   "),item.DirectoryJob?"建立資料夾":
                        item.Size<0?"尚未傳送，使用目前來源內容":"可續傳   ·   "+item.Size+" bytes");
                    row.ToolTip=item.Label;list.Items.Add(row);
                }
                if(list.Items.Count>0)list.SelectedIndex=0;
                else note.Text="沒有可找回的傳輸。使用中的項目請看原佇列。";
            }catch(Exception ex){note.Text=ex.Message;}
        };
        render();
        Action<bool> take=forget=>{
            var records=list.SelectedItems.Cast<ListBoxItem>().Select(x=>(Receipt)x.Tag).OrderBy(x=>x.Order).ToList();
            if(records.Count==0||locked)return;
            var opened=new List<FileStream>();var batch=new List<FileTask>();
            try{
                if(!forget&&records.Count+queue.Count>QueueLimit)throw new IOException("選取後超過 50,000 筆，請分批處理。");
                foreach(var row in records){
                    var path=Path.Combine(Receipt.Root,row.Part+(row.Size<0?".wait":".dat"));
                    var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);opened.Add(file);
                    var r=Receipt.Read(file);
                    if(row.Label!=r.Label||row.From!=r.From||row.To!=r.To||row.Digest!=r.Digest||
                       r.Size<0&&File.Exists(Path.ChangeExtension(path,"dat")))throw new IOException("紀錄已更新，請重新開啟佇列。");
                    if(forget)continue;
                    var job=r.Bind(activeTab);
                    if(r.Parent!=null){
                        job.Parent=batch.Concat(queue).FirstOrDefault(q=>q.Part==r.Parent&&q.NewFolder);
                        if(job.Parent==null&&File.Exists(Path.Combine(Receipt.Root,r.Parent+".wait")))
                            throw new IOException("請一併選取上層資料夾。");
                    }
                    if(r.Size<0)job.Waiting=file;else job.Lease=file;
                    batch.Add(job);
                }
                var confirm=Sheet(forget?"移除紀錄":"確認傳輸",780,500);confirm.Owner=d;
                var content=Body(confirm);var buttons=Footer(content);
                var text=ReadOnlyText();text.Text=String.Join("\r\n\r\n",records.Select(x=>x.Label));content.Children.Add(text);
                var msg=Info(forget?"只刪除選取的紀錄，暫存檔保留。":records.Any(r=>r.ReplaceDigest!=null)?
                    "包含已核對的覆寫工作，將取代標示的既有檔案。兩端內容若有變動會停止。":"請核對主機、帳號和兩端路徑。現有檔案不會覆寫。");
                DockPanel.SetDock(msg,Dock.Top);content.Children.Insert(0,msg);
                buttons.Children.Add(Link("取消",()=>confirm.Close()));
                buttons.Children.Add(Link((forget?"移除 ":"開始傳輸 ")+records.Count+" 項",()=>confirm.DialogResult=true,true));
                if(confirm.ShowDialog()!=true||locked)return;
                if(!forget&&batch.Any(q=>q.Hosts.Any(t=>!Live(t,t.Epoch)||Phase(t)!=7)))throw new IOException("請重新登入原站台。");
                if(forget)foreach(var file in opened)Receipt.Release(file,true);
                else foreach(var job in batch)EnqueueFile(job);
                opened.Clear();note.Text=forget?"已移除紀錄。":"已加入佇列。";render();
            }catch(Exception ex){note.Text=ex.Message;}
            finally{foreach(var file in opened)file.Dispose();}
        };
        foot.Children.Add(PeekAction("大型批次…",()=>RecoverGroups(d,activeTab)));
        foot.Children.Add(PeekAction("全選",()=>list.SelectAll()));
        foot.Children.Add(PeekAction("移除紀錄",()=>take(true)));
        foot.Children.Add(Link("關閉",()=>d.Close()));
        foot.Children.Add(Link("核對並續傳",()=>take(false),true));
        d.ShowDialog();
    }

    internal sealed class RetryTransfer : IOException {
        internal RetryTransfer(string message):base(message){}
    }

    internal sealed partial class FileTask {
        internal bool Queued;
        internal long ExpectedSize=-1,ResumedAt;
        internal FileStream Lease,Waiting;
        internal long Order;
        internal string FromKey,ToKey;
        internal int Retries;
        internal DateTime Due;
        internal void Release(bool forget){
            if(Group!=null){
                var group=Group;Group=null;
                try{group.Release(this,forget);}catch(Exception ex){RecordNotice("無法更新傳輸紀錄",ex.Message,From??To);}
            }
            var file=Lease;Lease=null;Receipt.Release(file,forget);
            file=Waiting;Waiting=null;Receipt.Release(file,forget);
        }
        internal bool SameRoute {get{return Receipt.SiteKey(From)==FromKey&&Receipt.SiteKey(To)==ToKey;}}
        internal bool SameLogin {get{return (From==null||From.Epoch==FromEpoch)&&(To==null||To.Epoch==ToEpoch);}}
        internal void Refresh(){
            FromEpoch=From==null?0:From.Epoch;ToEpoch=To==null?0:To.Epoch;
        }
        internal void RetryLater(Exception ex){
            // Never retry a rejected write, data mismatch or explicit stop.
            if(Pause||locked||Hosts.Any(x=>x.Files.Cancel)){Pause=true;Progress="已暫停";return;}
            if(!NewFolder&&Retries<3&&SameRoute&&
               (ex is RetryTransfer||ex is EndOfStreamException||(!SameLogin&&ex is IOException))){
                int delay=new[]{3,10,30}[Retries++];
                Due=DateTime.UtcNow.AddSeconds(delay);
                Progress="等待重試 "+Retries+"/3   ·   "+Due.ToLocalTime().ToString("HH:mm:ss")+" 起，需原連線   ·   "+ex.Message;
            }else{Progress="已停止    "+ex.Message;Failed=true;}
        }
        internal string VerifyEnd(Session t,string path){
            if(t!=null){
                var result=Inspect(t,"stage",path);
                return result.stamp==ExpectedSize?result.key:null;
            }
            CheckLocalPath(path);
            using(var s=new FileStream(LocalIO(path),FileMode.Open,FileAccess.Read,FileShare.Read))
                return s.Length==ExpectedSize?Hash(s):null;
        }
        internal void Verify(){
            if(!ValidDigest(Digest)||!SameLogin||!SameRoute)throw new IOException("請核對原連線和傳輸紀錄。");
            Check();
            bool source=VerifyEnd(From,Source)==Digest;
            Check();
            bool dest=VerifyEnd(To,Dest)==Digest;
            Check();
            if(!dest||!source)throw new IOException((source?"": "來源內容已變更。")+(dest?"":"目的檔與原始 SHA-256 不符。"));
        }
    }

    static async Task VerifyFile(FileTask q){
        if(q==null||!q.Done||q.NewFolder||q.Running||!q.Hosts.All(t=>Live(t,t.Epoch)&&!t.Files.Busy))
            throw new IOException("請選擇已完成的檔案，並確認兩端連線可用。");
        q.Running=true;q.Progress="重新驗證兩端 SHA-256";
        foreach(var t in q.Hosts)t.Files.Busy=true;
        try{await Task.Run(()=>q.Verify());q.Progress="兩端已驗證    SHA-256 "+q.Digest;}
        catch(Exception ex){q.Progress="驗證未通過    "+ex.Message;throw;}
        finally{q.Running=false;foreach(var t in q.Hosts)FinishRequest(t);}
    }
 }
}
