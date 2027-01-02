using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
namespace Workstation {
 internal partial class Workspace {

    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int WindowStyle(IntPtr h,int field);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")] static extern int ApplyStyle(IntPtr h,int field,int value);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint color,byte alpha,uint flags);
    int currentFade=100;
    void SetFade(int value){
        if(currentFade==value||!w.IsLoaded)return;
        var h=new WindowInteropHelper(w).Handle;
        if(value!=100)ApplyStyle(h,-20,WindowStyle(h,-20)|0x80000);
        SetLayeredWindowAttributes(h,0,(byte)(value*255/100),2);
        if(value==100)ApplyStyle(h,-20,WindowStyle(h,-20)&~0x80000);
        currentFade=value;
    }
    const int ManagementCommand=0x6A00;
    [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr hwnd,bool revert);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu,uint flags,UIntPtr id,string text);
    static void InitSystemMenu(IntPtr hwnd){
        var system=GetSystemMenu(hwnd,false);
        if(system==IntPtr.Zero)return;
        AppendMenu(system,0x800,UIntPtr.Zero,null);
        AppendMenu(system,0,new UIntPtr(ManagementCommand),"工作台選單");
        AppendMenu(system,0,new UIntPtr(0x6A20),"切換遠端按鍵優先");
    }
    ContextMenu popup;
    void ShowPopup(ContextMenu menu,Session t){
        if(popup!=null)popup.IsOpen=false;
        popup=menu;
        menu.PlacementTarget=w;
        menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Relative;
        menu.HorizontalOffset=10;menu.VerticalOffset=8;
        menu.Closed+=delegate{
            if(popup==menu)popup=null;
            w.Dispatcher.BeginInvoke(new Action(delegate{
                if(popup==null&&!locked&&w.IsActive&&active==t&&tabs.Contains(t)&&!closing)Slot(t).Refocus();
            }),System.Windows.Threading.DispatcherPriority.Background);
        };
        menu.IsOpen=true;
    }
    DateTime lastWake;
    void Wake(){
        if(DateTime.UtcNow-lastWake<TimeSpan.FromSeconds(5))return;
        lastWake=DateTime.UtcNow;
        ScheduleRefit();
        foreach(var t in tabs)if(t.Target.Retry&&t.Docked)Terminal.Control(t,4,0);
    }
    void SwitchInput(Session t,bool keys){
        if(locked||closing||active!=t||!t.Docked)return;
        bool on=!(keys?t.RemotePriority:t.LocalMouse);
        if(!Terminal.Control(t,keys?1:2,on?1:0))return;
        if(keys)t.RemotePriority=on;else t.LocalMouse=on;
        UpdateTitle();Slot(t).Refocus();
    }
    static MenuItem GroupMenu(ContextMenu menu,string name){
        var group=new MenuItem{Header=name};menu.Items.Add(group);return group;
    }
    void QuickMenu(){
        if(locked||closing)return;
        var t=active;
        if(t==null){Btn("More").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(Blocked(t))return;
        Func<int,string> hint=key=>t.RemotePriority?"":Hint(t.Target,key);
        var menu=new ContextMenu();
        Menu(menu,"新增連線"+hint('T'),()=>Edit(null));
        var views=GroupMenu(menu,"分頁與視窗");
        Menu(views,"所有分頁"+hint(1),ChooseTab);
        Menu(views,"複製連線到新分頁",()=>DuplicateTab(t));
        if(t.Retrying&&RetryCount(t)>0){
            Menu(views,"立即重試   ·   第 "+RetryCount(t)+" 次",()=>Terminal.Control(t,14,0));
            if(!t.RetryPaused)Menu(views,"暫停自動重連",()=>Terminal.Control(t,14,1));
        }else if(!t.Target.NativeConfig)Menu(views,"重新連線…",()=>Reconnect(t));
        if(recentClosed.Count>0)Menu(views,"重開剛關閉的分頁…",Reopen);
        Menu(views,(RailOpen?"收起管理介面":"顯示分頁和連線欄")+hint('B'),ToggleRail);
        Menu(views,Split&&!stacked?"取消左右分割":"左右分割",()=>Divide(false));
        Menu(views,Split&&stacked?"取消上下分割":"上下分割",()=>Divide(true));
        Menu(views,"新增視窗"+hint('N'),()=>OpenWindow());
        Menu(views,"移至新視窗"+hint('D'),()=>Detach(t));
        Menu(views,"專案工作區…",()=>Projects(w));
        Menu(views,"儲存目前工作區",()=>RememberNow(false));
        if(File.Exists(db.LayoutPath))Menu(views,"還原上次工作區…",Restore);
        Menu(views,"關閉分頁"+hint('W'),()=>RequestClose(t));
        Menu(menu,(t.Files.Open?"收起 SFTP":"檔案管理")+hint('E'),()=>{if(t==active)ToggleFiles(!t.Files.Open);});
        var tools=GroupMenu(menu,"工具");
        Menu(tools,"快速搜尋"+hint(32),QuickJump);
        var folders=new MenuItem{Header="工作目錄"};tools.Items.Add(folders);PaneMenu(folders,t);
        Menu(tools,"連線診斷…",()=>ConnectionInfo(t));
        Menu(tools,"預覽檔案…    Ctrl+點擊",()=>PromptCurrent(t,""));
        Menu(tools,"遠端環境健康檢查…",()=>Health(t));
        FillTools(tools,t,false);
        var prefs=GroupMenu(menu,"設定");
        Menu(prefs,(t.RemotePriority?"切回本機快捷鍵":"遠端按鍵優先")+(CustomF12(t.Target)?"":"    Ctrl+Shift+F12"),()=>SwitchInput(t,true));
        Menu(prefs,t.LocalMouse?"滑鼠交回遠端程式":"本機滑鼠優先",()=>SwitchInput(t,false));
        if(!t.RemotePriority)Menu(prefs,"下一鍵交給 PuTTY",()=>PassOnce(t));
        Menu(prefs,"快捷鍵一覽…",()=>KeyGuide(w,t.Target,true));
        prefs.Items.Add(new Separator());
        Menu(prefs,"放大文字",()=>Terminal.Control(t,3,1));
        Menu(prefs,"縮小文字",()=>Terminal.Control(t,3,-1));
        Menu(prefs,"還原字級",()=>Terminal.Control(t,3,0));
        prefs.Items.Add(new Separator());
        if(t.Target.Linked)Menu(prefs,"完整 PuTTY 設定…",()=>OpenProfile(t.Target));
        Menu(prefs,t.Target.Linked?"工作台偏好…":"編輯此站台設定…",()=>EditCurrent(t));
        Menu(prefs,"工作台設定…",Preferences);
        Menu(prefs,"鎖定工作台",()=>LockAll(this));
        ShowPopup(menu,t);
    }
    void EditCurrent(Session t){
        if(t.Target.NativeConfig){OpenConfigured();return;}
        var site=StoredSite(t.Target);
        if(site!=null)Edit(site);else{Edit(t.Target.Copy());editing=null;EditorMode();}
        if(active==null)Advanced();
    }
    void FillTools(ItemsControl menu,Session t,bool toolbar){
        Menu(menu,"搜尋終端"+(t.RemotePriority?"":Hint(t.Target,'F')),()=>SearchOutput(t));
        if(toolbar){
            Menu(menu,"左右分割／合併",()=>Divide(false));
            Menu(menu,"上下分割／合併",()=>Divide(true));
        }
        menu.Items.Add(new Separator());
        bool ready=ReadyForFiles(t);
        if(ready){
            Menu(menu,"連接埠轉送…",()=>Tunnels(t));
            Menu(menu,"Linux 圖形視窗…",()=>LinuxGui(t));
            Menu(menu,"主機資源監控…",()=>Inspect(t));
        }
        Menu(menu,"鍵盤與滑鼠診斷…",()=>Diagnostics(t));
        Menu(menu,"傳輸佇列與資料夾同步…",()=>QueuePanel(t));
        Menu(menu,"已貼圖片…",()=>ImageShelf(t));
        Menu(menu,"指令區塊與 Shell 整合…",()=>CommandBlocks(t));
        if(!t.Files.Busy)Menu(menu,"斷線前畫面…",()=>Previous(t));
        Menu(menu,"傳輸紀錄…",()=>TransferLog(t));
        Menu(menu,"通知中心"+(t.RemotePriority?"":Hint(t.Target,'J')),Notifications);
        if(ready)Menu(menu,t.NotifyOnce?"取消下次響鈴通知":"為目前指令加上完成通知…",()=>CompletionNotice(t));
        var lines=t.Target.Snippets.Split('\n');
        for(int i=0;ready&&i<lines.Length;i++)if(lines[i].Length!=0){
            int idx=i;
            Menu(menu,"指令 "+(i+1)+"    "+lines[i].Substring(0,Math.Min(lines[i].Length,36)).Replace("_","__"),()=>Snippet(t,idx));
        }
        if(toolbar)Menu(menu,"編輯此站台設定…",()=>EditCurrent(t));
    }
    void ToolMenu(){
        if(locked||closing)return;
        var t=active;if(t==null)return;
        var menu=new ContextMenu();
        FillTools(menu,t,true);
        if(!Btn("Toolbox").IsVisible){ShowPopup(menu,t);return;}
        menu.PlacementTarget=Btn("Toolbox");menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;
    }
    const string BellSuffix=@" ; printf '\a'";
    async void CompletionNotice(Session t){
        if(t.NotifyOnce){t.NotifyOnce=false;return;}
        int epoch=t.Epoch;
        if(!Ask("在 "+t.Target.Endpoint+" 目前的指令末尾填入下列內容？\n\n"+BellSuffix+
                "\n\n適用於 Linux shell 中尚未按 Enter 的指令。下一次終端響鈴時會通知你，其他程式的響鈴也可能觸發。")||
                t!=active||epoch!=t.Epoch)return;
        try{
            await ReadTool(t,Sftp.Paste,BellSuffix);
            if(epoch==t.Epoch&&!t.Target.Notify)t.NotifyOnce=true;
            if(t==active)Slot(t).Refocus();
        }catch(Exception e){Warn(e.Message);}
    }
    void TabEvent(Session t,int kind){
        if(kind==31||kind==32||kind==33){
            if(kind==31){
                t.Retrying=false;t.RetryPaused=false;t.RecoveryPlan=null;StopArtifacts(t);
                RecordNotice("自動重連已停止",t.Target.Endpoint+"   ·   請核對登入資訊與主機狀態。",t);
            }else if(t.Retrying)t.RetryPaused=kind==32;
            if(!locked&&active==t)UpdateBar();
            return;
        }
        if(kind>0&&((kind&255)>=20&&(kind&255)<=23||(kind&255)==27)){
            PaneGesture(t,kind&255,kind>>8);
            return;
        }
        if(kind==1||kind==2){
            bool recovered=kind==1&&t.Retrying;
            t.RetryPaused=false;t.NextPoint=DateTime.MinValue;
            ClearPicks(t);
            if(kind==2){
                t.RecoveryPlan=t.Target.RestorePorts&&!String.IsNullOrEmpty(t.Target.User)?CapturePlan(t):null;
                if(t.RecoveryPlan!=null)t.RecoveryPlan.Views=null;
            }
            t.BuildAlert=null;t.PendingBuild=null;RebindArtifacts(t,kind==2,recovered);
            t.Blocks.Clear();t.Recording=false;t.Cwd=null;t.DirectoryRevision++;
            // A newly docked tab may have listed its home before the queued
            // initial ready event. Only reuse a result from this first login.
            bool listed=kind==1&&t.Epoch==0&&t.Files.Loaded&&!t.Files.Error;
            t.Files.PendingOpen=t.Files.Open&&!listed;t.Files.Loaded=listed;
            t.Epoch++;t.Tunnels.Clear();t.Retrying=kind==2;t.NotifyOnce=false;t.PictureTrusted=false;
            t.DetectPorts=false;t.SeenPorts.Clear();
            if(kind==1){
                t.NextReady=DateTime.MinValue;
                if(t.RecoveryPlan!=null)t.PendingPlan=t.RecoveryPlan;
                t.RecoveryPlan=null;
                if(recovered){
                    t.ApplyModes=t.RemotePriority||t.LocalMouse;
                    RecordNotice("已重新連線",t.Target.Endpoint+"   ·   已保留原分頁，未重播終端輸入。",t);
                }
            }
            if(kind==2){t.OfferDirectory=null;t.PendingPlan=null;t.Temporary.Clear();t.Files.Entries.Clear();t.Files.Note="連線已中斷，正在等待重新登入。";}
            if(!locked&&active==t){UpdateBar();ShowFiles();}
        }else if(kind==3&&(t.NotifyOnce||(t.Target.Notify&&(DateTime.UtcNow-t.LastAlert).TotalSeconds>10))){
            t.LastAlert=DateTime.UtcNow;t.NotifyOnce=false;
            if(!locked)Notify("終端響鈴",t.Target.Name+"  ·  "+t.Target.Endpoint,t);
        }else if(kind==34&&t==active&&!locked&&w.IsEnabled&&!t.RemotePriority)PasteLocalFiles(t);
        else if(kind==4&&t==active&&!locked&&w.IsEnabled)Picture(t);
        else if((kind>=7&&kind<=19||kind==25||kind==26||kind==28)&&!locked&&w.IsEnabled)SmartAction(t,kind);
        else if(kind==5||kind==6){
            LogTransfer(t,kind==5?"已上傳圖片至 /tmp 並填入路徑":"圖片未傳送完成");
            if(kind==5)TrackPicture(t);
        }
    }
    static void Notify(string title,string text,Session source=null){
        Broadcast(title,text,source,null);
    }
    static void Broadcast(string title,string text,Session source,LogAnchor anchor){
        Announce(title,text,source,anchor,null);
    }
    static void Announce(string title,string text,Session source,LogAnchor anchor,Action<Workspace,Session> open,Action<Workspace,Session> download=null){
        var notice=PostNotice(title,text,source,anchor,open,download);if(muted||locked)return;
        try{
            var icon=new System.Windows.Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Information,Text="PuTTY Workstation",Visible=true};
            if(anchor!=null||open!=null)icon.BalloonTipClicked+=delegate{OpenNotice(notice);};
            icon.ShowBalloonTip(6500,title,text,System.Windows.Forms.ToolTipIcon.Info);
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(12)};
            timer.Tick+=delegate{timer.Stop();icon.Dispose();};timer.Start();
        }catch(Exception){System.Media.SystemSounds.Asterisk.Play();}
    }
    async Task<byte[]> ReadTool(Session t,int op,string text=""){
        if(t.Files.Busy)throw new IOException("請待目前的傳輸或查詢結束。");
        if(!tabs.Contains(t)||closing||locked)throw new IOException("分頁已關閉或工作台已鎖定。");
        t.Files.Busy=true;
        try{return await Task.Run(()=>Sftp.Operation(t.Engine,op,".",text));}
        finally{t.Files.Busy=false;}
    }
    async void Snippet(Session t,int index){
        var commands=t.Target.Snippets.Split('\n');
        if(index>=commands.Length||commands[index].Length==0){Warn("可在「進階設定 → 指令與快捷鍵」設定這個位置。");return;}
        string line=commands[index].TrimEnd('\r');
        if(!Ask("填入 "+t.Target.Endpoint+" 的終端？不會按 Enter。\n\n"+line)||active!=t)return;
        try{await ReadTool(t,Sftp.Paste,line);if(t==active)Slot(t).Refocus();}
        catch(Exception ex){Warn(ex.Message);}
    }
    async void SearchOutput(Session t,string initial="",bool fetchPane=false,bool showIssues=false){
        int epoch=t.Epoch;
        try{
            var bytes=await ReadTool(t,Sftp.History);
            if(locked||active!=t)return;
            string history=Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            var d=Sheet("搜尋終端   ·   "+t.Target.Name,805,537);var root=Body(d);
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            var bar=new DockPanel();top.Children.Add(bar);var note=Info("此刻的終端與捲動記錄   ·   最多約 100 萬字");top.Children.Add(note);
            var find=new TextBox{Height=38,MaxLength=256};
            var output=new TextBox{IsReadOnly=true,Text=history,FontFamily=new FontFamily("Consolas"),FontSize=14,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                Background=ColorOf("#0F141D"),Foreground=ColorOf("#D8E7F4"),Style=null,Padding=new Thickness(10),
                IsInactiveSelectionHighlightEnabled=true,AcceptsReturn=true,BorderBrush=ColorOf("#304258")};
            string local=history,paneDir=null;
            int pos=-1;
            var issues=StudioList();issues.Visibility=Visibility.Collapsed;
            var view=new Grid();view.Children.Add(output);view.Children.Add(issues);
            string source="本機";
            Action compile=delegate{
                issues.Items.Clear();
                var rows=BuildIssue.Parse(history);
                foreach(var item in rows)issues.Items.Add(StudioItem(item,(item.Warning?"警告    ":"錯誤    ")+item.Path+"  ·  "+item.Line,item.Message,false));
                note.Text=source+"    ·    "+rows.Count(x=>!x.Warning)+" 個錯誤或追蹤位置，"+rows.Count(x=>x.Warning)+" 個警告    ·    雙擊預覽（最多 500 筆）";
                output.Visibility=Visibility.Collapsed;issues.Visibility=Visibility.Visible;
                if(rows.Count>0)issues.SelectedIndex=0;
            };
            Action openIssue=delegate{
                var row=issues.SelectedItem as ListBoxItem;if(row==null||!Live(t,epoch)||t!=active)return;
                var item=(BuildIssue)row.Tag;d.Close();
                PickedFile(t,new FilePick{Name=item.Path+":"+item.Line,PaneDirectory=paneDir});
            };
            issues.MouseDoubleClick+=delegate{openIssue();};
            issues.KeyDown+=(o,e)=>{if(e.Key==Key.Enter){e.Handled=true;openIssue();}};
            Action<bool> search=forward=>{
                issues.Visibility=Visibility.Collapsed;output.Visibility=Visibility.Visible;
                var q=find.Text;if(q==""){pos=-1;output.Select(0,0);note.Text="輸入搜尋文字";return;}
                int hit=forward?history.IndexOf(q,Math.Min(pos+1,history.Length),StringComparison.OrdinalIgnoreCase):
                    (pos>0?history.LastIndexOf(q,pos-1,StringComparison.OrdinalIgnoreCase):-1);
                if(hit<0)hit=forward?history.IndexOf(q,StringComparison.OrdinalIgnoreCase):history.LastIndexOf(q,StringComparison.OrdinalIgnoreCase);
                pos=hit;
                if(hit<0){note.Text="找不到符合的內容";output.Select(0,0);return;}
                int line=output.GetLineIndexFromCharacterIndex(hit);
                output.Select(hit,q.Length);output.ScrollToLine(Math.Max(0,line-3));note.Text=source+"    ·    第 "+(line+1)+" 行    ·    Enter 下一個，Shift + Enter 上一個";
            };
            var next=Link("下一個",()=>search(true));var prev=Link("上一個",()=>search(false));
            DockPanel.SetDock(prev,Dock.Right);DockPanel.SetDock(next,Dock.Right);bar.Children.Add(next);bar.Children.Add(prev);bar.Children.Add(find);
            find.TextChanged+=delegate{pos=-1;search(true);};
            find.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;search(Keyboard.Modifiers!=ModifierKeys.Shift);}};
            var tm=Link("tmux 歷史",delegate{});
            var build=Link("編譯結果",delegate{if(issues.IsVisible)search(true);else compile();});
            var panes=PeekAction("跨窗格",()=>{var q=find.Text;d.Close();SearchPanes(t,q);});
            foreach(var b in new[]{tm,build,panes}){DockPanel.SetDock(b,Dock.Right);bar.Children.Insert(0,b);}
            Func<Task> change=async delegate{
                if(!tm.IsEnabled)return;
                tm.IsEnabled=false;note.Text="讀取中…";
                try{
                    if(paneDir!=null){history=local;paneDir=null;source="本機";tm.Content="tmux 歷史";}
                    else{
                        var data=await Query(t,epoch,Sftp.PaneHistory);
                        if(!d.IsVisible||active!=t)return;
                        string pane;
                        history=DecodeHistory(data,out paneDir,out pane);source="tmux "+pane;tm.Content="本機";
                    }
                    output.Text=history;pos=-1;
                    if(issues.IsVisible)compile();else if(find.Text!="")search(true);
                    else note.Text=source+(paneDir==null?"    ·    終端與捲動記錄":"    ·    近 5,000 行歷史及目前畫面，最多 240 KiB");
                }catch(Exception ex){note.Text="未取得 tmux 歷史，保留原內容。"+ex.Message;}
                finally{tm.IsEnabled=true;}
            };
            tm.Click+=async delegate{await change();};
            root.Children.Add(view);d.ContentRendered+=async delegate{
                find.Text=initial;find.Focus();if(showIssues)compile();if(fetchPane)await change();
            };d.ShowDialog();output.Clear();
        }catch(Exception ex){Warn(ex.Message);}
    }
    static string[] SafeLines(byte[] bytes){
        return Encoding.UTF8.GetString(bytes).Split('\n').Select(s=>s.TrimEnd('\r'))
            .Where(s=>s.Length>0&&s.Length<240&&!Regex.IsMatch(s,@"[\p{Cc}\p{Cf}]")).Take(256).ToArray();
    }
    static Dictionary<string,double> Metrics(string[] lines){
        var result=new Dictionary<string,double>();long old=-1,idle=0;
        foreach(string line in lines){
            string[] f=line.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);long x,y;
            if(f.Length<2||!Int64.TryParse(f[1],out x)||x<0)continue;
            if(f[0]=="gpu"&&x<=100)result["GPU"]=x;
            if(f.Length<3||!Int64.TryParse(f[2],out y)||y<0)continue;
            if(f[0]=="cpu"){
                if(old>=0&&x>old&&y>=idle&&y-idle<=x-old)result["CPU"]=100.0*(1-(double)(y-idle)/(x-old));
                old=x;idle=y;
            }else if((f[0]=="ram"||f[0]=="disk")&&x<=y&&y>0)
                result[f[0]=="ram"?"記憶體":"家目錄磁碟"]=100.0*x/y;
        }
        return result;
    }
    void Inspect(Session t){
        if(!Ask("監控 Linux 主機資源？關閉面板就會停止更新。\n"+t.Target.Endpoint+
                "\n透過 SSH 讀取 /proc、df 和 nvidia-smi。"))return;
        var d=Sheet("主機監控",540,468);var root=Body(d);var foot=Footer(root);
        var box=Page(t.Target.Name,t.Target.Endpoint);var detail=new StackPanel();box.Children.Add(detail);
        root.Children.Add(Scroll(box));bool waiting=false;
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(6)};
        Action refresh=async delegate{
            if(waiting||!d.IsVisible||locked)return;
            waiting=true;
            try{
                if(detail.Children.Count==0)detail.Children.Add(Info("正在查詢…"));
                var lines=SafeLines(await ReadTool(t,Sftp.Inspect));
                if(!d.IsVisible)return;
                detail.Children.Clear();
                var values=Metrics(lines);
                    foreach(var key in new[]{"CPU","記憶體","家目錄磁碟","GPU"}){
                        double value;bool found=values.TryGetValue(key,out value);
                        detail.Children.Add(Info(key+"    "+(found?value.ToString("0.#")+"%":"無資料"),"#E1EBF9"));
                        detail.Children.Add(new ProgressBar{Value=value,Height=6,Foreground=ColorOf("#6CE6BD"),Background=ColorOf("#344155"),BorderThickness=new Thickness(0)});
                    }
                    detail.Children.Add(Info("每 6 秒更新   ·   "+DateTime.Now.ToString("HH:mm:ss")+"   ·   GPU 顯示第一張 NVIDIA 顯示卡"));
            }catch(Exception ex){detail.Children.Clear();detail.Children.Add(Info(ex.Message,"#FFAB91"));}
            finally{waiting=false;}
        };
        foot.Children.Add(Link("重新整理",refresh));foot.Children.Add(Link("關閉",()=>d.Close(),true));
        timer.Tick+=delegate{refresh();};d.ContentRendered+=delegate{refresh();timer.Start();};
        d.Closed+=delegate{timer.Stop();};d.ShowDialog();
    }
 }
}
