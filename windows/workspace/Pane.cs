using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workstation {
 internal sealed class PaneLocation {
    internal string Server,Client,Pane,Path;
    internal bool Matches(PaneLocation other){
        return other!=null&&Server==other.Server&&Client==other.Client&&Pane==other.Pane&&Path==other.Path;
    }
    static string DirectoryName(string value){
        byte[] raw=Convert.FromBase64String(value);
        string path=new UTF8Encoding(false,true).GetString(raw);
        if(raw.Length>4096||Convert.ToBase64String(raw)!=value||!FilePick.Absolute(path)||
           path.Contains("//")||path.Split('/').Any(x=>x=="."||x==".."))
            throw new IOException("無法確認遠端目錄。");
        return path;
    }
    internal static string PreviewDirectory(byte[] reply){
        if(reply.Length<=5550){
            var match=Regex.Match(Encoding.ASCII.GetString(reply),@"\APW-CWD-1 ([A-Za-z0-9+/]{1,5464}={0,2})\r?\n?\z");
            if(match.Success)return DirectoryName(match.Groups[1].Value);
        }
        return Decode(reply).Path;
    }
    internal static PaneLocation Decode(byte[] reply){
        if(reply.Length<=5550){
            string data=Encoding.ASCII.GetString(reply);
            var match=Regex.Match(data,@"\APW-PANE-1 ([1-9][0-9]{0,9}) ([1-9][0-9]{0,9}) (%[0-9]{1,10}) ([A-Za-z0-9+/]{1,5464}={0,2})\r?\n?\z");
            if(match.Success){
                var g=match.Groups;
                return new PaneLocation{Server=g[1].Value,Client=g[2].Value,Pane=g[3].Value,Path=DirectoryName(g[4].Value)};
            }
        }
        throw new IOException("無法確認目前的 tmux 窗格。");
    }
 }
 internal sealed class PaneState {
    internal int Revision;
    internal PaneLocation Current;
    internal DateTime Next;
    internal Task<bool> Pending;
    internal string Warning;
    internal void Reset(){Revision++;Current=null;Warning=null;Next=DateTime.MinValue;Pending=null;}
 }
 internal partial class Workspace {
    void PaneCaption(Session t){
        var p=t.Pane;int mode=t.Target.PaneMode;
        string name=mode==1?"tmux "+(p.Current==null?"…":p.Current.Pane):
            mode==2?"手動同步":mode==3?"固定":t.Target.Follow?"Shell":"";
        if(p.Warning!=null)name="tmux 暫停";
        var bar=Text("Destination");
        bar.Text=(name==""?"":name+"  ·  ")+t.Target.Endpoint+"  ▾";
        bar.ToolTip=(p.Warning??t.Target.Endpoint)+"\n按一下選擇工作目錄模式或同步目前窗格。";
    }
    void PaneMenu(ItemsControl menu,Session t){
        int mode=t.Target.PaneMode;
        Menu(menu,(mode==1?"✓  ":"")+"tmux · 自動跟隨目前窗格",()=>SetPaneMode(t,1));
        Menu(menu,(mode==2?"✓  ":"")+"tmux · 手動同步",()=>SetPaneMode(t,2));
        Menu(menu,(mode==3?"✓  ":"")+"固定在目前 SFTP 目錄",()=>SetPaneMode(t,3));
        if(mode==1||mode==2)Menu(menu,"立即同步目前窗格",()=>FollowNow(t,true));
        Menu(menu,"SFTP 登入家目錄",()=>{
            if(t!=active||!Live(t,t.Epoch)||t.Files.Busy)return;
            t.Target.Follow=false;t.Target.PaneMode=0;t.Pane.Reset();t.Files.Open=true;
            Request(t,Sftp.List,".",null);
        });
    }
    void SetPaneMode(Session t,int mode){
        if(active!=t||!Live(t,t.Epoch))return;
        if(t.Files.Busy&&t.Pane.Pending==null){Warn("傳輸或查詢中，請稍後再試。");return;}
        t.Target.PaneMode=mode;t.Target.Follow=false;t.Cwd=null;t.Pane.Reset();
        if(t.Files.Open)PaneCaption(t);
        if(mode!=3)FollowNow(t,true);
        else if(t.Files.Open&&!t.Files.Loaded&&!t.Files.Busy)Request(t,Sftp.List,t.Files.Directory,null);
    }
    void BrowseTo(Session t,string path){
        if(t.Files.Busy)return;
        if(t.Target.PaneMode==1&&path!=t.Files.Directory){t.Target.PaneMode=3;t.Pane.Reset();}
        Request(t,Sftp.List,path,null);
    }
    static async Task<PaneLocation> ReadPane(Session t,int epoch){
        return PaneLocation.Decode(await Query(t,epoch,Sftp.Pane));
    }
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    bool PaneIdle(){
        return IsWindowEnabled(new WindowInteropHelper(w).Handle)&&popup==null&&
            !highlighted&&pendingDrag==null&&!Entries.IsMouseCaptureWithin&&
            !Field("Remote").IsKeyboardFocusWithin&&Mouse.LeftButton==MouseButtonState.Released;
    }
    void PaneTick(Session t){
        if(t.Target.PaneMode!=1||active!=t||!t.Files.Open||DateTime.UtcNow<t.Pane.Next||
           t.Files.Busy||t.Pane.Pending!=null||!t.Docked||!w.IsEnabled||w.WindowState==WindowState.Minimized||
           !Live(t,t.Epoch)||!PaneIdle())return;
        FollowNow(t,false);
    }
    async void FollowNow(Session t,bool notify){
        bool ok=await SyncPane(t,!notify);
        if(!ok&&notify&&t==active&&w.IsEnabled&&Live(t,t.Epoch))Warn(t.Pane.Warning??"請待連線或傳輸完成後再同步。");
    }
    async Task<bool> SyncPane(Session t,bool background){
        var p=t.Pane;
        if(p.Pending!=null)return await p.Pending;
        if(t.Files.Busy||!Live(t,t.Epoch)||active!=t||!w.IsEnabled)return false;
        var job=RefreshPane(t,background);
        p.Pending=job;
        try{return await job;}
        finally{if(p.Pending==job)p.Pending=null;}
    }
    async Task<bool> RefreshPane(Session t,bool background){
        int epoch=t.Epoch,revision=t.Pane.Revision;
        var p=t.Pane;var f=t.Files;
        p.Next=DateTime.UtcNow.AddSeconds(2.5);
        Func<bool> valid=()=>active==t&&tabs.Contains(t)&&!closing&&w.IsEnabled&&Live(t,epoch)&&
            revision==p.Revision&&(!background||f.Open&&PaneIdle());
        string problem="無法確認這條 SSH 唯一的 tmux 窗格，保留原目錄。請檢查遠端環境，或選擇固定目錄。";
        try{
            var location=await ReadPane(t,epoch);
            if(!valid())return false;
            bool changed=f.Directory!=location.Path;
            if(f.Open&&(changed||!f.Loaded)){
                problem="無法用 SFTP 開啟窗格目錄，保留原目錄。";
                f.Busy=true;
                try{
                    var entries=await Task.Run(()=>Sftp.Run(t.Engine,Sftp.List,location.Path,null));
                    if(!valid())return false;
                    f.Entries=entries;f.Loaded=true;f.Directory=location.Path;
                    f.Note=entries.Count==0?"目錄是空的":entries.Count+" 個項目";f.Error=false;
                }finally{f.Busy=false;}
                p.Current=location;p.Warning=null;ShowFiles();
            }else{
                if(changed){f.Directory=location.Path;f.Entries.Clear();f.Loaded=false;}
                p.Current=location;p.Warning=null;
                if(f.Open)PaneCaption(t);
            }
            p.Next=DateTime.UtcNow.AddSeconds(2.5);
            return true;
        }catch(Exception){
            if(valid()){
                p.Next=DateTime.UtcNow.AddSeconds(8);p.Warning=problem;p.Current=null;
                if(f.Open)PaneCaption(t);
            }
            return false;
        }
    }
    async Task<bool> PreparePane(Session t,bool quiet=false){
        if(t.Target.PaneMode!=1)return active==t&&Live(t,t.Epoch);
        if(await SyncPane(t,false))return t.Target.PaneMode==1&&t.Pane.Current!=null&&active==t&&Live(t,t.Epoch);
        if(!quiet&&active==t&&w.IsEnabled&&Live(t,t.Epoch))Warn(t.Pane.Warning??"分頁忙碌或已切換，請再試一次。");
        return false;
    }
    static async Task VerifyPane(Session t,int epoch,PaneLocation expected){
        if(expected!=null&&!expected.Matches(await ReadPane(t,epoch)))
            throw new IOException("窗格或目錄已變更，請重新拖入檔案。");
    }
    async void PaneDiff(Session t){
        if(await PreparePane(t))Changes(w,t,ProjectRoot(t));
    }
    async void PromptCurrent(Session t,string name){
        if(!await PreparePane(t))return;
        int epoch=t.Epoch;
        string dir=await PreviewRoot(t,epoch,name,null);
        if(active==t&&Live(t,epoch)&&w.IsEnabled)FilePrompt(w,t,name,dir);
    }
 }
}
