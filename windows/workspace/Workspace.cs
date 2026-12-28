using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
[assembly:AssemblyTitle("PuTTY Workstation")]
[assembly:AssemblyVersion("1.13.0.0")]
namespace Workstation {
 internal partial class Workspace {
    static List<Workspace> windows=new List<Workspace>();
    static int serial;
    static Catalog db;
    readonly int number=++serial;
    readonly Window w;
    readonly Terminal pane=new Terminal();
    readonly List<Session> tabs=new List<Session>();
    readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
    readonly string[] imageOptions={"關閉貼圖","每次連線首次確認","自動上傳"};
    Site editing;
    Session active;
    bool closing,quiet;
    T Get<T>(string id) where T:class {return (T)w.FindName(id);}
    TextBox Field(string id){return Get<TextBox>(id);}
    TextBlock Text(string id){return Get<TextBlock>(id);}
    Button Btn(string id){return Get<Button>(id);}
    static Visibility Vis(bool b){return b?Visibility.Visible:Visibility.Collapsed;}
    static Brush ColorOf(string s){return (Brush)new BrushConverter().ConvertFromString(s);}
    static TextBlock Label(string s,string col,double size){
        return new TextBlock {Text=s,Foreground=ColorOf(col),FontSize=size,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    }
    static TextBlock Icon(string s,string color,double size){
        var v=Label(s,color,size);v.FontFamily=new FontFamily("Segoe MDL2 Assets");return v;
    }
    static void Menu(ItemsControl menu,string title,Action action) {
        var b=new MenuItem{Header=title};
        int shortcut=title.IndexOf("    Ctrl+",StringComparison.Ordinal);
        if(shortcut>0){b.Header=title.Substring(0,shortcut);b.InputGestureText=title.Substring(shortcut+4);}
        b.Click+=delegate{action();};menu.Items.Add(b);
    }
    void ActionOn(string id,Action a){Btn(id).Click+=delegate{a();};}
    void Hint(string name) {
        Action update=delegate{Text(name+"Hint").Visibility=Vis(Field(name).Text.Length==0);};
        Field(name).TextChanged+=delegate{update();};update();
    }
    void Note(string text,bool good=false) {
        Text("Notice").Text=text;Text("Notice").Foreground=ColorOf(good?"#6FE0BE":"#FFB39E");
    }
    bool Ask(string msg){return MessageBox.Show(w,msg,"PuTTY Workstation",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;}
    void Warn(string msg){MessageBox.Show(w,msg,"PuTTY Workstation",MessageBoxButton.OK,MessageBoxImage.Warning);}
    Workspace() {
        using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Workspace.xaml")) w=(Window)XamlReader.Load(s);
        Text("ReleaseLabel").Text="Workstation   "+typeof(Workspace).Assembly.GetName().Version.ToString(3);
        w.Width=Math.Min(w.Width,SystemParameters.WorkArea.Width);
        w.Height=Math.Min(w.Height,SystemParameters.WorkArea.Height);
        if(windows.Count!=0) {
            w.WindowStartupLocation=WindowStartupLocation.Manual;
            w.Top=SystemParameters.WorkArea.Top+Math.Max(0,(SystemParameters.WorkArea.Height-w.Height)/2+20*(number%4));
            w.Left=SystemParameters.WorkArea.Left+Math.Max(0,(SystemParameters.WorkArea.Width-w.Width)/2+20*(number%4));
        }
        windows.Add(this);
        SetupLayout();
        foreach(var name in new[]{"Search","Host","User","Alias"})Hint(name);
        Field("Search").TextChanged+=delegate{RefreshSites();};
        ActionOn("Advanced",Advanced);
        ActionOn("Toolbox",ToolMenu);
        ActionOn("Preferences",Preferences);
        ActionOn("Home",delegate{Edit(null);});
        ActionOn("Rail",ToggleRail);
        ActionOn("Delete",DeleteSite);
        ActionOn("Save",SaveSite);
        ActionOn("AsNew",delegate{editing=null;draft.SiteId="";Field("Alias").Clear();if(draft.Paste==2)draft.Paste=1;Field("Alias").Focus();EditorMode();ShowSummary();RefreshSites();Note("請輸入新名稱，原站台會保留。",true);});
        foreach(var field in new[]{"Host","Port","User"})Field(field).TextChanged+=delegate{
            if(quiet)return;
            if(draft.Paste==2){
                draft.Paste=1;
                Note("目的地已變更，貼圖已恢復為首次確認。",true);
            }else Note("");
            ShowSummary();
        };
        ActionOn("Connect",ConnectEditor);
        ActionOn("Classic",OpenConfigured);
        ActionOn("More",delegate{
            var m=Options(null);
            m.PlacementTarget=Btn("More");m.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;m.IsOpen=true;
        });
        Get<ScrollViewer>("TabView").PreviewMouseWheel+=delegate(object o,MouseWheelEventArgs e){
            var view=(ScrollViewer)o;view.ScrollToHorizontalOffset(view.HorizontalOffset-e.Delta);e.Handled=true;
        };
        w.SourceInitialized+=delegate{
            var src=(HwndSource)PresentationSource.FromVisual(w);src.AddHook(Hook);
            InitSystemMenu(src.Handle);
            int dark=1;Terminal.DwmSetWindowAttribute(src.Handle,20,ref dark,4);
        };
        w.PreviewKeyDown+=Keys;
        w.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){
            if(tabs.Count==0)return;
            e.Cancel=true;
            if(!closing && !tabs.Any(Blocked) && Ask("關閉此視窗的 "+tabs.Count+" 個分頁並中斷連線？")){
                Remember(true);
                closing=true;foreach(var t in tabs.ToArray())CloseEngine(t);
            }
        };
        w.Closed+=delegate{CancelConfig();FinishSwitch(false);timer.Stop();windows.Remove(this);};
        w.Deactivated+=delegate{FinishSwitch(false);};
        w.Activated+=delegate{
            if(!locked&&active!=null&&!Get<Border>("Browser").IsKeyboardFocusWithin)Slot(active).Refocus();
            if(!locked&&!closing&&active==null&&configuring==null&&DateTime.UtcNow>nextProfileRefresh){
                RefreshProfiles();RefreshSites();
            }
        };
        timer.Tick+=delegate{Tick();};
        timer.Start();
        Edit(null);
    }
    static Workspace OpenWindow(){var v=new Workspace();v.w.Show();return v;}
    bool Blocked(Session t) {
        if(!Terminal.Blocked(t))return false;
        Terminal.SetForegroundWindow(Terminal.GetLastActivePopup(t.Handle));return true;
    }
    void EditorMode(){
        bool saved=editing!=null;
        Text("Heading").Text=saved?editing.Name:"新增連線";
        Btn("Save").Content=saved?"更新站台":"儲存站台";
        Btn("Delete").Visibility=Vis(saved);
        Btn("Delete").Content=draft.Linked?"清除偏好":"刪除站台";
        Btn("AsNew").Visibility=Vis(saved&&!draft.Linked);
        foreach(string field in new[]{"Host","Port","User"}){
            Field(field).IsReadOnly=draft.Linked;
            if(draft.Linked)Field(field).ToolTip="請從「完整 PuTTY 設定」編輯並儲存。";
            else Field(field).ToolTip=field=="Host"?"可直接輸入 user@host:2222 或 user@[IPv6]:2222，按 Enter 連線":null;
        }
        Btn("Save").ToolTip=!draft.Linked&&editing==null&&draft.Via==""&&!File.Exists(PortableFlag)?
            "同時建立 PuTTY 原生站台，不會覆寫同名設定。":null;
        if(draft.Linked){
            Text("Heading").Text="PuTTY   ·   "+ProfileName(draft.Profile);
            Btn("Save").Content="儲存工作台偏好";
        }
    }
    void Edit(Site item) {
        if(!Select(null))return;
        editing=item!=null&&db.All.Contains(item)?item:null;
        var s=item??new Site();string error="";
        if(s.Linked)try{s=NativeSite(s);}catch(Exception ex){error=ex.Message;}
        draft=s.Copy();
        quiet=true;
        Field("Alias").Text=s.Name??"";Field("Host").Text=s.Host??"";
        Field("Port").Text=s.Port.ToString();Field("User").Text=s.User??"";
        quiet=false;
        EditorMode();ShowSummary();Note(error);RefreshSites();
        Field("Host").Focus();
    }
    Site Read(){
        int port;Int32.TryParse(Field("Port").Text.Trim(),out port);
        var site=draft.Copy();site.Name=Field("Alias").Text.Trim();site.Host=Field("Host").Text.Trim();site.Port=port;
        site.User=Field("User").Text.Trim();
        ParseAddress(site);
        if(site.Name=="")site.Name=site.Host.Substring(0,Math.Min(64,site.Host.Length));
        site.Check();
        return site;
    }
    void SaveSite() {
        try {
            Site value=Read();
            if(value.Linked)value=NativeSite(value);
            else if(shareNewProfiles&&editing==null&&value.Via==""&&!File.Exists(PortableFlag)){
                value=CreateProfile(value);
                RefreshProfiles();
            }
            if(editing!=null && editing.Endpoint!=value.Endpoint && !Ask("將「"+editing.Name+"」由 "+editing.Endpoint+" 改為 "+value.Endpoint+"？"))return;
            db.Update(editing,value);
            Field("Search").Clear();Edit(value);
            foreach(var v in windows)v.RefreshSites();
            Note(value.Linked?"已連結 PuTTY 站台。請從「完整 PuTTY 設定」修改連線。":"已儲存到這台電腦。已開啟的連線不受影響。",true);
        }catch(Exception e){Note(e.Message);}
    }
    void DeleteSite(){
        if(editing==null||!Ask(editing.Linked?"清除「"+editing.Name+"」的工作台偏好？PuTTY 原生站台會保留。":"刪除本機站台「"+editing.Name+"」？已開啟的連線會保留。"))return;
        try{db.Update(editing,null);Edit(null);foreach(var v in windows)v.RefreshSites();}
        catch(Exception e){Note(e.Message);}
    }
    void ConnectEditor(){try{Open(Read());}catch(Exception e){Note(e.Message);}}
    void RefreshSites(){
        var panel=Get<StackPanel>("Sites");panel.Children.Clear();
        var q=Field("Search").Text.Trim();
        var list=SiteList().Where(s=>(s.Name+" "+s.Endpoint+" "+s.Group).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0)
            .OrderByDescending(s=>s.Favorite).ThenBy(s=>s.Group).ThenBy(s=>s.Name).ToList();
        Text("Count").Text=list.Count.ToString();
        if(list.Count==0) {
            var box=new StackPanel{Margin=new Thickness(8,12,4,0)};
            box.Children.Add(Label(q==""?"尚未儲存站台":"沒有符合的站台","#A8BAD0",13));
            var tip=Label(q==""?"填好右側連線資訊後，按「儲存站台」即可加入清單。":"請試試其他關鍵字。","#8395B0",12.5);
            tip.TextWrapping=TextWrapping.Wrap;tip.LineHeight=21;tip.Margin=new Thickness(0,7,0,0);
            box.Children.Add(tip);panel.Children.Add(box);
        }
        string last=null;
        foreach(var s in list){
            var title=s.Favorite?"★   收藏":s.Group;
            if(title==""&&list.Any(x=>x.Favorite||x.Group!=""))title="未分組";
            if(last!=title&&title!=""){
                var header=Label(title,"#83A4BA",12);header.Margin=new Thickness(8,12,0,6);panel.Children.Add(header);
            }
            last=title;
            var row=new Grid{Margin=new Thickness(0,1,0,2)};
            var item=new Button {HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(10,10,35,10),
                ToolTip="編輯 "+s.Name+"   ·   "+s.Endpoint,Background=ColorOf(editing==s && active==null?"#233246":"Transparent")};
            var line=new DockPanel();
            var glyph=Icon(s.Favorite?"\uE735":"\uE968",Accent(s),16);glyph.Margin=new Thickness(0,0,12,0);line.Children.Add(glyph);
            var labels=new StackPanel();labels.Children.Add(Label(Tag(s),s.Production?"#FF948A":"#DFEAF6",14));
            var addr=Label((s.Linked?"PuTTY  ·  ":"")+s.Endpoint,"#99AEC7",11.5);addr.Margin=new Thickness(0,3,0,0);labels.Children.Add(addr);line.Children.Add(labels);
            item.PreviewMouseRightButtonUp+=delegate(object o,MouseButtonEventArgs e){SiteMenu(item,s);e.Handled=true;};
            item.Content=line;item.Click+=delegate{Edit(s);};row.Children.Add(item);
            var go=new Button{Style=(Style)w.FindResource("Glyph"),Content="\uE72A",ToolTip="連線到 "+s.Endpoint,HorizontalAlignment=HorizontalAlignment.Right};
            go.Click+=delegate{try{Open(s);}catch(Exception e){Warn(e.Message);}};row.Children.Add(go);
            panel.Children.Add(row);
        }
    }
    void Open(Site s,bool confirmed=false) {
        if(locked||closing||Blocked(active))return;
        if(s.Linked){
            var fresh=NativeSite(s);
            fresh.Paste=Math.Min(s.Paste,fresh.Paste);
            if(!SameDestination(s,fresh)){
                if(confirmed)throw new IOException("站台已變更，請重新確認。");
                if(!Ask("PuTTY 站台已從 "+s.Endpoint+" 改為 "+fresh.Endpoint+"。繼續連線？"+NativeNotice))return;
                fresh.Paste=Math.Min(1,fresh.Paste);
            }
            s=fresh;
        }
        var hops=Route(s,db.All);
        if(!confirmed&&(s.Production||hops.Any(x=>x.Production))&&!Ask("此連線會使用正式機，確認路徑後繼續？\n"+
            String.Join(" → ",hops.Reverse().Concat(new[]{s}).Select(x=>x.Endpoint))))return;
        var t=new Session(s);tabs.Add(t);savedClosing=false;Select(t);
    }
    void UpdateBar(){
        var s=active==null?null:active.Target;
        UpdateTitle();
        Text("Status").Text=s==null?"本機站台   /   不儲存密碼":(active.Retrying?"等待重新連線   ":s.Production?"●   正式機   ":s.OtherProtocol?"PuTTY   •   ":"SSH   •   ")+s.Endpoint;
        Text("Status").Foreground=ColorOf(s!=null&&s.Production?"#FF9184":"#B4C6D9");
        SetFade(s==null?100:s.Opacity);
        Text("Detail").Text=s==null?"連線後按 Ctrl + Shift + P 開啟管理選單":
            (active.Docked?imageOptions[s.Paste]:"正在啟動…");
    }
    void RenderTabs() {
        if(active!=null)UpdateBar();
        var strip=Get<StackPanel>("Tabs");strip.Children.Clear();
        FrameworkElement selected=null;
        foreach(var t in new Session[]{null}.Concat(tabs)) {
            var cell=new StackPanel{Orientation=Orientation.Horizontal};
            var row=new Border{CornerRadius=new CornerRadius(7),Margin=new Thickness(2,0,2,0),
                Background=ColorOf(t==active?"#293749":"Transparent"),Child=cell};
            var b=new Button {Height=35,Padding=new Thickness(11,0,10,0),ToolTip=t==null?"連線設定":t.Target.Endpoint};
            var label=new StackPanel{Orientation=Orientation.Horizontal};
            var icon=Icon(t==null?"\uE80F":"\uE756",t==null?"#91A7C2":Accent(t.Target),14);
            icon.Margin=new Thickness(0,0,8,0);label.Children.Add(icon);
            var title=Label(t==null?"連線設定":Tag(t.Target),t!=null&&t.Target.Production?"#FF9C89":t==active?"#F7F9FF":"#A9BCD1",13);
            title.MaxWidth=136;label.Children.Add(title);b.Content=label;
            b.Click+=delegate{Select(t);};cell.Children.Add(b);
            if(t!=null){
                Track(b,t);
                b.PreviewMouseRightButtonUp+=delegate(object o,MouseButtonEventArgs e){
                    var menu=Options(t);menu.PlacementTarget=b;menu.IsOpen=true;e.Handled=true;
                };
                var close=new Button{Content="\uE711",Style=(Style)w.FindResource("Glyph"),FontSize=10,Width=26,Height=28,Margin=new Thickness(0,0,3,0),ToolTip="關閉分頁"};
                close.Click+=delegate{RequestClose(t);};cell.Children.Add(close);
            }
            strip.Children.Add(row);
            if(t==active)selected=row;
        }
        var add=new Button {Content="\uE710",Style=(Style)w.FindResource("Glyph"),ToolTip="新增連線  Ctrl+Shift+T"};
        add.Click+=delegate{Edit(null);};strip.Children.Add(add);
        if(selected!=null)w.Dispatcher.BeginInvoke(new Action(()=>selected.BringIntoView()),DispatcherPriority.Loaded);
    }
    ContextMenu Options(Session t) {
        var menu=new ContextMenu();
        if(t==null){
            Menu(menu,"快捷鍵一覽…",()=>KeyGuide(w,active==null?draft:active.Target,true));
            Menu(menu,"通知中心    Ctrl+Shift+J",Notifications);
            Menu(menu,"專案工作區…",()=>Projects(w));
            Menu(menu,"新增連線    Ctrl+Shift+T",delegate{Edit(null);});
            Menu(menu,"新增視窗    Ctrl+Shift+N",delegate{OpenWindow();});
            if(tabs.Count>0)Menu(menu,"所有分頁…",ChooseTab);
            if(active!=null)Menu(menu,"移至新視窗    Ctrl+Shift+D",delegate{Detach(active);});
            if(windows.Any(v=>v.tabs.Count!=0)||File.Exists(db.LayoutPath)){
                menu.Items.Add(new Separator());
                if(windows.Any(v=>v.tabs.Count!=0))Menu(menu,"儲存目前工作區",delegate{Remember(false);});
                if(File.Exists(db.LayoutPath))Menu(menu,"還原上次工作區…",Restore);
            }
            menu.Items.Add(new Separator());
            if(recentClosed.Count>0)Menu(menu,"重開剛關閉的分頁…",Reopen);
            Menu(menu,"匯入 SSH 站台…",ImportSites);
            Menu(menu,"工作台設定…",Preferences);
            Menu(menu,"鎖定工作台",()=>LockAll(this));
        }else{
            Menu(menu,Split&&!stacked?"取消分割":"左右分割",delegate{if(Select(t))Divide(false);});
            Menu(menu,Split&&stacked?"取消分割":"上下分割",delegate{if(Select(t))Divide(true);});
            Menu(menu,"SFTP 檔案總管",delegate{if(Select(t))ToggleFiles(true);});
            Menu(menu,"複製連線到新分頁",()=>DuplicateTab(t));
            if(!t.Target.NativeConfig)Menu(menu,"重新連線…",()=>Reconnect(t));
            if(tabs.IndexOf(t)>0)Menu(menu,"分頁向左移",delegate{Shift(t,-1);});
            if(tabs.IndexOf(t)+1<tabs.Count)Menu(menu,"分頁向右移",delegate{Shift(t,1);});
            Menu(menu,"移至新視窗    Ctrl+Shift+D",delegate{Detach(t);});
            foreach(var v in windows.Where(x=>x!=this&&!x.closing))
                Menu(menu,"移至視窗 "+v.number,delegate{Move(t,v);});
            Menu(menu,"關閉分頁    Ctrl+Shift+W",delegate{RequestClose(t);});
        }
        return menu;
    }
    void ChooseTab(){
        var d=Sheet("所有分頁",520,410);var root=Body(d);
        var box=Page("所有分頁","選取要切換的分頁。右鍵點分頁標題可移動或分割。");
        foreach(var t in tabs){
            var btn=Link((t==active?"●  ":"")+Tag(t.Target)+"    ·    "+t.Target.Endpoint,delegate{
                d.Close();if(tabs.Contains(t))Select(t);
            });
            btn.HorizontalContentAlignment=HorizontalAlignment.Left;
            btn.Foreground=ColorOf(Accent(t.Target));box.Children.Add(btn);
        }
        root.Children.Add(Scroll(box));d.ShowDialog();
    }
    void Shift(Session t,int d){
        int i=tabs.IndexOf(t);if(i<0||i+d<0||i+d>=tabs.Count)return;
        tabs.RemoveAt(i);tabs.Insert(i+d,t);RenderTabs();UpdateBar();
    }
    void Detach(Session t) {
        if(t!=null&&tabs.Contains(t)&&t.Docked&&!Blocked(t))Move(t,OpenWindow());
    }
    void Move(Session t,Workspace dst){
        if(closing||dst.closing||!windows.Contains(dst)||!tabs.Contains(t)||!Terminal.Owns(t)||Blocked(t)||dst.Blocked(dst.active))return;
        dst.tabs.Add(t);var old=dst.active;
        if(!dst.Select(t)){dst.tabs.Remove(t);return;}
        if(!t.Docked){
            dst.tabs.Remove(t);dst.Select(old);Select(t);Warn("視窗移動未完成，已保留原分頁。");return;
        }
        Removed(t);dst.w.Activate();dst.Slot(t).Refocus();
    }
    void RequestClose(Session t) {
        if(t!=null&&tabs.Contains(t)&&!Blocked(t)&&Ask("關閉 "+t.Target.Endpoint+" 並中斷連線？"))CloseEngine(t);
    }
    void CloseEngine(Session t){
        if(Terminal.Owns(t))Terminal.Close(t);
        else if(!t.Engine.HasExited)t.Engine.Kill();
    }
    void Tick() {
        if(queue.Count!=0)RunQueue();
        if(active!=null)FileProgress();
        SecurityTick();
        if(tabs.Count==0){if(closing)w.Close();return;}
        foreach(var t in tabs.ToArray()){
            bool exited=t.Engine.HasExited;
            if(!exited&&!closing&&t.Replaces!=null&&t.Docked&&Phase(t)==7)CompleteReconnect(t);
            if(!closing&&!exited){if(t.OfferDirectory!=null)OfferDirectory(t);ContextTick(t);PaneTick(t);CheckPlanReady(t);CleanDue(t);DetectTick(t);}
            if(exited){
                SaveClosed(t);Removed(t);t.Engine.Dispose();
                if(!closing&&active==null)Note("連線已結束   ·   "+t.Target.Endpoint,true);
            } else if(!t.Docked&&!closing) {
                if(t.Handle==IntPtr.Zero)t.Handle=Terminal.Find(t.Engine);
                if(t.Handle!=IntPtr.Zero)t.Docked=Slot(t).Dock(t,t==active&&active!=null);
                if(t.Docked)UpdateBar();
                else if(DateTime.UtcNow-t.Started>TimeSpan.FromSeconds(20)) {
                    t.Started=DateTime.UtcNow;
                    if(!Blocked(t)){CloseEngine(t);Warn("無法載入終端視窗，請檢查套件是否完整。");}
                }
            }
        }
        if(closing && tabs.Count==0)w.Close();
    }
    void Command(int key) {
        if(closing||locked)return;
        if(key==127){if(active!=null)SwitchInput(active,true);return;}
        if(active!=null&&(active.RemotePriority||Reserved(active.Target,key)))return;
        if(active!=null&&!active.Target.PassStudio){
            if(key=='G'){Trees(active);return;}
            if(key=='E'){ToggleFiles(!active.Files.Open);return;}
        }
        if(key==32){QuickJump();return;}
        if(key=='J'){Notifications();return;}
        if(key=='P'&&active!=null){QuickMenu();return;}
        if(key=='F'&&active!=null){SearchOutput(active);return;}
        if(key>='1'&&key<='6'&&active!=null){Snippet(active,key-'1');return;}
        if(key==1||key==2) {
            CycleTab(key==2);
        }else if(key=='B')ToggleRail();
        else if(key=='T')Edit(null);
        else if(key=='W')RequestClose(active);
        else if(key=='N')OpenWindow();
        else if(key=='D')Detach(active);
    }
    IntPtr Hook(IntPtr h,int msg,IntPtr arg,IntPtr src,ref bool handled) {
        if(msg==0x2E0||msg==0x7E){FinishSwitch(false);ScheduleRefit();}
        if(msg==0x218&&(arg.ToInt32()==18||arg.ToInt32()==7)&&!closing)Wake();
        if(msg==0x8016&&!closing){
            var source=tabs.FirstOrDefault(x=>x.Handle==src&&Terminal.Owns(x));
            if(source!=null)w.Dispatcher.BeginInvoke(new Action(()=>{if(tabs.Contains(source))TabEvent(source,arg.ToInt32());}));
        }
        if(locked)return IntPtr.Zero;
        if(msg==0x112&&(arg.ToInt64()&0xFFF0)==0x6A20&&!closing&&active!=null){
            handled=true;SwitchInput(active,true);return IntPtr.Zero;
        }
        if(msg==0x112&&(arg.ToInt64()&0xFFF0)==0x6A10&&!closing){
            handled=true;w.Dispatcher.BeginInvoke(new Action(Notifications));return IntPtr.Zero;
        }
        if(msg==0x112&&(arg.ToInt64()&0xFFF0)==ManagementCommand&&!closing){
            handled=true;w.Dispatcher.BeginInvoke(new Action(QuickMenu));return IntPtr.Zero;
        }
        if(msg==0x8015 && !closing && active!=null && Split){
            var t=pane.Active.Handle==src?pane.Active:side.Active.Handle==src?side.Active:null;
            if(t!=null&&t!=active&&Terminal.Owns(t)){
                active=t;Titles();UpdateBar();ShowFiles();RenderTabs();
            }
        }
        if(msg==0x8014&&arg.ToInt64()>=1&&arg.ToInt64()<128&&active!=null&&active.Handle==src&&Terminal.Owns(active)){
            handled=true;w.Dispatcher.BeginInvoke(new Action(()=>{if(!locked&&active!=null&&active.Handle==src)Command(arg.ToInt32());}));
        }
        return IntPtr.Zero;
    }
    void Keys(object sender,KeyEventArgs e){
        if(e.Key==Key.Escape&&dragging!=null){ClearDrag();e.Handled=true;return;}
        if(e.IsRepeat||locked)return;
        if(active!=null&&Chord(e)==768+123&&!CustomF12(active.Target)){
            SwitchInput(active,true);e.Handled=true;return;
        }
        if(active!=null&&active.RemotePriority)return;
        if(e.Key==Key.Escape&&active!=null&&RailOpen){ToggleRail();e.Handled=true;return;}
        var mod=Keyboard.Modifiers;
        if(mod==ModifierKeys.Control&&e.Key==Key.K){
            SetRail(true);Field("Search").Focus();Field("Search").SelectAll();e.Handled=true;return;
        }
        var site=active==null?new Site{KeyMap=options.KeyMap}:active.Target;
        int action=Chords(site.KeyMap).FirstOrDefault(x=>x.Value==Chord(e)).Key;
        if(action!=0&&!Reserved(site,action)){
            Command(action);e.Handled=true;
        }else if(e.Key==Key.Enter&&mod==ModifierKeys.None&&active==null&&e.OriginalSource is TextBox&&e.OriginalSource!=Field("Search")){
            e.Handled=true;ConnectEditor();
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [STAThread] public static int Main(){
        try{SetProcessDpiAwarenessContext(new IntPtr(-4));}catch(EntryPointNotFoundException){}
        var app=new Application{ShutdownMode=ShutdownMode.OnLastWindowClose};
        try{
#if TEST_BUILD
            return RunChecks(app);
#else
            try{
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=delegate{
                    if(!app.Dispatcher.HasShutdownStarted)app.Dispatcher.BeginInvoke(new Action(delegate{
                        foreach(var v in windows.ToArray())if(!v.closing)v.Wake();
                    }));
                };
            }catch(System.Net.NetworkInformation.NetworkInformationException){}
            db=new Catalog(DataRoot());
            db.Load();RefreshProfiles();LoadOptions();var home=OpenWindow();
            if(options.Resume&&File.Exists(db.LayoutPath))
                home.w.Dispatcher.BeginInvoke(new Action(delegate{
                    if(!locked&&!home.closing&&home.tabs.Count==0&&home.w.IsVisible)home.Restore();
                }),DispatcherPriority.ApplicationIdle);
            return app.Run();
#endif
        }catch(Exception e){
#if TEST_BUILD
            File.WriteAllText("error.txt",e.ToString());
#else
            MessageBox.Show("無法啟動工作台，請檢查本機站台檔及安裝套件。原始資料已保留。\n"+e.Message,"PuTTY Workstation");
#endif
            return 1;
        }
    }
 }
}
