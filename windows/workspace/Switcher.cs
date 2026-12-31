using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr GetProp(IntPtr hwnd,string name);
    static int Phase(Session t){
        if(!Terminal.Owns(t))return 0;
        long state=GetProp(t.Handle,"PuTTY.Workstation.Stage").ToInt64();
        return state>=1&&state<=7?(int)state:0;
    }
    static readonly string[] stages={"尚未取得狀態","DNS  ·  解析主機名稱","TCP  ·  建立連線",
        "SSH  ·  握手與主機金鑰","SSH  ·  使用者驗證","SSH  ·  開啟工作階段","SSH  ·  跳板與轉送","SSH  ·  連線已建立"};
    static readonly string[] phaseHelp={"等候終端啟動，或連線已關閉。","請確認主機名稱、DNS 和 VPN。",
        "確認目的埠及防火牆，並確認 SSH 服務已啟動。","請核對主機指紋和 SSH 協定；金鑰有變更時先聯絡管理者。",
        "確認帳號、PPK 路徑及 Pageant 載入的身分。","確認此帳戶有 Shell 與終端權限。",
        "依序核對跳板帳號、主機金鑰和轉送權限。","登入已完成。如連線中斷，請查看 PuTTY 的原始訊息。"};
    void ConnectionInfo(Session t){
        var d=Sheet("連線診斷",590,378);
        var root=Body(d);var foot=Footer(root);
        var page=Page("連線診斷",t.Target.Endpoint+"    ·    "+(t.Target.Linked?"PuTTY · "+ProfileName(t.Target.Profile):t.Target.Via==""?"直接連線":"經由 "+t.Target.Via));
        var stage=Label("","#65E1BF",18);page.Children.Add(stage);
        var note=Info("");page.Children.Add(note);
        page.Children.Add(Info("顯示 PuTTY 最近到達的階段，無法單憑此判定原因。不建立額外連線，也不儲存登入內容。"));
        var watch=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(450)};
        Action render=()=>{
            if(locked||closing||!tabs.Contains(t)){if(d.IsVisible)d.Close();return;}
            int phase=Phase(t);
            stage.Text=(t.Retrying?"等待重連    ·    ":"")+stages[phase];note.Text=phaseHelp[phase];
        };
        foot.Children.Add(Link("關閉",d.Close));root.Children.Add(Scroll(page));
        watch.Tick+=delegate{render();};render();watch.Start();
        try{d.ShowDialog();}finally{watch.Stop();}
    }
    bool pendingRefit;
    void ScheduleRefit(){
        if(pendingRefit||closing)return;
        pendingRefit=true;
        w.Dispatcher.BeginInvoke(new Action(()=>{
            pendingRefit=false;
            if(closing||!w.IsVisible||w.WindowState==WindowState.Minimized)return;
            if(pane.Active!=null)pane.Fit();
            if(side.Active!=null)side.Fit();
        }),DispatcherPriority.Loaded);
    }
    readonly List<Site> recentClosed=new List<Site>();
    void SaveClosed(Session t){
        if(closing||locked||t.Target.NativeConfig||t.Replaced||t.Replaces!=null)return;
        var s=t.Target.Copy();
        s.Paste=Math.Min(1,s.Paste);
        s.RestorePorts=false;
        recentClosed.Insert(0,s);
        if(recentClosed.Count>10)recentClosed.RemoveAt(10);
    }
    void Reopen(){
        if(locked||closing||recentClosed.Count==0)return;
        var s=recentClosed[0];
        try{
            var site=Relaunch(s);
            if(!Ask("重新登入 "+Destination(site)+"？\n不重播終端輸入或工作台轉送。"+(site.Linked?NativeNotice:"")))return;
            var before=active;Open(site,true);
            if(active!=before)recentClosed.Remove(s);
        }catch(Exception ex){Warn(ex.Message);}
    }
    void DuplicateTab(Session from){
        if(locked||closing||!tabs.Contains(from))return;
        if(from.Target.NativeConfig){OpenConfigured();return;}
        try{
            var s=Relaunch(from.Target);
            if(!SameDestination(from.Target,s)&&!Ask("站台已變更，改連 "+Destination(s)+"？"+(s.Linked?NativeNotice:"")))return;
            var before=active;Open(s);
            if(active!=before&&active!=null&&SameDestination(from.Target,s)&&from.Target.Follow&&FilePick.Absolute(from.Cwd))
                active.OfferDirectory=from.Cwd;
        }catch(Exception ex){Warn(ex.Message);}
    }
    void Reconnect(Session prior){
        if(closing||locked||!tabs.Contains(prior)||Blocked(prior)||prior.Target.NativeConfig||
           prior.Replaces!=null||tabs.Any(x=>x.Replaces==prior))return;
        if(prior.Files.Busy){Warn("請等待分頁的檔案操作完成。");return;}
        try{
            var site=Relaunch(prior.Target);
            if(!Ask("重新連線到 "+Destination(site)+"？\n登入成功後會中斷原連線及其工作台轉送，不會重播輸入。"+
                (site.Linked?NativeNotice:"")))return;
            if(!tabs.Contains(prior)||prior.Files.Busy||!Select(prior))return;
            var context=SameDestination(prior.Target,site)?CapturePlan(prior):null;
            if(context!=null&&!MatchesSite(site,context))context=null;
            if(context!=null&&site.RememberLocation)site.ReturnPoint=context.Point;
            Open(site,true);
            if(active!=prior&&active!=null){
                active.Replaces=prior;
                if(context!=null){ApplyContext(active,context,false);ShowFiles();}
            }
        }catch(Exception ex){Warn(ex.Message);}
    }
    void CompleteReconnect(Session next){
        var old=next.Replaces;
        next.Replaces=null;
        // Keep the original on failed authentication or if the user has
        // returned to it, moved it, or started a transfer while logging in.
        if(locked||!tabs.Contains(old)||active!=next||old.Files.Busy||old.Engine.HasExited||
           old==pane.Active||old==side.Active||Terminal.Blocked(old))return;
        int at=tabs.IndexOf(old);
        tabs.Remove(next);tabs.Insert(Math.Min(at,tabs.Count),next);
        old.Replaced=true;
        CloseEngine(old);
    }
    async void OfferDirectory(Session t){
        if(t!=active||!w.IsActive||!w.IsEnabled||!t.Docked||t.Retrying||locked||t.Files.Busy||
           DateTime.UtcNow<t.CheckDirectory||Blocked(t))return;
        if(DateTime.UtcNow-t.Started>TimeSpan.FromMinutes(3)){t.OfferDirectory=null;return;}
        int epoch=t.Epoch;
        t.CheckDirectory=DateTime.UtcNow.AddSeconds(1);
        try{
            var ready=await Query(t,epoch,Sftp.Ready);
            if(ready.Length!=1||ready[0]!=1||!Live(t,epoch)||active!=t||!w.IsActive||
               !w.IsEnabled||t.OfferDirectory==null)return;
            var path=t.OfferDirectory;t.OfferDirectory=null;
            string cd="cd -- "+InsertPaths(new[]{path});
            if(Encoding.UTF8.GetByteCount(cd)>8192)return;
            if(DraftPreview(w,"沿用來源目錄？",t.Target.Endpoint+"    ·    請先確認位於空白的 Shell 提示符。只填入，不送出 Enter。",cd)
               &&active==t&&Live(t,epoch)&&!Blocked(t))await ReadTool(t,Sftp.Paste,cd);
        }catch(Exception){ /* A directory hint is optional and never auto-executed. */ }
    }

    Popup switchPopup;
    Session switchTarget,switchOrigin;
    DispatcherTimer switchTimer;
    DateTime switchDue;
    int switchGeneration;
    static int CycleIndex(int index,int count,bool reverse){
        return index<0?0:(index+(reverse?-1:1)+count)%count;
    }
    void CycleTab(bool reverse){
        if(tabs.Count==0||locked||closing)return;
        int at=tabs.IndexOf(switchTarget??active);
        var next=tabs[CycleIndex(at,tabs.Count,reverse)];
        if(tabs.Count<2||GetAsyncKeyState(17)>=0||!w.IsActive){
            FinishSwitch(false);Select(next);return;
        }
        switchTarget=next;
        if(switchTimer==null){
            switchOrigin=active;switchDue=DateTime.UtcNow.AddMilliseconds(145);
            switchTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
            switchTimer.Tick+=delegate{
                if(locked||closing||!w.IsActive||!w.IsEnabled||active!=switchOrigin||
                   !tabs.Contains(switchTarget)||GetAsyncKeyState(27)<0||
                   (active!=null&&active.RemotePriority)){FinishSwitch(false);return;}
                if(GetAsyncKeyState(17)>=0){FinishSwitch(true);return;}
                if(switchPopup==null&&DateTime.UtcNow>=switchDue)DrawSwitch();
            };
            switchTimer.Start();
        }else if(switchPopup!=null)DrawSwitch();
    }
    void FinishSwitch(bool commit){
        var chosen=switchTarget;switchTarget=switchOrigin=null;
        switchGeneration++;
        if(switchTimer!=null){switchTimer.Stop();switchTimer=null;}
        if(switchPopup!=null){switchPopup.IsOpen=false;switchPopup.Child=null;switchPopup=null;}
        if(commit&&!locked&&!closing&&chosen!=null&&tabs.Contains(chosen))Select(chosen);
    }
    void DrawSwitch(){
        int index=tabs.IndexOf(switchTarget);
        if(index<0||locked||closing)return;
        if(switchPopup==null)switchPopup=new Popup{PlacementTarget=(UIElement)w.Content,
            Placement=PlacementMode.Center,AllowsTransparency=true,IsHitTestVisible=false,StaysOpen=true};
        int gen=++switchGeneration;
        int count=Math.Min(tabs.Count,w.ActualWidth>=680?3:2);
        double width=Math.Max(128,Math.Min(252,(w.ActualWidth-64)/count));
        var root=new StackPanel();
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        var head=Label("切換分頁     "+(index+1)+" / "+tabs.Count+"      ·      放開 Ctrl 切換","#B4C6D9",12);
        head.Margin=new Thickness(6,2,4,10);root.Children.Add(head);root.Children.Add(row);
        int start=Math.Max(0,Math.Min(index-1,tabs.Count-count));
        foreach(var t in tabs.Skip(start).Take(count)){
            bool current=t==switchTarget;
            var card=new StackPanel();
            card.Children.Add(Label(t.Target.Name,t.Target.Production?"#FF9087":current?"#77E7C6":"#D5E2F4",15));
            card.Children.Add(Label(t.Target.Endpoint,"#A4B4C9",11));
            var sample=new TextBlock{FontFamily=new FontFamily("Consolas"),FontSize=9,LineHeight=12,
                Height=96,Foreground=ColorOf("#C2D4E4"),ClipToBounds=true,
                Text=t.Retrying?"等待重連…":t.Files.Busy?"傳輸中…":"終端機"};
            card.Children.Add(new Border{Background=ColorOf("#0C1118"),Child=sample,Margin=new Thickness(0,9,0,0),
                Padding=new Thickness(6),CornerRadius=new CornerRadius(4),ClipToBounds=true});
            row.Children.Add(new Border{Child=card,Width=width-8,Padding=new Thickness(10),Margin=new Thickness(4),
                CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1.5),
                Background=ColorOf(current?"#1B3839":"#192331"),BorderBrush=ColorOf(current?"#57DABA":"#283548")});
            if(t.Docked&&!t.Files.Busy&&!t.Retrying)FillThumbnail(t,sample,gen);
        }
        switchPopup.Child=new Border{Child=root,CornerRadius=new CornerRadius(11),Padding=new Thickness(12),
            Background=ColorOf("#111A25"),BorderBrush=ColorOf("#344458"),BorderThickness=new Thickness(1)};
        switchPopup.IsOpen=true;
    }
    static string Thumbnail(string value){
        var lines=CleanText(value).TrimEnd().Split('\n');
        return String.Join("\n",lines.Skip(Math.Max(0,lines.Length-8)).Select(x=>x.TrimEnd('\r')));
    }
    async void FillThumbnail(Session t,TextBlock card,int gen){
        int epoch=t.Epoch;
        try{
            byte[] bytes=await Query(t,epoch,Sftp.Screen);
            if(gen!=switchGeneration||!Live(t,epoch)||!tabs.Contains(t))return;
            card.Text=Thumbnail(Encoding.Unicode.GetString(bytes));
        }catch(Exception){ /* Keep the title and endpoint when the terminal is busy. */ }
    }
 }
}
