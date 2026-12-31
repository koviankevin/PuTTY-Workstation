using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    sealed partial class PaneJob {
        internal volatile FileTask RelayFile;
        readonly List<FileTask> plan=new List<FileTask>();
        readonly HashSet<string> reserved=new HashSet<string>(StringComparer.Ordinal);
        int scanned,skipped,renamed;
        static void CheckRelay(Func<bool> valid){
            if(!valid())throw new OperationCanceledException();
        }
        Dictionary<string,RemoteEntry> Existing(string directory){
            FileTask.Inspect(Peer,"folder",directory);
            return Sftp.Run(Peer.Engine,Sftp.List,directory,null,null,-1,true).ToDictionary(e=>e.Name,StringComparer.Ordinal);
        }
        void PlanLevel(Session t,RemoteEntry[] entries,string directory,bool exists,int depth,int policy,Func<bool> valid){
            CheckRelay(valid);
            var names=exists?Existing(directory):new Dictionary<string,RemoteEntry>();
            foreach(var entry in entries){
                CheckRelay(valid);
                if(++scanned>10000||depth>50)throw new IOException("每批上限為 10,000 項、50 層子目錄。");
                Status="跨主機掃描   ·   "+scanned+" 項";
                if(entry.Special){skipped++;continue;}
                string name=entry.Name,source=entry.Remote,dest=Sftp.Join(directory,name);
                RemoteEntry old;
                names.TryGetValue(name,out old);
                bool merge=false;
                if(old!=null||reserved.Contains(dest)){
                    if(policy==1){skipped++;continue;}
                    merge=policy==3&&old!=null&&!old.Special&&!reserved.Contains(dest)&&old.Folder&&entry.Folder;
                    if(!merge){
                        int dot=entry.Folder?-1:name.LastIndexOf('.');
                        string stem=dot>0?name.Substring(0,dot):name,ext=dot>0?name.Substring(dot):"";
                        StudioRow hash=null;
                        bool identical=false;
                        for(int n=2;names.TryGetValue(name,out old)||reserved.Contains(dest);n++){
                            CheckRelay(valid);
                            if(policy==3&&old!=null&&!old.Folder&&!old.Special&&!entry.Folder&&entry.Size==old.Size){
                                if(hash==null)hash=FileTask.Inspect(t,"stage",source);
                                var other=FileTask.Inspect(Peer,"stage",dest);
                                if(ObjectId(hash.key)&&hash.key==other.key&&hash.stamp==other.stamp){
                                    identical=true;break;
                                }
                            }
                            name=stem+" ("+n+")"+ext;dest=Sftp.Join(directory,name);
                        }
                        if(identical){skipped++;continue;}
                        renamed++;
                    }
                }
                reserved.Add(dest);
                if(!merge)plan.Add(new FileTask{From=t,To=Peer,FromEpoch=t.Epoch,ToEpoch=Peer.Epoch,
                    Source=source,Dest=dest,NewFolder=entry.Folder});
                if(entry.Folder){
                    FileTask.Inspect(t,"folder",source);
                    var children=Sftp.Run(t.Engine,Sftp.List,source,null,null,-1,true);
                    foreach(var child in children)child.Remote=Sftp.Join(source,child.Name);
                    PlanLevel(t,children.ToArray(),dest,merge,depth+1,policy,valid);
                }
            }
        }
        void CheckMaps(Session t){
            if(new PaneGrid(Sftp.Operation(t.Engine,Sftp.PaneMap)).Digest!=Grid.Digest||
               new PaneGrid(Sftp.Operation(Peer.Engine,Sftp.PaneMap)).Digest!=OtherGrid.Digest)
                throw new IOException("主機、窗格或目錄已變更，請重新拖曳。");
        }
        string Relay(Session t,int policy,Func<bool> valid){
            if(t==Peer||Insert||policy==2)throw new InvalidOperationException();
            CheckMaps(t);
            PlanLevel(t,Items.Select(i=>i.Entry).ToArray(),Destination,true,0,policy,valid);
            CheckMaps(t);
            CheckRelay(valid);
            int done=0;
            foreach(var file in plan){
                CheckRelay(valid);
                RelayFile=file;
                Status=(done+1)+" / "+plan.Count+"   ·   "+file.Source.Substring(file.Source.LastIndexOf('/')+1);
                try{
                    if(file.NewFolder)FileTask.Inspect(Peer,"make",file.Dest);
                    else file.Copy();
                }catch{
                    if(!file.NewFolder&&Peer.Epoch==file.ToEpoch&&!Peer.Retrying)
                        try{FileTask.Inspect(Peer,"discard",file.Dest,file.Part);}catch(Exception){}
                    throw;
                }finally{RelayFile=null;}
                Percent=++done*100/plan.Count;
            }
            return "已複製 "+done+" 項"+(skipped==0?"":"，略過 "+skipped+" 項")+
                (renamed==0?"":"，改名 "+renamed+" 項");
        }
    }

    void ShowPaneJobs(){
        var d=Sheet("窗格複製",620,390);
        var root=Body(d);var foot=Footer(root);
        var box=Page("窗格複製","請保持來源和目標分頁連線。");
        root.Children.Add(Scroll(box));
        var labels=new Dictionary<PaneJob,TextBlock>();
        foreach(var job in paneRuns.ToArray()){
            var line=Info("");labels[job]=line;
            box.Children.Add(Info(job.Owner.Target.Endpoint+"   →   "+(job.Peer??job.Owner).Target.Endpoint+"   "+job.Destination));
            box.Children.Add(line);
            var stop=PeekAction("取消複製",()=>{if(paneRuns.Contains(job))job.Owner.Files.Cancel=true;});
            box.Children.Add(stop);
        }
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(200)};
        timer.Tick+=delegate{
            foreach(var p in labels)p.Value.Text=paneRuns.Contains(p.Key)?
                (p.Key.Owner.Files.Cancel?"正在取消…":p.Key.Progress):"已結束，詳見傳輸紀錄";
        };
        timer.Start();d.Closed+=delegate{timer.Stop();};
        foot.Children.Add(Link("關閉",()=>d.Close()));d.ShowDialog();
    }
 }
}
