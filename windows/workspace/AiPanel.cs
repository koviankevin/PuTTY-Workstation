using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Workstation {
 internal enum WorkState { Approval, Error, Running, Complete, Idle, Input, Stopped, Unknown }

 internal sealed class AiJob {
    internal Session Tab;
    internal int Epoch;
    internal TmuxRow Row;
    internal PaneSnapshot Frame;
    internal string Agent,Issue;
    internal AgentRecord Record;
    internal readonly TmuxWatch Signals=new TmuxWatch();
    internal string Key {get{return Record!=null?Record.Identity:Row==null?"tab":Row.Key;}}
    internal WorkState State {get{return Issue!=null?WorkState.Unknown:Record!=null?Record.State:Signals.State;}}
    internal string Project {
        get {
            string path=Frame==null?"":(Frame.Directory??"").TrimEnd('/');
            string project=path.Substring(path.LastIndexOf('/')+1);
            if(project=="")project=Row==null?Tab.Target.Name:Row.Name;
            return project;
        }
    }
    internal void Update(TmuxRow row,string agent,PaneSnapshot frame,string error){
        Row=row;Agent=agent;Issue=error;Frame=frame;
        if(frame!=null)Signals.Observe(frame);
    }
 }
 internal partial class Workspace {
    static readonly string[] workLabels={"等待確認","異常","執行中","已完成","閒置","等待回答","已停止","未知"};
    static readonly string[] workColors={"#F5C36F","#FF8985","#66DEB5","#80B8FF","#A3B1C4","#FFA470","#CCB3FF","#8C98AC"};

    static IEnumerable<TmuxRow> AiPanes(Session t,int epoch,byte[] data){
        foreach(string line in Encoding.UTF8.GetString(data).Split('\n')){
            if(line.Length>4096)continue;
            var f=line.TrimEnd('\r').Split(new[]{'|'},12);
            if(f.Length!=12||!Regex.IsMatch(f[0],@"^\$[0-9]{1,10}$")||
               !Regex.IsMatch(f[1],@"^[0-9]{1,12}$")||!Regex.IsMatch(f[2],@"^@[0-9]{1,10}$")||
               !Regex.IsMatch(f[3],@"^%[0-9]{1,10}$")||!Regex.IsMatch(f[4]+f[5]+f[6],@"^[01]{3}$")||
               !Regex.IsMatch(f[7],@"^[0-9]{1,8}$")||
               Regex.IsMatch(line.TrimEnd('\r'),@"[\p{Cc}\p{Cf}]"))continue;
            yield return new TmuxRow{Source=t,Epoch=epoch,Id=f[0].Substring(1),Created=f[1],
                WindowId=f[2].Substring(1),PaneId=f[3].Substring(1),Current=f[4]=="1"&&f[5]=="1",
                Dead=f[6]=="1",Detached=f[7]=="0",Command=f[8],Name=f[9],Hint=f[9]+" "+f[10]+" "+f[11]};
        }
    }
    static string AgentHint(TmuxRow row){
        string byCommand=AgentName(new PaneSnapshot{Command=row.Command});
        if(byCommand!="")return byCommand;
        var hint=Regex.Match(row.Hint,@"(?i)(?<![a-z0-9])(codex|claude)(?![a-z0-9])");
        return !hint.Success?"":hint.Value.ToLowerInvariant()=="codex"?"Codex":"Claude Code";
    }
    static bool SameLogin(Session a,Session b){
        return a==b||(!String.IsNullOrEmpty(a.Target.User)&&a.Target.LoginId==b.Target.LoginId);
    }
    static Session ExistingTab(AiJob job){
        if(!Live(job.Tab,job.Epoch))return null;
        if(job.Record!=null)return null;
        if(job.Row==null)return job.Tab;
        if(job.Row.Detached)return null;
        return ConnectedTabs().Where(t=>SameLogin(t,job.Tab)&&
            t.Target.AttachedTo(job.Row.SessionKey,job.Row.Name))
            .OrderByDescending(t=>t.Target.Attach==job.Key).ThenByDescending(t=>t==job.Tab).FirstOrDefault();
    }
    static bool JumpTab(Session t){
        var dest=windows.FirstOrDefault(v=>!v.closing&&v.tabs.Contains(t));
        if(dest==null||locked||!dest.Select(t))return false;
        if(dest.w.WindowState==WindowState.Minimized)dest.w.WindowState=WindowState.Normal;
        dest.w.Activate();dest.Slot(t).Refocus();return true;
    }
    static async Task<TmuxRow> ResolvePane(TmuxRow row){
        var raw=await Query(row.Source,row.Epoch,Sftp.AiList);
        var target=AiPanes(row.Source,row.Epoch,raw).FirstOrDefault(r=>r.Key==row.Key);
        if(target==null||target.Dead)throw new IOException("工作已結束或窗格已變更，請重新整理。");
        return target;
    }
    static async Task FocusPane(TmuxRow row){
        byte[] response=await Query(row.Source,row.Epoch,Sftp.AiFocus,row.Key);
        if(Encoding.ASCII.GetString(response).Trim()!="OK")
            throw new IOException("無法切換，窗格可能已關閉。請重新整理。");
    }
    sealed class AiHost {
        internal readonly Session Tab;
        internal readonly int Epoch;
        internal List<AiJob> Jobs=new List<AiJob>();
        internal string Note;
        internal AiHost(Session tab){Tab=tab;Epoch=tab.Epoch;}
        internal async Task ReadOfficial(Func<bool> open){
            if(!Live(Tab,Epoch)){Note="連線已變更，請重開工作台";Jobs.Clear();return;}
            if(Tab.Files.Busy){Note="忙碌中，稍後重試";return;}
            try{
                var report=await ReadAgents(Tab,Epoch);
                if(!open())return;
                NotifyAgents(Tab,report);
                Note=report.Note;
                var updated=new List<AiJob>();
                foreach(var record in report.jobs){
                    var job=Jobs.FirstOrDefault(x=>x.Key==record.Identity)??new AiJob{Tab=Tab,Epoch=Epoch};
                    job.Record=record;job.Agent=record.Name;
                    job.Frame=new PaneSnapshot{Directory=record.cwd,Text=record.Details};
                    updated.Add(job);
                }
                Jobs=updated;
            }catch(Exception){
                if(!open())return;
                Note="狀態不可用 · 檢查 Python 與 CLI";Jobs.Clear();
                if(Live(Tab,Epoch))Tab.RecentAgents=new AgentRecord[0];
            }
        }
        internal async Task Read(Func<bool> open){
            if(!Live(Tab,Epoch)){
                Note="連線已變更，請重新開啟工作台";
                foreach(var job in Jobs)job.Update(job.Row,job.Agent,null,Note);
                return;
            }
            if(Tab.Files.Busy){Note="連線忙碌中";return;}
            var seen=new List<AiJob>();
            Note=null;
            try{
                if(Tab.Target.TmuxName==null&&Tab.Target.Attach==null){
                    var frame=await TabFrame(Tab,Epoch);
                    if(!open())return;
                    string agent=AgentName(frame);
                    if(agent!=""){
                        var direct=Jobs.FirstOrDefault(j=>j.Row==null)??new AiJob{Tab=Tab,Epoch=Epoch};
                        direct.Update(null,agent,frame,null);seen.Add(direct);
                    }
                }
                var raw=await Query(Tab,Epoch,Sftp.AiList);
                if(!open())return;
                var rows=AiPanes(Tab,Epoch,raw).ToArray();
                int probes=0;
                foreach(var row in rows.OrderByDescending(r=>AgentHint(r)!="")){
                    if(!open()||!Live(Tab,Epoch))return;
                    var prior=Jobs.FirstOrDefault(j=>j.Key==row.Key);
                    string hint=AgentHint(row);
                    bool justExited=prior!=null&&prior.Row!=null&&!TmuxWatch.Shell(prior.Row.Command)&&TmuxWatch.Shell(row.Command);
                    if(hint==""&&!justExited&&!Regex.IsMatch(row.Command,@"(?i)^(node(?:js)?|bun|[0-9]+\.[0-9]+\.[0-9]+)$"))continue;
                    if(++probes>64){Note="最多預覽 64 個候選窗格";break;}
                    var job=prior??new AiJob{Tab=Tab,Epoch=Epoch};
                    try{
                        var frame=await CaptureTmux(row);
                        if(!open())return;
                        string agent=AgentName(frame);
                        if(agent=="")agent=hint!=""?hint:job.Agent;
                        if(String.IsNullOrEmpty(agent))continue;
                        job.Update(row,agent,frame,row.Dead?"窗格已結束":null);
                    }catch(IOException){
                        if(!open())return;
                        if(hint==""&&prior==null)continue;
                        job.Update(row,hint!=""?hint:job.Agent,null,"無法讀取窗格");
                    }
                    seen.Add(job);
                }
                if(!Live(Tab,Epoch))return;
                Jobs=seen;
            }catch(Exception){
                if(!open())return;
                Note="查詢失敗，請檢查 SSH 連線";
                foreach(var old in Jobs.Where(j=>j.Row!=null)){
                    old.Update(old.Row,old.Agent,null,Note);seen.Add(old);
                }
                Jobs=seen;
            }
        }
    }

    void AiPanel(){AgentPanel(false,null);}
    void AgentPanel(bool pending,string preferred){
        if(closing||locked)return;
        var hosts=ConnectedTabs();
        if(hosts.Length==0){Warn("請先連線到 SSH 主機。");return;}
        if(!Ask("查詢 AI 工作狀態？\n透過 SSH 在以下主機執行內建 Python 3 查詢，讀取 Codex App Server 和 Claude Code 的工作狀態、代號和目錄。每 5 秒更新，不擷取終端畫面。\n\n"+
            String.Join("\n",hosts.Select(t=>t.Target.Endpoint).Distinct())))return;
        ShowAi(hosts,true,pending,preferred);
    }
    void ScreenPanel(Session[] tabsNow){
        if(closing||locked)return;
        tabsNow=tabsNow.Where(t=>Live(t,t.Epoch)).ToArray();
        if(tabsNow.Length==0){Warn("請先連線到 SSH 主機。");return;}
        if(!Ask("開啟 AI 工作台？\n每 5 秒從以下連線讀取終端畫面、tmux 清單與可能的 AI 窗格，在本機推測狀態。可能誤判。關閉面板即停止，另開的通知會繼續。\n\n"+
            String.Join("\n",tabsNow.Select(t=>t.Target.Endpoint).Distinct())))return;
        ShowAi(tabsNow);
    }
    static FrameworkElement JobLine(AiJob j){
        int state=(int)j.State;
        var box=new StackPanel{Margin=new Thickness(11,8,11,8)};
        var row=new DockPanel();
        var lamp=Label("●  "+workLabels[state],workColors[state],12);
        DockPanel.SetDock(lamp,Dock.Right);row.Children.Add(lamp);
        var mark=j.Record==null?null:Linked(j.Tab,j.Key);
        var title=Label(j.Agent,mark==null?"#EFF4FB":accents[mark.Accent],15);title.FontWeight=FontWeights.SemiBold;
        row.Children.Add(title);box.Children.Add(row);
        string source=j.Record!=null?j.Record.ShortId:j.Row==null?"直接連線":j.Row.Name+"   %"+j.Row.PaneId;
        string name=JobTitle(j)+(mark!=null&&mark.Group!=""?"    ·    "+mark.Group:"")+(JobTitle(j)==source?"":"    ·    "+source);
        var project=Label(name,"#9DB4CC",12);project.Margin=new Thickness(0,3,0,0);
        box.Children.Add(project);return box;
    }
    void ShowAi(Session[] tabsNow,bool official=false,bool pending=false,string preferred=null){
        var hosts=tabsNow.Select(t=>new AiHost(t)).ToArray();
        var d=Sheet("AI 工作台",1070,650);d.MinWidth=860;d.MinHeight=430;
        var root=Body(d);
        var top=new DockPanel{Margin=new Thickness(0,0,0,14)};
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var filters=new StackPanel{Orientation=Orientation.Horizontal};
        DockPanel.SetDock(filters,Dock.Right);top.Children.Add(filters);
        var filter=new ComboBox{ItemsSource=new[]{"全部工作","等待確認","異常","Codex","Claude Code","待處理","等待回答","目前目錄"},
            Width=124,Height=34,SelectedIndex=pending?5:0,Margin=new Thickness(0,0,10,0)};
        var pause=PeekAction("暫停更新",delegate{});var reload=PeekAction("重新整理",delegate{});
        var next=PeekAction("下一項  F8",delegate{});
        var screen=PeekAction("窗格模式",delegate{});
        screen.Visibility=Vis(official);
        var launch=PeekAction("啟動並綁定",()=>LaunchJob(d,hosts.Where(h=>Live(h.Tab,h.Epoch)).Select(h=>h.Tab).ToArray()));
        launch.Visibility=Vis(official);filters.Children.Add(launch);
        filters.Children.Add(screen);filters.Children.Add(next);
        filters.Children.Add(filter);filters.Children.Add(pause);filters.Children.Add(reload);
        var heading=Label(official?"AI 工作台":"AI 窗格","#F0F6FC",22);heading.FontWeight=FontWeights.SemiBold;
        heading.Margin=new Thickness(0,0,20,0);top.Children.Add(heading);
        var total=Label("正在讀取連線…","#9AB1CC",13);top.Children.Add(total);

        var bottom=new DockPanel{Margin=new Thickness(0,12,0,0)};
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var done=PeekAction("關閉",()=>d.Close());
        DockPanel.SetDock(done,Dock.Right);bottom.Children.Add(done);
        var history=PeekAction("工作歷史",delegate{});history.Visibility=Vis(official);
        DockPanel.SetDock(history,Dock.Right);bottom.Children.Add(history);
        string hint=official?"官方狀態    ·    F8 選下一項待處理工作    ·    雙擊可切至已綁定的工作":"狀態依畫面推測    ·    雙擊或按 Enter 切換工作";
        var note=Label(hint,"#99B0C8",12);bottom.Children.Add(note);

        var list=new ListBox{Width=278,Background=ColorOf("#101823"),BorderThickness=new Thickness(0),
            ItemContainerStyle=PreviewItemStyle(),Margin=new Thickness(0,0,18,0)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        DockPanel.SetDock(list,Dock.Left);root.Children.Add(list);
        var detail=new DockPanel{Margin=new Thickness(0,0,6,0)};root.Children.Add(detail);
        var header=new DockPanel();DockPanel.SetDock(header,Dock.Top);detail.Children.Add(header);
        var light=Label("","#66DEB5",13);DockPanel.SetDock(light,Dock.Right);header.Children.Add(light);
        var title=Label("工作預覽","#E9F2FA",18);title.FontWeight=FontWeights.SemiBold;header.Children.Add(title);
        var path=Label("","#9FB8D4",13);path.Margin=new Thickness(0,6,0,12);
        DockPanel.SetDock(path,Dock.Top);detail.Children.Add(path);
        var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);detail.Children.Add(actions);
        var preview=PeekAction("預覽檔案",delegate{});var bell=PeekAction("開啟通知",delegate{});
        var pin=PeekAction("還原時接回",delegate{});var go=Link("切到工作",delegate{},true);
        go.Padding=new Thickness(14,6,14,6);
        var diff=PeekAction("Git Diff",delegate{});
        var reportButton=PeekAction("完成報告",delegate{});reportButton.Visibility=Vis(official);
        var bind=PeekAction("綁定與名稱",delegate{});var summary=PeekAction("摘要",delegate{});
        bind.Visibility=summary.Visibility=Vis(official);
        foreach(var b in new[]{preview,diff,summary,reportButton,bind,bell,pin,go})actions.Children.Add(b);
        var output=ReadOnlyText();detail.Children.Add(output);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        AiJob selected=null;bool closed=false,loading=false,paused=false,rebuilding=false,moving=false;
        Func<bool> open=()=>!closed&&!locked&&d.IsVisible&&d.IsEnabled;
        Func<AiJob,bool> usable=j=>j!=null&&Live(j.Tab,j.Epoch)&&j.Frame!=null&&j.Issue==null;
        Action buttons=delegate{
            var j=selected;bool valid=usable(j);
            actions.IsEnabled=valid&&!moving;
            pin.Visibility=Vis(j!=null&&j.Row!=null);
            pin.Content=valid&&j.Row!=null&&(j.Tab.ResumeKey??j.Tab.Target.Attach)==j.Key?"取消指定":"還原時接回";
            bell.Content=valid&&JobWatch(j)!=null?"停止通知":"開啟通知";
            var mapping=valid&&official?Linked(j.Tab,j.Key):null;
            go.Content=official?(mapping!=null&&(mapping.Direct!=null||mapping.Pane!="")?"切到工作":"尋找窗格"):valid&&ExistingTab(j)==null?"在新分頁接回":"切到工作";
            go.IsEnabled=reportButton.IsEnabled=launch.IsEnabled=bind.IsEnabled=summary.IsEnabled=!loading;
        };
        Action<AiJob> show=j=>{
            bool switched=j!=selected;selected=j;buttons();
            if(j==null){
                output.Clear();title.Text="工作預覽";light.Text="";
                path.Text=loading?"讀取中…":filter.SelectedIndex!=0?"沒有符合篩選的工作。":official?"未取得工作。檢查遠端 CLI，或選「窗格模式」查看終端。":"沒有符合的工作。可從站台進階設定啟動 Codex 或 Claude Code。";
                return;
            }
            int state=(int)j.State;
            title.Text=j.Agent+"    ·    "+JobTitle(j)+(official?"":"    ·    畫面推測");
            light.Text="●  "+workLabels[state];light.Foreground=ColorOf(workColors[state]);
            path.Text=j.Tab.Target.Endpoint+(j.Row==null?"":"    ·    "+j.Row.Name+"   @"+j.Row.WindowId+"   %"+j.Row.PaneId)+
                (j.Frame==null||String.IsNullOrEmpty(j.Frame.Directory)?"":"    ·    "+j.Frame.Directory);
            path.ToolTip=path.Text;
            string body=j.Issue??j.Frame.Text;
            if(official&&j.Record!=null&&LinkHint(j)!="")body+="\r\n\r\n"+LinkHint(j);
            if(switched||output.Text!=body){
                output.Text=body;output.ScrollToEnd();
            }
        };
        Action render=delegate{
            rebuilding=true;
            var before=selected;bool focus=list.IsKeyboardFocusWithin;
            list.Items.Clear();
            var jobs=new List<AiJob>();
            foreach(var host in hosts)foreach(var j in host.Jobs){
                if((j.Row!=null||j.Record!=null)&&jobs.Any(old=>old.Key==j.Key&&SameLogin(old.Tab,j.Tab)))continue;
                jobs.Add(j);
            }
            int awaiting=jobs.Count(j=>NeedsAction(j.State));next.IsEnabled=awaiting>0;
            total.Text=jobs.Count+" 個工作    ·    "+awaiting+" 個待處理";
            total.Foreground=ColorOf(awaiting>0?"#F5C36F":"#9AB1CC");
            var visible=jobs.Where(j=>filter.SelectedIndex==0||
                (filter.SelectedIndex==1&&j.State==WorkState.Approval)||
                (filter.SelectedIndex==2&&j.State==WorkState.Error)||
                (filter.SelectedIndex==3&&j.Agent=="Codex")||
                (filter.SelectedIndex==4&&j.Agent=="Claude Code")||
                (filter.SelectedIndex==5&&NeedsAction(j.State))||
                (filter.SelectedIndex==6&&j.State==WorkState.Input)||
                (filter.SelectedIndex==7&&active!=null&&SameLogin(active,j.Tab)&&j.Frame!=null&&
                    FilePick.Absolute(j.Frame.Directory)&&j.Frame.Directory.TrimEnd('/')==ProjectRoot(active).TrimEnd('/'))).ToList();
            ListBoxItem choice=null,first=null;
            foreach(var host in hosts){
                var group=visible.Where(j=>j.Tab==host.Tab).OrderByDescending(j=>NeedsAction(j.State)).ThenBy(j=>j.State).ThenBy(j=>j.Project).ToArray();
                if(group.Length==0&&host.Note==null)continue;
                var name=Label(Tag(host.Tab.Target),"#A6BED8",13);name.FontWeight=FontWeights.SemiBold;
                name.Margin=new Thickness(10,12,8,5);
                list.Items.Add(new ListBoxItem{Content=name,IsEnabled=false,ToolTip=host.Tab.Target.Endpoint});
                if(host.Note!=null){
                    var warning=Label(host.Note,"#FFAE90",12);warning.Margin=new Thickness(10,4,5,6);
                    list.Items.Add(new ListBoxItem{Content=warning,IsEnabled=false});
                }
                foreach(var job in group){
                    var item=new ListBoxItem{Content=JobLine(job),Tag=job,ToolTip=host.Tab.Target.Endpoint};
                    list.Items.Add(item);
                    if(first==null||(job.State==WorkState.Approval&&((AiJob)first.Tag).State!=WorkState.Approval))first=item;
                    if(job==before||(preferred!=null&&job.Key==preferred))choice=item;
                }
            }
            if(preferred!=null&&choice==null&&before==null){
                note.Text="找不到選取的工作，請重新選擇。";
            }else choice=choice??first;
            if(!loading)preferred=null;
            list.SelectedItem=choice;rebuilding=false;
            show(choice==null?null:(AiJob)choice.Tag);
            if(choice!=null){list.ScrollIntoView(choice);if(focus)choice.Focus();}
        };
        Action refresh=async delegate{
            if(!open()||moving||loading)return;
            loading=true;reload.IsEnabled=false;buttons();
            try{
                await Task.WhenAll(hosts.Select(h=>official?h.ReadOfficial(open):h.Read(open)));
                if(!open())return;
                note.Text=DateTime.Now.ToString("HH:mm:ss")+" 更新    ·    "+hint;
            }catch(Exception){note.Text="讀取未完成，請重新整理。";}
            finally{
                loading=false;reload.IsEnabled=true;
                if(open())render();
            }
        };
        list.SelectionChanged+=delegate{
            if(rebuilding)return;
            var item=list.SelectedItem as ListBoxItem;show(item==null?null:item.Tag as AiJob);
        };
        filter.SelectionChanged+=delegate{render();};
        history.Click+=delegate{
            var t=selected==null?hosts.Select(h=>h.Tab).FirstOrDefault():selected.Tab;
            if(t!=null&&Live(t,t.Epoch))HistoryPanel(d,t);
        };
        reportButton.Click+=delegate{
            var j=selected;if(usable(j)&&j.Record!=null)Activity(d,j.Tab,j.Epoch,j.Record.tool,j.Record.key,j.Record.cwd);
        };
        bind.Click+=delegate{var j=selected;if(!usable(j))return;EditLink(d,j);if(open())render();};
        summary.Click+=delegate{
            var j=selected;
            if(!usable(j)||MessageBox.Show(d,"讀取此工作的最近活動類型和耗時？僅顯示摘要，不顯示對話或指令內容。",
                "工作摘要",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(usable(j)&&open())Summary(d,j);
        };
        pause.Click+=delegate{paused=!paused;pause.Content=paused?"繼續更新":"暫停更新";if(!paused)refresh();};
        reload.Click+=delegate{refresh();};
        Action advance=delegate{
            if(!next.IsEnabled||moving)return;
            var current=selected;filter.SelectedIndex=5;
            var items=list.Items.Cast<ListBoxItem>().Where(x=>x.Tag is AiJob).ToList();
            if(items.Count==0)return;
            var item=items[(items.FindIndex(x=>x.Tag==current)+1)%items.Count];
            list.SelectedItem=item;list.ScrollIntoView(item);item.Focus();
        };
        next.Click+=delegate{advance();};
        screen.Click+=delegate{d.Close();ScreenPanel(hosts.Where(h=>Live(h.Tab,h.Epoch)).Select(h=>h.Tab).ToArray());};
        diff.Click+=delegate{var j=selected;if(usable(j))Changes(d,j.Tab,j.Frame.Directory);};
        preview.Click+=delegate{
            var j=selected;if(!usable(j))return;
            string suggestion=official?(FilePick.Absolute(j.Frame.Directory)?j.Frame.Directory.TrimEnd('/')+"/":""):output.SelectedText.Trim();
            FilePrompt(d,j.Tab,suggestion,j.Frame.Directory);
        };
        bell.Click+=delegate{
            var j=selected;if(!usable(j))return;
            if(JobWatch(j)==null&&MessageBox.Show(d,
                official?"每 5 秒查詢此站台的官方工作狀態，僅通知選取工作的變化。關閉面板後繼續，斷線時停止。":"每 5 秒讀取這項工作的畫面，關閉面板後繼續通知，斷線時停止。通知只含狀態和工作識別資訊。","開啟通知",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(usable(j)){Monitor(j);buttons();}
        };
        pin.Click+=delegate{
            var j=selected;if(!usable(j)||j.Row==null)return;
            Pin(j.Row);Remember(false);buttons();
            note.Text="已更新此分頁的還原目標，每個分頁可指定一個窗格。";
        };
        Action activate=async delegate{
            var j=selected;
            if(!usable(j)||loading||moving||!open())return;
            moving=true;list.IsEnabled=filters.IsEnabled=false;buttons();
            try{
                if(official){
                    var target=await BoundJob(j);
                    if(!open()||!usable(j))return;
                    if(target==null){d.Close();ScreenPanel(new[]{j.Tab});return;}
                    j=target;
                }else if(j.Row!=null){
                    var current=await ResolvePane(j.Row);
                    if(!open()||!usable(j))return;
                    j.Row=current;
                }
                var existing=ExistingTab(j);
                if(existing==null){
                    var site=j.Row.Destination();
                    if(MessageBox.Show(d,"重新登入 "+site.Endpoint+" 並接回 "+j.Row.Name+" 的 %"+j.Row.PaneId+
                        " 窗格？這會選取該工作階段的視窗與窗格。","接回工作",MessageBoxButton.YesNo,MessageBoxImage.Question,
                        MessageBoxResult.No)!=MessageBoxResult.Yes||!open()||!usable(j))return;
                    d.Close();Open(site);return;
                }
                if(j.Row!=null){
                    if(!j.Row.Current&&MessageBox.Show(d,"在 "+j.Tab.Target.Endpoint+" 選取 tmux 窗格 %"+j.Row.PaneId+
                        "？共用這個工作階段的其他用戶端也會看到切換。","切到工作",MessageBoxButton.YesNo,
                        MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    if(!open()||!usable(j))return;
                    if(!j.Row.Current)await FocusPane(j.Row);
                }
                if(!open()||!usable(j))return;
                if(ExistingTab(j)!=existing)throw new IOException("連線已變更，請重新整理。");
                d.Close();if(!JumpTab(existing))Warn("分頁已變更，請重新開啟 AI 工作台。");
            }catch(Exception ex){if(closed)Warn(ex.Message);else note.Text=ex.Message;}
            finally{moving=false;list.IsEnabled=filters.IsEnabled=true;if(!closed)buttons();}
        };
        go.Click+=delegate{activate();};
        list.MouseDoubleClick+=delegate(object sender,MouseButtonEventArgs e){
            var item=ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(item!=null&&item.Tag==selected)activate();
        };
        d.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.Enter&&!filter.IsKeyboardFocusWithin&&!output.IsKeyboardFocusWithin&&
                !(Keyboard.FocusedElement is Button)){e.Handled=true;activate();}
            if(e.Key==Key.F8){e.Handled=true;advance();}
            if(e.Key==Key.F5){e.Handled=true;refresh();}
        };
        timer.Tick+=delegate{
            if(!paused&&!filter.IsDropDownOpen&&output.SelectionLength==0&&d.OwnedWindows.Count==0)refresh();
        };
        d.ContentRendered+=delegate{refresh();timer.Start();};
        d.Closed+=delegate{
            closed=true;timer.Stop();output.Clear();list.Items.Clear();selected=null;
            foreach(var h in hosts)h.Jobs.Clear();
        };
        buttons();d.ShowDialog();
    }
 }
}
