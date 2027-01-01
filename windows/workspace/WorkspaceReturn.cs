using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    static readonly byte[] returnPurpose=Encoding.UTF8.GetBytes("PuTTY Workstation window state 1");

    static byte[] PortableSettings(){
        var layouts=File.Exists(db.LayoutPath)?Saved():null;
        // DPAPI blobs can only be used on the originating account.
        if(layouts!=null)foreach(var item in layouts)item.Context="";
        return Serialize(new Archive{Sites=db.All,Windows=layouts});
    }

    internal static bool ValidSessionName(string name){
        return Regex.IsMatch(name??"",@"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,63}\z");
    }
    internal static bool ValidPoint(string point){
        if(String.IsNullOrEmpty(point)||point.Length>5559)return false;
        string[] fields=point.Split(':');
        if(fields.Length!=2||point==":"||fields[1]!=""&&!ValidSessionName(fields[1]))return false;
        if(fields[0]=="")return true;
        try{PaneLocation.DirectoryName(fields[0]);return true;}catch(Exception){return false;}
    }
    internal static string StartPoint(Site site){
        if(site.TmuxSession!="")return ":"+site.TmuxSession;
        return site.RememberLocation&&ValidPoint(site.ReturnPoint)?site.ReturnPoint:"";
    }
    static string BindSite(Site site){
        string key=site.Endpoint+"\n"+site.Profile+"\n"+site.SiteId+"\n"+site.Via+
            (site.RouteId!=""?site.RouteId:String.Concat(Route(site,db.All).Select(x=>"|"+x.Endpoint)));
        using(var input=new MemoryStream(Encoding.UTF8.GetBytes(key)))return FileTask.Hash(input);
    }
    static bool MatchesSite(Site site,SessionPlan plan){
        return plan.Binding==""||plan.Binding==BindSite(site);
    }
    static string PackContext(List<Session> tabs){
        if(tabs.Count==0)return "";
        var plans=tabs.Select(CapturePlan).ToList();
        foreach(var p in plans){p.Rules.Clear();CheckPlan(p);}
        return Convert.ToBase64String(ProtectedData.Protect(Serialize(plans),returnPurpose,DataProtectionScope.CurrentUser));
    }
    static List<SessionPlan> UnpackContext(WindowLayout item){
        if(item.Context=="")return item.Tabs.Select(s=>(SessionPlan)null).ToList();
        try{
            var data=ProtectedData.Unprotect(Convert.FromBase64String(item.Context),returnPurpose,DataProtectionScope.CurrentUser);
            var plans=Deserialize<List<SessionPlan>>(data);
            if(plans.Count!=item.Tabs.Count)throw new InvalidDataException();
            foreach(var p in plans){
                CheckPlan(p);
                if(!ValidDigest(p.Binding)||p.Rules.Count!=0)throw new InvalidDataException();
            }
            return plans;
        }catch(Exception){throw new IOException("無法讀取這個 Windows 帳號的工作區位置。請用原帳號還原或重新儲存。");}
    }
    static string PointLabel(Site site,SessionPlan plan){
        if(!MatchesSite(site,plan))return "   ·   站台已變更，略過舊位置";
        var point=site.TmuxSession!=""?":"+site.TmuxSession:site.RememberLocation?plan.Point:"";
        if(point=="")return "";
        if(!ValidPoint(point))throw new InvalidDataException();
        var fields=point.Split(':');
        return (fields[1]!=""?"   ·   tmux "+fields[1]:"")+
            (fields[0]!=""?"   ·   "+PaneLocation.DirectoryName(fields[0]):"");
    }
    static string DescribeRestore(List<WindowLayout> items){
        var lines=new List<string>();
        foreach(var item in items){
            var group=UnpackContext(item);
            for(int i=0;i<item.Tabs.Count;i++){
                var site=item.Tabs[i];var p=group[i];string line=Destination(site);
                if(p!=null){
                    line+=PointLabel(site,p);
                    if(MatchesSite(site,p))line+=PreviewSummary(p);
                    if(MatchesSite(site,p)&&p.Browser)line+="   ·   SFTP "+p.Directory;
                }else if(site.TmuxSession!="")line+="   ·   tmux "+site.TmuxSession;
                lines.Add(line);
            }
        }
        return String.Join("\n",lines);
    }
    static void ApplyContext(Session t,SessionPlan plan,bool forward){
        CheckPlan(plan);
        t.Files.Directory=plan.Directory;
        t.Files.Open=t.Files.PendingOpen=plan.Browser;
        t.RemotePriority=plan.RemoteKeys;t.LocalMouse=plan.LocalMouse;
        t.ApplyModes=t.RemotePriority||t.LocalMouse;
        if(!forward)plan.Rules.Clear();
        if(plan.Rules.Count>0||plan.Views!=null)t.PendingPlan=plan;
    }

    // Run through the existing, serialized bridge. No terminal output is parsed.
    static async Task ReadPoint(Session t){
        int epoch=t.Epoch;
        t.Files.Busy=true;
        try{
            var engine=t.Engine;
            var data=await Task.Run(()=>Sftp.Operation(engine,Sftp.WorkspacePoint));
            if(!Live(t,epoch)||data.Length>5600)return;
            string line=Encoding.ASCII.GetString(data).TrimEnd('\n','\r');
            if(!line.StartsWith("PW-RETURN-1 ",StringComparison.Ordinal))return;
            string point=line.Substring(12);
            if(!ValidPoint(point))return;
            if(t.Target.TmuxSession!="")point=":"+t.Target.TmuxSession;
            if(point==t.LastPoint)return;
            await Task.Run(()=>Sftp.Operation(engine,Sftp.RememberPoint,".",point));
            if(Live(t,epoch))t.LastPoint=point;
        }catch(Exception){ /* A foreground application or unsupported host has no new checkpoint. */ }
        finally{t.Files.Busy=false;}
    }
    static Task RefreshPoint(Session t,bool now){
        if(t.ReadingPoint!=null&&!t.ReadingPoint.IsCompleted)return t.ReadingPoint;
        if(!t.Target.RememberLocation||t.Target.NativeConfig||t.Target.TmuxSession!=""||
           !t.Docked||(!now&&DateTime.UtcNow<t.NextPoint)||!Live(t,t.Epoch)||t.Files.Busy||
           Phase(t)!=7)return Task.FromResult(false);
        t.NextPoint=DateTime.UtcNow.AddSeconds(15);
        return t.ReadingPoint=ReadPoint(t);
    }
    static async Task RefreshWorkspace(){
        var outstanding=ConnectedTabs().Select(t=>RefreshPoint(t,true)).ToArray();
        await Task.WhenAny(Task.WhenAll(outstanding),Task.Delay(2500));
    }
    bool saving;
    async void RememberNow(bool close){
        if(saving||locked||closing)return;
        saving=true;
        try{
            await RefreshWorkspace();
            if(locked||closing||!windows.Contains(this))return;
            Remember(close);
            if(close){
                closing=true;
                foreach(var t in tabs.ToArray())CloseEngine(t);
                if(tabs.Count==0)w.Close();
            }
        }finally{saving=false;}
    }
    static void ApplyModes(Session t){
        if(!t.ApplyModes||!t.Docked||t.Retrying||!Terminal.Owns(t))return;
        if(t.RemotePriority&&!Terminal.Control(t,1,1))return;
        if(t.LocalMouse&&!Terminal.Control(t,2,1))return;
        t.ApplyModes=false;
    }
    static int RetryCount(Session t){
        return Terminal.Owns(t)?(int)GetProp(t.Handle,"PuTTY.Workstation.Retry").ToInt64():0;
    }
 }
}
