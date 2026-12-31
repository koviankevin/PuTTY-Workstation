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
    [DataContract] sealed class Receipt {
        [DataMember] internal string From,To,Source,Dest,Part,Digest;
        [DataMember] internal long Size;
        internal static string SiteKey(Session t){
            return t==null?"":t.Target.LoginId+"\n"+t.Target.Profile;
        }
        internal static string Root{get{return Path.Combine(HomePath,"Transfers");}}
        static readonly byte[] purpose=Encoding.UTF8.GetBytes("PuTTY Workstation transfer 1");
        internal static FileStream Save(FileTask q,long length){
            var record=new Receipt{From=q.FromKey,To=q.ToKey,Source=q.Source,Dest=q.Dest,
                Digest=q.Digest,Size=length,Part=q.Part};
            byte[] bytes;
            using(var ms=new MemoryStream()){
                new DataContractJsonSerializer(typeof(Receipt)).WriteObject(ms,record);
                bytes=ProtectedData.Protect(ms.ToArray(),purpose,DataProtectionScope.CurrentUser);
            }
            if(bytes.Length>131072)throw new IOException("傳輸紀錄過大。");
            Directory.CreateDirectory(Root);
            var file=new FileStream(Path.Combine(Root,q.Part+".dat"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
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
                if(r==null||r.From==null||r.To==null||r.From+r.To==""||r.Size<0||
                   !Regex.IsMatch(r.Part??"",@"\A\.pw-[a-f0-9]{32}\.part\z")||
                   Path.GetFileName(file.Name)!=r.Part+".dat"||!ValidDigest(r.Digest)||
                   String.IsNullOrEmpty(r.Source)||String.IsNullOrEmpty(r.Dest))throw new InvalidDataException();
                return r;
            }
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
                Dest=Dest,Part=Part,Digest=Digest,ExpectedSize=Size};
            if(job.From==job.To)throw new IOException("無法區分來源與目的分頁。");
            return job;
        }
        internal string Label {get{return (From==""?"本機":From.Split('\n')[0])+"   "+Source+
            "\n→   "+(To==""?"本機":To.Split('\n')[0])+"   "+Dest;}}
    }

    static bool ValidDigest(string value){return Regex.IsMatch(value??"",@"\A[a-f0-9]{64}\z");}

    static void QueueUploads(Session t,string[] paths,string[] targets){
        if(paths.Length!=targets.Length||paths.Any(p=>!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))
            throw new IOException("可續傳上傳僅接受一般檔案。資料夾請改用同步資料夾。");
        AddBatch(paths.Select((p,i)=>new FileTask{To=t,Source=p,Dest=targets[i]}).ToArray());
    }

    void QueueDownloads(Session t,string[] paths){
        int epoch=t.Epoch;
        var names=paths.Select(p=>p.Substring(p.LastIndexOf('/')+1)).ToArray();
        if(names.Any(n=>!RemoteDrag.ValidName(n))||names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length){
            Warn("請分開下載同名項目，或確認檔名可用於 Windows。");return;
        }
        using(var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="可續傳下載至新檔案，需遠端 Python 3。"}){
            if(dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK||!Live(t,epoch)||active!=t)return;
            try{
                AddBatch(paths.Select((p,i)=>new FileTask{From=t,Source=p,Dest=Path.Combine(dialog.SelectedPath,names[i])}).ToArray());
                QueuePanel(t);
            }catch(Exception ex){if(!locked)Warn(ex.Message);}
        }
    }

    void RecoverFiles(Window owner,Session activeTab){
        var d=Sheet("找回中斷傳輸",790,480);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var note=Info("僅列出這個 Windows 使用者尚未完成的傳輸。先登入原站台，核對路徑後才會續傳。");
        DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        try{
            if(Directory.Exists(Receipt.Root))
                foreach(string file in Directory.EnumerateFiles(Receipt.Root,".pw-*.part.dat").Take(1000)){
                    try{
                        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)continue;
                        using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None)){
                            var r=Receipt.Read(f);
                            list.Items.Add(StudioItem(file,r.Label.Replace("\n","   "),r.Size+" bytes   ·   "+r.Part));
                        }
                    }catch(Exception){continue;} // Active in another process, or unreadable.
                }
        }catch(Exception e){note.Text=e.Message;}
        if(list.Items.Count==0){note.Text="沒有可找回的傳輸。使用中的項目請看原佇列。";}
        else list.SelectedIndex=0;
        Action<bool> take=forget=>{
            var row=list.SelectedItem as ListBoxItem;if(row==null||locked)return;
            FileStream f=null;
            try{
                f=new FileStream((string)row.Tag,FileMode.Open,FileAccess.Read,FileShare.None);
                var r=Receipt.Read(f);
                var job=forget?null:r.Bind(activeTab);
                if(!Confirm(d,forget?"移除紀錄":"確認續傳",r.Label+"\n\n"+
                    (forget?"只移除這筆紀錄。暫存檔將保留。\n"+r.Part:
                    "請核對主機與登入帳號。將重新驗證來源與已傳內容，不覆寫現有檔案。")))return;
                if(forget)Receipt.Release(f,true);
                else{
                    if(!job.Hosts.All(t=>Live(t,t.Epoch)))throw new IOException("請重新登入原站台。");
                    EnqueueFile(job);job.Lease=f;
                }
                f=null;list.Items.Remove(row);
                note.Text=forget?"已移除紀錄。":"已加入佇列。";
            }catch(Exception e){note.Text=e.Message;}
            finally{if(f!=null)f.Dispose();}
        };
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
        internal FileStream Lease;
        internal string FromKey,ToKey;
        internal int Retries;
        internal DateTime Due;
        internal void Release(bool forget){
            var file=Lease;Lease=null;Receipt.Release(file,forget);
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
