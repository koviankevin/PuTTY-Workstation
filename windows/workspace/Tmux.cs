using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Workstation {
 internal sealed class TmuxRow {
    internal Session Source;
    internal int Epoch;
    internal string Id,Created,Name,Count;
    internal string WindowId,PaneId,Command,Hint;
    internal bool Current,Dead,Detached;
    internal string SessionKey {get{return Id+"."+Created;}}
    internal string Key {get{return PaneId==null?SessionKey:SessionKey+"."+WindowId+"."+PaneId;}}
    internal Site Destination(){
        var site=Source.Target.Copy();site.Attach=Key;site.Launch=1;
        site.Check();return site;
    }
 }
 internal sealed class PaneSnapshot {
    internal string Pane,Command,Directory,Text;
 }
 internal sealed class TmuxWatch {
    internal TmuxRow Row;
    internal DateTime Due;
    internal string AgentKey;
    internal int Failures;
    string pane,lastState,lastCommand;
    int previousHash,unchanged;
    bool changed;
    internal WorkState State=WorkState.Idle;
    internal static bool Shell(string command){
        return Regex.IsMatch(command??"", @"^(?:bash|zsh|fish|dash|ksh|sh|tcsh)$");
    }
    // Only transitions are reported. Retain no pane contents between polls.
    internal string Observe(PaneSnapshot frame){
        string text=frame.Text.TrimEnd();
        if(text.Length>1700)text=text.Substring(text.Length-1700);
        var tail=String.Join("\n",text.Split('\n').Reverse().Take(9).Reverse());
        string recent=String.Join("\n",tail.Split('\n').Reverse().Take(5).Reverse());
        string state=Regex.IsMatch(tail,@"(?i)would you like to (run|proceed|allow|make)|do you want to (proceed|allow|run|make|create|edit|write|apply|continue)|yes,? and don.t ask|enter to (confirm|select)|requires approval|是否允許|是否要繼續|等待確認|確認執行|\[[yY]/[nN]\]")?"ask":
            Regex.IsMatch(tail,@"(?i)esc to (interrupt|cancel|stop)|ctrl\+c to interrupt|正在執行|正在思考|working\s*[\(…]|thinking…")?"busy":
            Regex.IsMatch(recent,@"(?im)^\s*(?:[●■✕×!]\s*)?(?:(?:API |stream |connection |fatal )?error\s*[:：]|fatal:|connection (lost|failed)|authentication failed|rate limit exceeded|工作失敗|連線中斷|錯誤[:：])")?"error":
            Regex.IsMatch(tail,@"(?m)^\s*[›❯>]\s*")?"prompt":"other";
        WorkState previous=State;
        State=state=="ask"?WorkState.Approval:state=="busy"?WorkState.Running:
            state=="error"?WorkState.Error:WorkState.Idle;
        string result=null;
        int hash=text.GetHashCode();
        if(lastState==null||pane!=frame.Pane){changed=false;unchanged=0;}
        else{
            if(hash!=previousHash){unchanged=0;changed=true;}else unchanged++;
            bool shell=Shell(frame.Command);
            if(state=="ask"&&lastState!="ask")result="可能需要確認";
            else if(state=="error"&&lastState!="error")result="工作可能出現異常";
            else if(state!="error"&&state!="ask"&&state!="busy"&&
                    ((lastState=="busy"&&state=="prompt")||
                    (shell&&!String.IsNullOrEmpty(lastCommand)&&!Shell(lastCommand)))){
                State=WorkState.Complete;result="工作可能已完成";
            }else if(State==WorkState.Idle&&previous==WorkState.Complete&&hash==previousHash)
                State=WorkState.Complete;
            else if(state=="prompt"&&changed&&unchanged==2)result="可能正在等你輸入";
            else if(state=="other"&&changed&&unchanged==4)result="畫面已停止更新";
            if(result!=null)changed=false;
            if(State==WorkState.Idle&&changed&&unchanged<2&&state=="other")State=WorkState.Running;
        }
        pane=frame.Pane;lastCommand=frame.Command;lastState=state;previousHash=hash;
        return result;
    }
 }
 internal partial class Workspace {
    static bool Live(Session t,int epoch){
        return !locked&&windows.Any(v=>!v.closing&&v.tabs.Contains(t))&&
            epoch==t.Epoch&&!t.Retrying&&!t.Engine.HasExited;
    }
    static Session[] ConnectedTabs(){
        return windows.Where(v=>!v.closing).SelectMany(v=>v.tabs)
            .Where(t=>t.Docked&&!t.Retrying&&!t.Engine.HasExited).Distinct().ToArray();
    }
    static async Task<byte[]> Query(Session t,int epoch,int op,string path="."){
        if(!Live(t,epoch))throw new IOException("連線已變更，請重新整理。");
        if(t.Files.Busy)throw new IOException("此分頁忙碌中，請稍後重試。");
        t.Files.Busy=true;
        try{
            byte[] bytes=await Task.Run(()=>Sftp.Operation(t.Engine,op,path));
            if(!Live(t,epoch))throw new IOException("連線已變更，請重新整理。");
            return bytes;
        }finally{t.Files.Busy=false;}
    }
    static async Task<List<TmuxRow>> ListTmux(Session t,int epoch){
        var rows=new List<TmuxRow>();
        foreach(string line in SafeLines(await Query(t,epoch,Sftp.Sessions))){
            var m=Regex.Match(line,@"^\$([0-9]{1,10})\|([0-9]{1,5})\|([0-9]{1,12})\|(.+)$");
            if(m.Success)rows.Add(new TmuxRow{Source=t,Epoch=epoch,Id=m.Groups[1].Value,
                Count=m.Groups[2].Value,Created=m.Groups[3].Value,Name=m.Groups[4].Value});
        }
        return rows;
    }
    static PaneSnapshot ParseFrame(TmuxRow row,byte[] data){
        var raw=Encoding.UTF8.GetString(data);
        int at=raw.IndexOf('\n');
        if(at<=0)throw new IOException("工作階段已結束或沒有可用的窗格。");
        var f=raw.Substring(0,at).TrimEnd('\r').Split(new[]{'|'},5);
        if(f.Length!=5||f[0]!="$"+row.Id||f[1]!=row.Created||!Regex.IsMatch(f[2],@"^%[0-9]{1,10}$")||
           Regex.IsMatch(f[3]+f[4],@"[\p{Cc}\p{Cf}]"))throw new IOException("工作階段已變更，請重新整理。");
        if(row.PaneId!=null&&f[2]!="%"+row.PaneId)throw new IOException("窗格已變更。");
        return new PaneSnapshot{Pane=f[2],Command=f[3],Directory=f[4],
            Text=CleanText(raw.Substring(at+1)).TrimEnd()};
    }
    static string CleanText(string s){
        return Regex.Replace(s,@"(?![\r\n\t])[\p{Cc}\p{Cf}]","");
    }
    static async Task<PaneSnapshot> CaptureTmux(TmuxRow row){
        if(row.PaneId!=null)return ParseFrame(row,await Query(row.Source,row.Epoch,Sftp.AiCapture,row.Key));
        return ParseFrame(row,await Query(row.Source,row.Epoch,14,row.Id));
    }
    static void Pin(TmuxRow row){
        row.Source.ResumeKey=(row.Source.ResumeKey??row.Source.Target.Attach)==row.Key?"":row.Key;
        savedClosing=false;
    }
    static TmuxWatch Watching(Session t,TmuxRow row){
        return t.Watches.FirstOrDefault(x=>x.AgentKey==null&&(row==null?x.Row==null:x.Row!=null&&x.Row.Key==row.Key));
    }
    static void ToggleWatch(Session t,TmuxRow row,PaneSnapshot initial){
        var old=Watching(t,row);
        if(old!=null){t.Watches.Remove(old);return;}
        var watch=new TmuxWatch{Row=row,Due=DateTime.UtcNow.AddSeconds(5)};
        if(initial!=null)watch.Observe(initial);
        t.Watches.Add(watch);
    }
    static string AgentName(PaneSnapshot frame){
        string cmd=frame.Command??"";
        if(Regex.IsMatch(cmd,@"(?i)^claude(?:-code)?$"))return "Claude Code";
        if(Regex.IsMatch(cmd,@"(?i)^codex(?:-linux)?$"))return "Codex";
        string text=frame.Text??"";
        int c=text.LastIndexOf("Claude Code",StringComparison.OrdinalIgnoreCase);
        int o=text.LastIndexOf("OpenAI Codex",StringComparison.OrdinalIgnoreCase);
        return c>o?"Claude Code":o>=0?"Codex":"";
    }
    static async Task<PaneSnapshot> TabFrame(Session t,int epoch){
        var bytes=await Query(t,epoch,Sftp.Screen);
        return new PaneSnapshot{Pane="tab",Command=t.Target.Launch==3?"codex":t.Target.Launch==6?"claude":"",
            Directory=null,Text=CleanText(Encoding.Unicode.GetString(bytes)).TrimEnd()};
    }
    async void WatchTick(Session t){
        if(locked||t.Retrying||t.Files.Busy||!t.Docked||t.Watches.Count==0)return;
        var now=DateTime.UtcNow;
        var watch=t.Watches.Where(v=>v.Due<=now).OrderBy(v=>v.Due).FirstOrDefault();
        if(watch==null)return;
        int epoch=t.Epoch;
        watch.Due=now.AddSeconds(5);
        try{
            if(watch.AgentKey!=null){
                AgentReport report=null;
                try{report=await ReadAgents(t,epoch);}catch(Exception){}
                if(Live(t,epoch))NotifyAgents(t,report);
                return;
            }
            var row=watch.Row;
            var frame=row!=null?await CaptureTmux(row):await TabFrame(t,epoch);
            if(!Live(t,epoch)||!t.Watches.Contains(watch))return;
            watch.Failures=0;
            string result=watch.Observe(frame);
            if(result!=null){
                string label=t.Target.Name+(row==null?"":"    ·    tmux $"+row.Id+
                    (row.PaneId==null?"":" / %"+row.PaneId));
                string agent=AgentName(frame);
                Notify(result,agent==""?label:label+"    ·    "+agent,t);
            }
        }catch(Exception){
            if(!Live(t,epoch)||!t.Watches.Contains(watch))return;
            if(++watch.Failures>=3){
                t.Watches.Remove(watch);
                Notify("已停止監看，無法讀取工作階段",t.Target.Name,t);
            }
        }
    }
    void WatchCurrent(Session t){
        if(t==null||locked||!tabs.Contains(t))return;
        if(Watching(t,null)==null&&!Ask("監看 "+t.Target.Endpoint+" 目前的終端？\n每 5 秒在本機判讀畫面，推測 Codex 或 Claude Code 是否完成或需要確認。可能誤判。通知不含輸出，斷線即停止。"))return;
        ToggleWatch(t,null,null);
    }
    void TmuxPanel(){
        if(closing||locked)return;
        var hosts=ConnectedTabs();
        if(hosts.Length==0){Warn("請先連線到 SSH 主機。");return;}
        if(!Ask("透過以下已開啟的連線列出 tmux 工作階段？\n點選工作階段才會讀取畫面，不變更遠端操作。\n\n"+
            String.Join("\n",hosts.Select(t=>t.Target.Endpoint).Distinct())))return;
        ShowTmux(hosts);
    }
    void ShowTmux(Session[] hosts){
        var d=Sheet("tmux 工作台",1010,650);
        var root=Body(d);var foot=Footer(root);
        var heading=Label("tmux 工作台","#F2F6FC",21);
        DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        var status=Info("選取左邊的工作階段，預覽作用中窗格。");
        DockPanel.SetDock(status,Dock.Top);root.Children.Add(status);
        var left=new StackPanel{Margin=new Thickness(0,0,10,0)};
        var nav=Scroll(left);nav.Width=268;DockPanel.SetDock(nav,Dock.Left);root.Children.Add(nav);
        var right=new DockPanel();root.Children.Add(right);
        var caption=Label("窗格預覽","#74E4C7",15);
        caption.Margin=new Thickness(0,0,0,10);
        DockPanel.SetDock(caption,Dock.Top);right.Children.Add(caption);
        var output=ReadOnlyText();right.Children.Add(output);
        TmuxRow selected=null;PaneSnapshot displayed=null;
        var action=new WrapPanel();DockPanel.SetDock(action,Dock.Bottom);
        right.Children.Insert(1,action);
        var pin=Link("還原時接回",delegate{});
        var watch=Link("開啟通知",delegate{});
        var image=Link("預覽檔案",delegate{});
        var attach=Link("在新分頁接回",delegate{},true);
        var update=Link("更新畫面",delegate{});
        foreach(var b in new[]{update,image,pin,watch,attach}){
            b.Padding=new Thickness(11,9,11,9);action.Children.Add(b);
        }
        Action state=delegate{
            bool valid=selected!=null&&Live(selected.Source,selected.Epoch);
            action.IsEnabled=valid;
            image.IsEnabled=watch.IsEnabled=valid&&displayed!=null;
            pin.Content=valid&&(selected.Source.ResumeKey??selected.Source.Target.Attach)==selected.Key?"取消指定":"還原時接回";
            watch.Content=valid&&Watching(selected.Source,selected)!=null?"停止通知":"開啟通知";
        };
        int generation=0;
        Action<TmuxRow> preview=async row=>{
            if(row==null||locked)return;
            int ticket=++generation;
            selected=row;displayed=null;state();
            caption.Text=row.Source.Target.Name+"   /   "+row.Name+"   ·   $"+row.Id;
            status.Text=row.Source.Target.Endpoint+"    ·    讀取窗格…";output.Clear();
            try{
                var snap=await CaptureTmux(row);
                if(ticket!=generation||!d.IsVisible||locked)return;
                displayed=snap;output.Text=snap.Text;output.ScrollToEnd();
                status.Text=row.Source.Target.Endpoint+"    ·    "+snap.Pane+"    ·    "+snap.Command+"    ·    "+snap.Directory;
            }catch(Exception ex){if(ticket==generation)status.Text=ex.Message;}
            if(ticket==generation)state();
        };
        update.Click+=delegate{preview(selected);};
        image.Click+=delegate{
            if(displayed!=null&&Live(selected.Source,selected.Epoch))FilePrompt(d,selected.Source,output.SelectedText.Trim(),displayed.Directory);
        };
        pin.Click+=delegate{
            if(selected==null||!Live(selected.Source,selected.Epoch))return;
            Pin(selected);state();
            status.Text="工作區已調整，請按「儲存工作區」或關閉視窗保存。";
        };
        watch.Click+=delegate{
            if(selected==null||!Live(selected.Source,selected.Epoch))return;
            var t=selected.Source;
            if(Watching(t,selected)==null&&MessageBox.Show(d,
               "每 5 秒透過 SSH 預覽這個工作階段的作用中窗格，推測 Codex、Claude Code 或指令的狀態。可能誤判。\n通知不含終端內容，關閉面板後繼續，斷線即停止。","開啟通知",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(!Live(t,selected.Epoch))return;
            ToggleWatch(t,selected,displayed);state();
        };
        attach.Click+=delegate{
            if(selected==null||!Live(selected.Source,selected.Epoch))return;
            var site=selected.Destination();
            if(MessageBox.Show(d,"重新登入 "+site.Endpoint+" 並在新分頁接回 "+selected.Name+"？","接回 tmux",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes||!Live(selected.Source,selected.Epoch))return;
            d.Close();try{Open(site);}catch(Exception ex){Warn(ex.Message);}
        };
        var reload=Link("重新整理",delegate{});
        Action load=async delegate{
            if(locked||!d.IsVisible||!reload.IsEnabled)return;
            generation++;selected=null;displayed=null;output.Clear();state();
            left.Children.Clear();caption.Text="窗格預覽";reload.IsEnabled=false;
            status.Text="選取工作階段預覽畫面，並可選取檔名開啟預覽。";
            var jobs=hosts.Select(async t=>{
                var group=new StackPanel();left.Children.Add(group);
                var label=Label(Tag(t.Target),"#E5EDF8",15);
                label.Margin=new Thickness(0,9,0,0);group.Children.Add(label);
                group.Children.Add(Info(t.Target.Endpoint));
                var message=Info("查詢中…");group.Children.Add(message);
                try{
                    var rows=await ListTmux(t,t.Epoch);
                    if(!d.IsVisible||locked)return;
                    if(rows.Count==0){message.Text="無工作階段或未安裝 tmux";return;}
                    group.Children.Remove(message);
                    foreach(var row in rows){
                        var button=Link("",()=>preview(row));button.Tag=row;
                        button.Content=Label(row.Name+"    ·    "+row.Count+" 個視窗","#DEEAF9",14);
                        button.ToolTip=row.Name+"   $"+row.Id;button.HorizontalContentAlignment=HorizontalAlignment.Left;
                        group.Children.Add(button);
                    }
                }catch(Exception ex){message.Text=ex.Message;}
            }).ToArray();
            await Task.WhenAll(jobs);reload.IsEnabled=true;
        };
        reload.Click+=delegate{load();};
        foot.Children.Add(reload);
        foot.Children.Add(Link("儲存工作區",()=>{if(!locked){Remember(false);status.Text="已要求儲存所有視窗與分頁。";}}));
        foot.Children.Add(Link("停止所有通知",()=>{foreach(var t in hosts)t.Watches.Clear();state();status.Text="已停止這些分頁的狀態和畫面監看。";}));
        foot.Children.Add(Link("關閉",()=>d.Close()));
        d.ContentRendered+=delegate{load();};
        d.Closed+=delegate{generation++;output.Clear();displayed=null;};
        state();d.ShowDialog();
    }
 }
}
