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
    internal string Path,Identity;
    internal bool Active;
    internal static string DirectoryName(string value){
        byte[] raw=Convert.FromBase64String(value);
        string path=new UTF8Encoding(false,true).GetString(raw);
        if(raw.Length>4096||Convert.ToBase64String(raw)!=value||!FilePick.Absolute(path)||
           path.Contains("//")||path.Split('/').Any(x=>x=="."||x==".."))
            throw new IOException("無法確認遠端目錄。");
        return path;
    }
    internal static string LookupDirectoryForDrop(byte[] reply){
        return Encoding.ASCII.GetString(reply).StartsWith("PW-DROP-1 ",StringComparison.Ordinal)?
            Decode(reply,true).Path:LookupDirectory(reply);
    }
    internal static string LookupDirectory(byte[] reply){
        if(reply.Length<=5550){
            var match=Regex.Match(Encoding.ASCII.GetString(reply),@"\APW-CWD-1 ([A-Za-z0-9+/]{1,5464}={0,2})\r?\n?\z");
            if(match.Success)return DirectoryName(match.Groups[1].Value);
        }
        return Decode(reply).Path;
    }
    internal static PaneLocation Decode(byte[] reply,bool drop=false){
        if(reply.Length<=5550){
            string data=Encoding.ASCII.GetString(reply);
            string prefix=drop?@"\APW-DROP-1 (?<active>[01]) ":@"\APW-PANE-1 ";
            var match=Regex.Match(data,prefix+@"([1-9][0-9]{0,9} [1-9][0-9]{0,9} %[0-9]{1,10}) ([A-Za-z0-9+/]{1,5464}={0,2})\r?\n?\z");
            if(match.Success){
                var g=match.Groups;
                return new PaneLocation{Path=DirectoryName(g[2].Value),Identity=g[1].Value,
                    Active=!drop||g["active"].Value=="1"};
            }
        }
        throw new IOException("無法確認目前的工作目錄。");
    }
    // Called while the upload owns the tab's file bridge. Never paste into
    // the focused terminal on behalf of a different tmux pane.
    internal async Task<bool> StillActive(Session t){
        if(!Active)return false;
        try{
            var now=Decode(await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Locate)));
            return now.Identity==Identity&&now.Path==Path;
        }catch(Exception){return false;}
    }
 }
 internal partial class Workspace {
    // A single read-only query on this SSH connection. Do not move SFTP
    // or type a command into the user's terminal.
    static async Task<string> TerminalDirectory(Session t,int epoch){
        try{return PaneLocation.LookupDirectory(await Query(t,epoch,Sftp.Locate));}
        catch(Exception){return null;}
    }
    void PaneCaption(Session t){
        string name=t.Target.PaneMode==3?"固定  ·  ":t.Target.Follow?"Shell  ·  ":"";
        var bar=Text("Destination");
        bar.Text=name+t.Target.Endpoint+"  ▾";
        bar.ToolTip=t.Target.Endpoint+"\n選擇登入家目錄或固定目前的 SFTP 目錄。";
    }
    void PaneMenu(ItemsControl menu,Session t){
        if(t.Trail.Step(-1)!=null)Menu(menu,"上一個目錄    Alt+←",()=>HistoryMove(t,-1));
        if(t.Trail.Step(1)!=null)Menu(menu,"下一個目錄    Alt+→",()=>HistoryMove(t,1));
        if(!String.IsNullOrEmpty(t.Target.User))Menu(menu,"最近開啟的檔案…",()=>RecentDocuments(t));
        Menu(menu,"SFTP 登入家目錄",()=>ChooseDirectory(t,true));
        Menu(menu,(t.Target.PaneMode==3?"✓  ":"")+"固定在目前 SFTP 目錄",()=>ChooseDirectory(t,false));
    }
    void ChooseDirectory(Session t,bool home){
        if(t!=active||!Live(t,t.Epoch))return;
        if(t.Files.Busy){Warn("傳輸或查詢中，請稍後再試。");return;}
        t.Target.Follow=false;t.Target.PaneMode=home?0:3;t.Cwd=null;t.DirectoryRevision++;
        if(home){t.Files.Open=true;Request(t,Sftp.List,".",null);}
        else if(t.Files.Open)PaneCaption(t);
    }
    void BrowseTo(Session t,string path){
        if(t.Files.Busy)return;
        Request(t,Sftp.List,path,null);
    }
    async void PromptCurrent(Session t,string name){
        if(active!=t||!Live(t,t.Epoch))return;
        int epoch=t.Epoch;
        string dir=await PreviewRoot(t,epoch,name,null);
        if(active==t&&Live(t,epoch)&&w.IsEnabled)FilePrompt(w,t,name,dir);
    }
 }
}
