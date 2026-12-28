using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    static void PaneChecks(Workspace a,Session t,Session sibling){
        foreach(string body in new[]{"ambiguous","1 2 %3 cmVs","1 2 %3 L2EvLi4vYg==","1 2 %3 Lw0=",
            "1 2 %3 L/8=","1 2 %3 Ly4=","1 2 %3 Lw==\nPW-PANE-1 4 5 %6 Lw==","1 2 %3 "+new string('A',5600)}){
            bool bad=false;
            try{PaneLocation.Decode(Encoding.ASCII.GetBytes("PW-PANE-1 "+body+"\n"));}
            catch(Exception){bad=true;}
            Check(bad,"reject invalid or ambiguous pane report");
        }
        var p=t.Pane;var f=t.Files;int epoch=t.Epoch;
        Check(t.Target.PaneMode==0&&!f.Busy&&t==a.active,"pane tracking defaults off");
        a.SetPaneMode(t,2);
        Until(()=>p.Pending==null,"manual pane synchronization");
        Check(p.Current!=null&&p.Current.Pane=="%0"&&f.Directory=="/work/with space"&&!f.Loaded,"current pane without opening browser");
        a.ToggleFiles(true);Until(()=>!f.Busy&&f.Loaded,"manual SFTP lists correct folder");
        Check(f.Entries.Any(x=>x.Name=="readme.txt")&&ProjectRoot(t)==f.Directory,"manual preview and Git root");
        p.Next=DateTime.MinValue;a.PaneTick(t);
        Check(!f.Busy&&p.Pending==null,"manual mode stays idle");
        a.SetPaneMode(t,1);
        Until(()=>p.Pending==null,"automatic pane switch");
        Check(f.Directory=="/work/測試"&&f.Loaded&&p.Current.Pane=="%7"&&!f.Entries.Any(x=>x.Name=="readme.txt"),"new folder replaces old entries atomically");
        var same=a.PreparePane(t,true);var joined=a.PreparePane(t,true);
        Until(()=>same.IsCompleted&&joined.IsCompleted,"simultaneous consumers share a pane lookup");
        Check(same.Result&&joined.Result&&ProjectRoot(t)=="/work/測試","matching Unicode root");
        var git=Studio(t,epoch,"trees",ProjectRoot(t));
        Until(()=>git.IsCompleted,"Git uses the pane root");git.GetAwaiter().GetResult();
        File.WriteAllBytes("pane-upload.txt",Encoding.ASCII.GetBytes("pane test"));
        var paths=new[]{Path.GetFullPath("pane-upload.txt")};
        var blocked=a.DropTransfer(t,epoch,paths,DropTargets(ProjectRoot(t),paths),false,p.Current);
        Until(()=>blocked.IsCompleted,"check changed pane before upload");
        Check(blocked.IsFaulted&&blocked.Exception.InnerException is IOException&&!f.Busy,"switch prevents upload");
        var again=a.PreparePane(t,true);Until(()=>again.IsCompleted,"resolve upload target");
        Check(again.Result&&RemotePath(ProjectRoot(t),"./readme.txt")=="/work/with space/readme.txt","terminal preview ignores stale hints");
        var upload=a.DropTransfer(t,epoch,paths,DropTargets(ProjectRoot(t),paths),false,p.Current);
        Until(()=>upload.IsCompleted,"verified upload to original pane");upload.GetAwaiter().GetResult();
        var preview=PeekBytes(t,RemotePath(ProjectRoot(t),"pane-upload.txt"),9,128);
        Check(Encoding.ASCII.GetString(preview)=="pane test","read uploaded file via the active pane preview path");
        File.WriteAllBytes("pane-second.txt",Encoding.ASCII.GetBytes("confirmed destination"));
        paths=new[]{Path.GetFullPath("pane-second.txt")};
        var moved=a.DropTransfer(t,epoch,paths,DropTargets(ProjectRoot(t),paths),true,p.Current);
        Until(()=>moved.IsCompleted,"switch panes during upload");
        Check(moved.IsFaulted&&moved.Exception.InnerException.Message.Contains("未填入"),"no paste after pane switch");
        var previous=f.Entries;
        foreach(string why in new[]{"ambiguous client","SFTP permission denied"}){
            var denied=a.PreparePane(t,true);Until(()=>denied.IsCompleted,why);
            Check(!denied.Result&&p.Current==null&&ProjectRoot(t)==null&&p.Warning!=null&&
                  previous==f.Entries&&f.Directory=="/work/with space","keep listing and reject stale target");
        }
        var late=a.PreparePane(t,true);a.SetPaneMode(t,3);
        Until(()=>late.IsCompleted,"delayed pane reply");
        Check(!late.Result&&p.Current==null&&ProjectRoot(t)=="/work/with space","pin discards late reply");
        a.SetPaneMode(t,1);
        Until(()=>p.Pending==null,"resume tracking");
        Check(p.Current!=null&&p.Current.Pane=="%0"&&sibling.Pane.Current==null&&sibling.Target.PaneMode==0,"independent connections");
        f.Busy=true;p.Next=DateTime.MinValue;a.PaneTick(t);
        Check(p.Pending==null,"defer tracking while transfer owns SSH channel");f.Busy=false;
        Until(()=>p.Pending==null&&p.Current!=null&&p.Current.Pane=="%7"&&f.Directory=="/work/測試","visible SFTP follows active pane on timer");
        a.ToggleFiles(false);p.Next=DateTime.MinValue;a.PaneTick(t);
        Check(!f.Busy&&p.Pending==null,"hidden browser stays idle");
        a.SetPaneMode(t,3);
    }
 }
}
