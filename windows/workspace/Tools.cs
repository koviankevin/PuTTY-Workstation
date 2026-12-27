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
        AppendMenu(system,0,new UIntPtr(ManagementCommand),"工作台選單    Ctrl+Shift+P");
        AppendMenu(system,0,new UIntPtr(0x6A10),"通知中心    Ctrl+Shift+J");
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
    void QuickMenu(){
        if(locked||closing)return;
        var t=active;
        if(t==null){Btn("More").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(Blocked(t))return;
        var menu=new ContextMenu();
        Menu(menu,"新增連線    Ctrl+Shift+T",()=>Edit(null));
        Menu(menu,"所有分頁…    Ctrl+Tab",ChooseTab);
        Menu(menu,RailOpen?"收起管理介面    Ctrl+Shift+B":"顯示分頁和連線欄    Ctrl+Shift+B",ToggleRail);
        menu.Items.Add(new Separator());
        Menu(menu,t.Target.PassSpace?"快速搜尋…":"快速搜尋    Ctrl+Shift+Space",QuickJump);
        Menu(menu,t.Target.PassStudio?"AI 工作台…":"AI 工作台    Ctrl+Shift+A",AiPanel);
        Menu(menu,"待處理工作…",()=>AgentPanel(true,null));
        Menu(menu,"通知中心    Ctrl+Shift+J",Notifications);
        Menu(menu,"遠端環境健康檢查…",()=>Health(t));
        Menu(menu,t.Target.PassStudio?"Git 工作台…":"Git 工作台    Ctrl+Shift+G",()=>Trees(t));
        Menu(menu,"專案工作區…",()=>Projects(w));
        Menu(menu,"tmux 工作台    所有主機",TmuxPanel);
        Menu(menu,t.Files.Open?"關閉 SFTP":t.Target.PassStudio?"SFTP 檔案總管":"SFTP    Ctrl+Shift+E",()=>{if(t==active)ToggleFiles(!t.Files.Open);});
        Menu(menu,"預覽檔案…    Ctrl+Shift+點擊",()=>FilePrompt(w,t,"",null));
        Menu(menu,"連接埠轉送    Port forwarding",()=>Tunnels(t));
        Menu(menu,"分割、搜尋與其他工具…",()=>w.Dispatcher.BeginInvoke(new Action(ToolMenu)));
        Menu(menu,"視窗與工作區…",()=>w.Dispatcher.BeginInvoke(new Action(delegate{if(!locked&&active==t)ShowPopup(Options(null),t);})));
        menu.Items.Add(new Separator());
        Menu(menu,"快捷鍵一覽…",()=>KeyGuide(w,t.Target,true));
        Menu(menu,"工作台設定…",Preferences);
        Menu(menu,"關閉分頁    Ctrl+Shift+W",()=>RequestClose(t));
        foreach(var mi in menu.Items.OfType<MenuItem>()){
            string caption=mi.Header as string;
            if(caption==null)continue;
            var shortcut=Regex.Match(caption,@"\s+Ctrl\+(?:Shift\+)?([A-Z]|Space|Tab)$");
            if(!shortcut.Success)continue;
            var key=shortcut.Groups[1].Value;
            if(Reserved(t.Target,key=="Space"?32:key=="Tab"?1:key[0]))mi.Header=caption.Substring(0,shortcut.Index);
        }
        ShowPopup(menu,t);
    }
    void ToolMenu(){
        if(locked||closing)return;
        var t=active;if(t==null)return;
        var menu=new ContextMenu();
        Menu(menu,"搜尋終端    Ctrl+Shift+F",()=>SearchOutput(t));
        Menu(menu,"左右分割／合併",()=>Divide(false));
        Menu(menu,"上下分割／合併",()=>Divide(true));
        menu.Items.Add(new Separator());
        Menu(menu,"連接埠轉送…",()=>Tunnels(t));
        Menu(menu,"Linux 圖形視窗…",()=>LinuxGui(t));
        Menu(menu,"tmux 工作階段…",()=>Inspect(t,true));
        Menu(menu,"主機資源監控…",()=>Inspect(t,false));
        Menu(menu,"鍵盤與滑鼠診斷…",()=>Diagnostics(t));
        Menu(menu,"AI 工作歷史…",()=>HistoryPanel(w,t));
        Menu(menu,"傳輸佇列與目錄比對…",()=>QueuePanel(t));
        Menu(menu,"已貼圖片…",()=>ImageShelf(t));
        Menu(menu,"指令區塊…",()=>CommandBlocks(t));
        Menu(menu,"斷線前畫面…",()=>Previous(t));
        Menu(menu,"傳輸紀錄…",()=>TransferLog(t));
        Menu(menu,Watching(t,null)==null?"本分頁完成與等待通知…":"停止本分頁通知",()=>WatchCurrent(t));
        Menu(menu,t.NotifyOnce?"取消下次響鈴通知":"為目前指令加上完成通知…",()=>CompletionNotice(t));
        var lines=t.Target.Snippets.Split('\n');
        for(int i=0;i<lines.Length;i++)if(lines[i].Length!=0){
            int idx=i;
            Menu(menu,"指令 "+(i+1)+"    "+lines[i].Substring(0,Math.Min(lines[i].Length,36)).Replace("_","__"),()=>Snippet(t,idx));
        }
        menu.Items.Add(new Separator());
        Menu(menu,"編輯此站台設定…",delegate{
            var site=db.All.FirstOrDefault(s=>s.Name==t.Target.Name&&s.Endpoint==t.Target.Endpoint);
            if(site!=null)Edit(site);else{Edit(t.Target.Copy());editing=null;EditorMode();}
            if(active==null)Advanced();
        });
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
        if(kind==1||kind==2){
            if(kind==2){
                t.ResumeWatches=String.IsNullOrEmpty(t.Target.User)?null:t.Watches.ToArray();
                t.RecoveryPlan=t.Target.RestorePorts&&!String.IsNullOrEmpty(t.Target.User)?CapturePlan(t):null;
            }
            ForgetTransient(t);t.Epoch++;t.RecentAgents=new AgentRecord[0];t.Tunnels.Clear();t.Watches.Clear();t.Retrying=kind==2;t.Files.Loaded=false;t.NotifyOnce=false;
            t.DetectPorts=false;t.SeenPorts.Clear();
            if(kind==1){
                t.NextReady=DateTime.MinValue;
                if(t.ResumeWatches!=null)foreach(var watch in t.ResumeWatches){
                    if(watch.Row!=null)watch.Row.Epoch=t.Epoch;
                    t.Watches.Add(new TmuxWatch{Row=watch.Row,AgentKey=watch.AgentKey,Due=DateTime.UtcNow.AddSeconds(4)});
                }
                t.ResumeWatches=null;
                if(t.RecoveryPlan!=null)t.PendingPlan=t.RecoveryPlan;
                t.RecoveryPlan=null;
            }
            if(kind==2){t.PendingPlan=null;t.Temporary.Clear();t.Files.Entries.Clear();t.Files.Note="連線已中斷，正在等待重新登入。";}
            if(!locked&&active==t){UpdateBar();ShowFiles();}
        }else if(kind==3&&(t.NotifyOnce||(t.Target.Notify&&(DateTime.UtcNow-t.LastAlert).TotalSeconds>10))){
            t.LastAlert=DateTime.UtcNow;t.NotifyOnce=false;
            if(!locked)Notify("終端響鈴",t.Target.Name+"  ·  "+t.Target.Endpoint,t);
        }else if(kind==4&&t==active&&!locked)Picture(t);
        else if(kind>=7&&kind<=10&&!locked&&w.IsEnabled)SmartAction(t,kind);
        else if(kind==5||kind==6){
            LogTransfer(t,kind==5?"已上傳圖片至 /tmp 並填入路徑":"圖片未傳送完成");
            if(kind==5)TrackPicture(t);
        }
    }
    static void Notify(string title,string text,Session source=null,string key=null){
        RecordNotice(title,text,source,key);if(muted||locked)return;
        try{
            var icon=new System.Windows.Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Information,Text="PuTTY Workstation",Visible=true};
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
    async void SearchOutput(Session t,string initial=""){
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
            int pos=-1;
            Action<bool> search=forward=>{
                var q=find.Text;if(q==""){pos=-1;output.Select(0,0);note.Text="輸入搜尋文字";return;}
                int hit=forward?history.IndexOf(q,Math.Min(pos+1,history.Length),StringComparison.OrdinalIgnoreCase):
                    (pos>0?history.LastIndexOf(q,pos-1,StringComparison.OrdinalIgnoreCase):-1);
                if(hit<0)hit=forward?history.IndexOf(q,StringComparison.OrdinalIgnoreCase):history.LastIndexOf(q,StringComparison.OrdinalIgnoreCase);
                pos=hit;
                if(hit<0){note.Text="找不到符合的內容";output.Select(0,0);return;}
                int line=output.GetLineIndexFromCharacterIndex(hit);
                output.Select(hit,q.Length);output.ScrollToLine(Math.Max(0,line-3));note.Text="第 "+(line+1)+" 行    ·    Enter 下一個，Shift + Enter 上一個";
            };
            var next=Link("下一個",()=>search(true));var prev=Link("上一個",()=>search(false));
            DockPanel.SetDock(prev,Dock.Right);DockPanel.SetDock(next,Dock.Right);bar.Children.Add(next);bar.Children.Add(prev);bar.Children.Add(find);
            find.TextChanged+=delegate{pos=-1;search(true);};
            find.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;search(Keyboard.Modifiers!=ModifierKeys.Shift);}};
            root.Children.Add(output);d.ContentRendered+=delegate{find.Text=initial;find.Focus();};d.ShowDialog();output.Clear();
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
    void Inspect(Session t,bool tmux){
        if(!Ask((tmux?"讀取 tmux 工作階段？":"監控 Linux 主機資源？關閉面板就會停止更新。")+"\n"+t.Target.Endpoint+
                (tmux?"\n執行 tmux list-sessions。":"\n透過 SSH 讀取 /proc、df 和 nvidia-smi。")))return;
        var d=Sheet(tmux?"tmux 工作階段":"主機監控",540,468);var root=Body(d);var foot=Footer(root);
        var box=Page(t.Target.Name,t.Target.Endpoint);var detail=new StackPanel();box.Children.Add(detail);
        root.Children.Add(Scroll(box));bool waiting=false;
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(6)};
        Action refresh=async delegate{
            if(waiting||!d.IsVisible||locked)return;
            waiting=true;
            try{
                if(detail.Children.Count==0)detail.Children.Add(Info("正在查詢…"));
                var lines=SafeLines(await ReadTool(t,tmux?Sftp.Sessions:Sftp.Inspect));
                if(!d.IsVisible)return;
                detail.Children.Clear();
                if(tmux){
                    foreach(string line in lines){
                        var m=Regex.Match(line,@"^\$([0-9]{1,10})\|([0-9]{1,5})\|([0-9]{1,12})\|(.+)$");
                        if(!m.Success)continue;
                        string id=m.Groups[1].Value;
                        var btn=Link(m.Groups[4].Value.Replace("_","__")+"    ·    "+m.Groups[2].Value+" 個視窗   →",delegate{
                            if(!Ask("在新分頁重新登入 "+t.Target.Endpoint+" 並接回 tmux $"+id+"？"))return;
                            d.Close();var site=t.Target.Copy();site.Attach=id+"."+m.Groups[3].Value;site.Launch=1;
                            try{Open(site);}catch(Exception ex){Warn(ex.Message);}
                        });
                        btn.HorizontalContentAlignment=HorizontalAlignment.Left;detail.Children.Add(btn);
                    }
                    if(detail.Children.Count==0)detail.Children.Add(Info("沒有可用的工作階段，或主機未安裝 tmux。"));
                }else{
                    var values=Metrics(lines);
                    foreach(var key in new[]{"CPU","記憶體","家目錄磁碟","GPU"}){
                        double value;bool found=values.TryGetValue(key,out value);
                        detail.Children.Add(Info(key+"    "+(found?value.ToString("0.#")+"%":"無資料"),"#E1EBF9"));
                        detail.Children.Add(new ProgressBar{Value=value,Height=6,Foreground=ColorOf("#6CE6BD"),Background=ColorOf("#344155"),BorderThickness=new Thickness(0)});
                    }
                    detail.Children.Add(Info("每 6 秒更新   ·   "+DateTime.Now.ToString("HH:mm:ss")+"   ·   GPU 顯示第一張 NVIDIA 顯示卡"));
                }
            }catch(Exception ex){detail.Children.Clear();detail.Children.Add(Info(ex.Message,"#FFAB91"));}
            finally{waiting=false;}
        };
        foot.Children.Add(Link("重新整理",refresh));foot.Children.Add(Link("關閉",()=>d.Close(),true));
        timer.Tick+=delegate{refresh();};d.ContentRendered+=delegate{refresh();if(!tmux)timer.Start();};
        d.Closed+=delegate{timer.Stop();};d.ShowDialog();
    }
 }
}
