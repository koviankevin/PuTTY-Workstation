using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    // Only file references live here. Never take ownership of the system clipboard.
    sealed class RemoteClip {
        internal Session From;
        internal int Epoch;
        internal RemoteEntry[] Items;
        internal string Caption {get{return From.Target.Endpoint+"   ·   "+Items.Length+" 項";}}
        internal bool Valid {get{return Live(From,Epoch)&&ConnectedTabs().Contains(From);}}
    }
    static RemoteClip remoteClip;
    static bool RemoteAvailable(){
        if(remoteClip!=null&&!remoteClip.Valid)remoteClip=null;
        return remoteClip!=null;
    }
    void CopyRemoteItems(Session t,RemoteEntry[] entries,string directory){
        if(!Live(t,t.Epoch)||active!=t)return;
        if(entries.Length==0||entries.Length>32||entries.Any(x=>x.Special||x.Name=="."||x.Name==".."||x.Name.Contains("/"))){
            Warn("請選取 1 至 32 個一般檔案或資料夾。");return;
        }
        try{
            var items=entries.Select(e=>new RemoteEntry{Name=e.Name,Folder=e.Folder,Size=e.Size,
                Remote=directory==null?e.Remote:Sftp.Join(directory,e.Name)}).ToArray();
            remoteClip=new RemoteClip{From=t,Epoch=t.Epoch,Items=items};
            ClearPicks(t);
            RecordNotice("已複製遠端項目",remoteClip.Caption+"    ·    在目的地選「貼上遠端項目」",t);
        }catch(Exception ex){Warn(ex.Message);}
    }
    static async Task<DropLocation> ClipboardTarget(Session t,int epoch){
        try{
            var bytes=await Query(t,epoch,Sftp.Locate);
            if(Encoding.ASCII.GetString(bytes).StartsWith("PW-CWD-1 ",StringComparison.Ordinal))
                return new DropLocation(PaneLocation.LookupDirectory(bytes),"目前 Shell 目錄");
            var pane=PaneLocation.Decode(bytes);
            return new DropLocation(pane.Path,"目前 tmux 窗格目錄",pane);
        }catch(Exception){return new DropLocation("","無法確認目前目錄，請輸入遠端絕對路徑");}
    }
    async void PasteLocalFiles(Session t){
        int epoch=t.Epoch;
        if(!Live(t,epoch)||!w.IsEnabled||t!=active)return;
        if(t.Files.Busy){Warn("目前檔案通道忙碌，請稍後再貼上。");return;}
        try{
            if(!Clipboard.ContainsFileDropList())return;
            var paths=Clipboard.GetFileDropList().Cast<string>().ToArray();
            CheckDropSources(paths);
            var target=await ClipboardTarget(t,epoch);
            if(active==t&&Live(t,epoch)&&w.IsEnabled&&!t.Files.Busy)DropPrompt(t,epoch,paths,target);
        }catch(Exception ex){if(!locked)Warn("無法貼上檔案。"+ex.Message);}
    }
    async void PasteRemote(Session t,string directory){
        if(!RemoteAvailable()){Warn("請先在終端檔名或 SFTP 選「複製遠端項目」。");return;}
        var clip=remoteClip;int epoch=t.Epoch;
        var location=directory==null?await ClipboardTarget(t,epoch):new DropLocation(directory,"指定目錄");
        if(!Live(t,epoch)||active!=t||!clip.Valid||!w.IsEnabled)return;
        if(location.Directory==""){Warn("無法確認目前目錄。請開啟 SFTP 並在目的地貼上。");return;}
        await OfferRelay(clip,t,epoch,location,null);
    }
    async Task OfferRelay(RemoteClip clip,Session t,int epoch,DropLocation target,Func<bool> extra){
        var from=clip.From;var hosts=new[]{from,t}.Distinct().ToArray();
        Func<bool> ready=()=>!locked&&!closing&&clip.Valid&&Live(t,epoch)&&(extra==null||extra());
        if(!ready())return;
        if(extra==null&&hosts.Any(h=>h.Files.Busy)){Warn("檔案通道忙碌，請稍後再試。");return;}
        var d=Sheet("貼上遠端項目",650,470);var root=Body(d);var foot=Footer(root);
        var page=Page("複製 "+clip.Items.Length+" 個項目",from.Target.Endpoint+"   →   "+t.Target.Endpoint);
        var dest=Input(page,target.Label,target.Directory,4096);dest.IsReadOnly=true;
        var policy=Choice(page,"同名項目",new[]{"自動重新命名","略過","智慧複製，合併目錄並保留不同內容"},0);
        page.Children.Add(Info("排入可續傳佇列，保留來源，不覆寫。含子目錄，略過連結。最多 50,000 項，分批處理。"));
        page.Children.Add(Info(String.Join("\n",clip.Items.Select(x=>x.Remote))));
        root.Children.Add(Scroll(page));
        foot.Children.Add(Link("取消",()=>d.Close()));
        foot.Children.Add(Link("加入佇列",()=>d.DialogResult=true,true));
        if(d.ShowDialog()!=true||!ready()||extra==null&&(active!=t||hosts.Any(h=>h.Files.Busy)))return;
        foreach(var host in hosts){host.Files.Busy=true;host.Files.Cancel=false;}
        try{
            int rule=policy.SelectedIndex==2?3:policy.SelectedIndex;
            var planner=new PaneJob(null,null,new PaneItem[0]){Peer=t};
            var jobs=await Task.Run(()=>planner.PrepareRelay(from,clip.Items,target.Directory,rule,
                ()=>!locked&&from.Epoch==clip.Epoch&&t.Epoch==epoch&&!from.Files.Cancel&&!t.Files.Cancel));
            if(!ready())return;
            if(target.Pane!=null&&target.Pane.Active&&!await target.Pane.StillActive(t))
                throw new IOException("目前窗格或目錄已變更，請重新貼上。");
            if(!ready())return;
            await AddBatchAsync(jobs);
            RecordNotice("遠端複製",planner.PlanSummary,t);
        }catch(Exception ex){if(!locked)Warn(ex.Message);}
        finally{if(extra==null)foreach(var host in hosts)FinishRequest(host);}
    }
    static List<FileTask> UploadPlan(Session t,string[] paths,string[] targets,DropProgress drop){
        if(paths.Length!=targets.Length||paths.Length==0)throw new InvalidDataException();
        var all=new List<RemoteEntry>();
        for(int i=0;i<paths.Length;i++)LocalBranch(t,paths[i],targets[i],all,0,drop);
        if(all.Count>QueueLimit)throw new IOException("可續傳佇列最多 50,000 項，請分批或使用一般上傳。");
        var parents=new Dictionary<string,FileTask>(StringComparer.Ordinal);
        var jobs=new List<FileTask>();
        foreach(var entry in all){
            FileTask parent;
            parents.TryGetValue(Sftp.Parent(entry.Remote),out parent);
            var job=new FileTask{Source=entry.Relative,To=t,Dest=entry.Remote,NewFolder=entry.Folder,Parent=parent};
            if(entry.Folder)parents.Add(entry.Remote,job);
            jobs.Add(job);
        }
        return jobs;
    }
    static async Task QueueLocalTree(Session t,string[] paths,string[] targets,DropProgress drop){
        int epoch=t.Epoch;t.Files.Cancel=false;t.Files.Busy=t.Files.Transferring=true;
        try{
            var jobs=await Task.Run(()=>UploadPlan(t,paths,targets,drop));
            drop.Check();if(!Live(t,epoch))throw new OperationCanceledException();
            await AddBatchAsync(jobs);
            if(drop.Skipped>0)RecordNotice("已略過連結",drop.Skipped+" 項未加入上傳佇列。",t);
        }finally{FinishRequest(t);}
    }

    // Shell drops use WPF drag events. Virtual terminal drags use the OLE
    // feedback loop below because Explorer can delay descriptor requests.
    void WatchDropTab(Border row,Session t){
        row.AllowDrop=true;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(520)};
        timer.Tick+=delegate{
            timer.Stop();
            if(!locked&&!closing&&w.IsEnabled&&active!=t&&row.IsVisible&&Live(t,t.Epoch)&&!t.Files.Busy)
                Select(t);
        };
        row.DragEnter+=(s,e)=>{
            if(!locked&&active!=t&&(dragFiles!=null||e.Data.GetDataPresent(DataFormats.FileDrop,false)))timer.Start();
        };
        row.DragLeave+=delegate{timer.Stop();};
        row.Unloaded+=delegate{timer.Stop();};
        row.DragOver+=(s,e)=>{e.Effects=DragDropEffects.None;e.Handled=true;};
        row.Drop+=(s,e)=>{timer.Stop();e.Effects=DragDropEffects.None;e.Handled=true;};
    }
    internal sealed class TabHover {
        Session candidate;
        DateTime entered;
        internal Session Activated;
        internal bool Over(Workspace host,Session next,DateTime now){
            if(next!=candidate){candidate=next;entered=now;}
            if(next==null)return false;
            if(now-entered>=TimeSpan.FromMilliseconds(500)&&!host.closing&&!locked&&host.w.IsEnabled&&
                host.active!=next&&!next.Files.Busy&&Live(next,next.Epoch)){
                var old=Activated;Activated=next;
                if(!host.Select(next))Activated=old;
            }
            return true;
        }
    }
 }
}
