using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Xml;
using System.Xml.Serialization;

namespace Workstation {
 public class WindowLayout {
    public List<Site> Tabs=new List<Site>();
    public int First, Second=-1, Selected;
    public bool Stacked, Rail, Maximized;
    public double Left, Top, Width, Height, Ratio;
    public string Display="";
    public string Context="";
    public bool Focused;
    public double OffsetX,OffsetY;
    internal void Validate(){
        if(Display==null||Display.Length>64||!(Math.Abs(OffsetX)<131072&&Math.Abs(OffsetY)<131072)||Tabs==null||Tabs.Count<1||Tabs.Count>32||First<0||First>=Tabs.Count||
           Second < -1||Second>=Tabs.Count||Second==First||
           (Selected!=First && Selected!=Second)||Selected<0||
           !(Ratio>=.1&&Ratio<=.9&&Width>=1&&Width<65536&&Height>=1&&Height<65536&&
             Math.Abs(Top)<131072&&Math.Abs(Left)<131072))throw new InvalidDataException();
        foreach(var tab in Tabs)tab.Check();
        if(Context==null||Context.Length>1048576)throw new InvalidDataException();
    }
 }
 internal partial class Workspace {
    readonly Terminal side=new Terminal();
    bool stacked;
    bool? railChoice;
    bool RailOpen {get{return Get<Border>("Connections").Visibility==Visibility.Visible;}}
    // When management is visible the tabs occupy the title area. Return
    // the original system caption to the terminal-only view.
    void SetupCaption(){
        foreach(var id in new[]{"Rail","Tabs","Tools","More","WindowControls"})
            WindowChrome.SetIsHitTestVisibleInChrome(Get<FrameworkElement>(id),true);
        ActionOn("MinimizeWindow",()=>w.WindowState=WindowState.Minimized);
        ActionOn("MaximizeWindow",()=>w.WindowState=w.WindowState==WindowState.Maximized?
            WindowState.Normal:WindowState.Maximized);
        ActionOn("CloseWindow",()=>w.Close());
        w.StateChanged+=delegate{UpdateCaption();};
    }
    void UpdateCaption(){
        bool combined=Get<Border>("HeaderBar").Visibility==Visibility.Visible;
        if(combined!=(WindowChrome.GetWindowChrome(w)!=null)){
            WindowChrome.SetWindowChrome(w,combined?new WindowChrome{
                CaptionHeight=36,ResizeBorderThickness=new Thickness(5),
                GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0),
                UseAeroCaptionButtons=false}:null);
        }
        bool max=w.WindowState==WindowState.Maximized;
        var button=Btn("MaximizeWindow");
        button.Content=max?"\uE923":"\uE922";button.ToolTip=max?"還原":"最大化";
        System.Windows.Automation.AutomationProperties.SetName(button,(string)button.ToolTip);
        ((FrameworkElement)w.Content).Margin=combined&&max?SystemParameters.WindowResizeBorderThickness:new Thickness(0);
    }
    void SetRail(bool open){
        Get<Border>("HeaderBar").Visibility=Get<Border>("FooterBar").Visibility=Vis(open||active==null);
        UpdateCaption();
        Get<ColumnDefinition>("RailCol").Width=new GridLength(open?248:0);
        Get<Border>("Connections").Visibility=Vis(open);
        Text("RailLabel").Text=open?"收起":"連線";
        Btn("Rail").ToolTip=(open?"收起":"展開")+"連線欄  Ctrl+Shift+B";
    }
    void ToggleRail(){
        bool open=!RailOpen;
        railChoice=active==null&&open?(bool?)null:open;
        SetRail(open);savedClosing=false;
        if(active!=null)Slot(active).Refocus();
    }
    bool Split {get{return side.Active!=null;}}
    Terminal Slot(Session t){return t!=null&&t==side.Active?side:pane;}
    void SetupLayout(){
        SetupCaption();
        Get<DockPanel>("FirstBox").Children.Add(pane);
        Get<DockPanel>("SecondBox").Children.Add(side);
        ActionOn("FirstTitle",delegate{Select(pane.Active);});
        ActionOn("SecondTitle",delegate{Select(side.Active);});
        Get<GridSplitter>("Grip").DragCompleted+=delegate{savedClosing=false;};
        ActionOn("Resume",Restore);
        ShowRestore();
        SetupFiles();
    }
    void Divide(bool vertical) {
        if(active==null || closing || Blocked(active))return;
        if(Split && stacked==vertical) {
            if(Blocked(pane.Active)||Blocked(side.Active))return;
            Terminal.Hide(active==side.Active?pane.Active:side.Active);
            side.Active=null;pane.Active=active;
        } else if(!Split){
            var other=tabs.FirstOrDefault(x=>x!=active);
            if(other==null){
                if(active.Target.NativeConfig){OpenConfigured(vertical);return;}
                try{
                    var site=Relaunch(active.Target);
                    if(!Ask("再連線一次到 "+Destination(site)+" 並分割畫面？"+(site.Linked?NativeNotice:"")))return;
                    other=new Session(site);tabs.Add(other);
                }
                catch(Exception e){Warn(e.Message);return;}
            }
            side.Active=other;
        }
        savedClosing=false;stacked=vertical;Arrange(.5);Present();
    }
    double Ratio(){
        var g=Get<Grid>("Panes");
        var a=stacked?g.RowDefinitions[0].Height:g.ColumnDefinitions[0].Width;
        var b=stacked?g.RowDefinitions[2].Height:g.ColumnDefinitions[2].Width;
        return Split?Math.Max(.1,Math.Min(.9,a.Value/(a.Value+b.Value))):.5;
    }
    void Arrange(double ratio){
        var g=Get<Grid>("Panes");
        var splitter=Get<GridSplitter>("Grip");
        var second=Get<DockPanel>("SecondBox");
        bool x=Split&&!stacked,y=Split&&stacked;
        for(int i=0;i<3;i++){
            var size=i==1?new GridLength(6):new GridLength(i==0?ratio:1-ratio,GridUnitType.Star);
            var normal=i==0?new GridLength(1,GridUnitType.Star):new GridLength(0);
            g.ColumnDefinitions[i].MinWidth=x&&i!=1?94:0;
            g.RowDefinitions[i].MinHeight=y&&i!=1?96:0;
            g.ColumnDefinitions[i].Width=x?size:normal;
            g.RowDefinitions[i].Height=y?size:normal;
        }
        Grid.SetRow(splitter,y?1:0);Grid.SetColumn(splitter,x?1:0);
        Grid.SetRow(second,y?2:0);Grid.SetColumn(second,x?2:0);
        splitter.ResizeDirection=stacked?GridResizeDirection.Rows:GridResizeDirection.Columns;
        splitter.Cursor=stacked?Cursors.SizeNS:Cursors.SizeWE;
        second.Visibility=splitter.Visibility=Btn("FirstTitle").Visibility=Vis(Split);
    }
    void Titles(){
        Get<StackPanel>("Tools").Visibility=Vis(active!=null);
        if(!Split)return;
        foreach(var slot in new[]{pane,side}){
            var t=slot.Active;
            var btn=Btn(slot==pane?"FirstTitle":"SecondTitle");
            btn.Content=Label((active==t?"●   ":"○   ")+Tag(t.Target)+"   ·   "+t.Target.Endpoint,t.Target.Production?"#FF948A":active==t?"#75E7C7":"#A7BBD2",12);
            btn.Background=ColorOf(active==t?"#1B3437":"#1A2535");btn.ToolTip=t.Target.Endpoint;
        }
    }
    void Present(){
        Get<ScrollViewer>("Landing").Visibility=Vis(active==null);
        Get<Grid>("Stage").Visibility=Vis(active!=null);
        SetRail(railChoice??(active==null));
        Titles();ShowFiles();
        if(active!=null){
            w.UpdateLayout();
            foreach(var slot in new[]{pane,side}.OrderBy(p=>p.Active==active)){
                var t=slot.Active;
                if(t!=null&&t.Handle!=IntPtr.Zero)t.Docked=slot.Dock(t,t==active);
            }
        }
        UpdateBar();RenderTabs();RefreshSites();
    }
    bool Select(Session t){
        if(closing||Blocked(active)||(t!=null&&!tabs.Contains(t)))return false;
        if(t!=null&&t!=pane.Active&&t!=side.Active){
            var host=Slot(active);
            if(Blocked(host.Active))return false;
            Terminal.Hide(host.Active);host.Active=t;
        }
        active=t;Present();return true;
    }
    void Removed(Session t){
        foreach(var doc in documents.Where(x=>x.Tab==t).ToArray())doc.View.Close();
        tabs.Remove(t);
        if(t==side.Active||t==pane.Active){
            if(t==pane.Active)pane.Active=side.Active??tabs.LastOrDefault();
            side.Active=null;
            if(active==t)active=pane.Active;
            Arrange(.5);
        }
        if(!closing)Present();
    }
    // Mouse capture keeps tab references inside this process. No shell data
    // object, cross-process data deserialization or clipboard is involved.
    Button held;
    Session dragging;
    Point start;
    Border marker;
    void ClearDrag(){
        if(marker!=null){marker.BorderThickness=new Thickness();marker=null;}
        var old=held;held=null;dragging=null;
        if(old!=null){old.ClearValue(Button.CursorProperty);if(old.IsMouseCaptured)old.ReleaseMouseCapture();}
    }
    static bool Inside(FrameworkElement el,Point screen){
        if(!el.IsVisible||PresentationSource.FromVisual(el)==null)return false;
        return new Rect(el.RenderSize).Contains(el.PointFromScreen(screen));
    }
    Workspace Destination(Point screen,out int at){
        if(marker!=null){marker.BorderThickness=new Thickness();marker=null;}
        at=-1;
        foreach(var win in windows.OrderByDescending(v=>v.w.IsActive)){
            if(win.closing||!Inside(win.w,screen))continue;
            if(!Inside(win.Get<ScrollViewer>("TabView"),screen))return win;
            var strip=win.Get<StackPanel>("Tabs");
            at=0;
            foreach(var row in strip.Children.OfType<Border>().Skip(1)){
                bool before=row.PointFromScreen(screen).X<row.ActualWidth/2;
                marker=row;
                if(before)break;
                at++;
            }
            if(marker!=null){
                marker.BorderBrush=ColorOf("#60E1BE");
                marker.BorderThickness=at>=win.tabs.Count?new Thickness(0,0,2,0):new Thickness(2,0,0,0);
            }
            return win;
        }
        return null;
    }
    void Track(Button button,Session t){
        button.PreviewMouseLeftButtonDown+=delegate(object o,MouseButtonEventArgs e){
            if(!t.Docked||closing)return;
            held=button;start=e.GetPosition(w);
        };
        button.LostMouseCapture+=delegate{if(held==button)ClearDrag();};
        button.PreviewMouseMove+=delegate(object o,MouseEventArgs e){
            if(held!=button||e.LeftButton!=MouseButtonState.Pressed||!button.IsMouseCaptured)return;
            Point p=e.GetPosition(w);
            if(dragging==null && Math.Abs(start.X-p.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(start.Y-p.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            dragging=t;button.Cursor=Cursors.SizeAll;int at;
            Destination(w.PointToScreen(p),out at);e.Handled=true;
        };
        button.PreviewMouseLeftButtonUp+=delegate(object o,MouseButtonEventArgs e){
            if(dragging!=t)return;
            e.Handled=true;int at;
            var dst=Destination(w.PointToScreen(e.GetPosition(w)),out at);
            ClearDrag();
            if(dst==null)Detach(t);
            else if(at>=0)Drop(t,dst,at);
        };
    }
    void Drop(Session t,Workspace dst,int at){
        if(!tabs.Contains(t)||closing||dst.closing||at<0||at>dst.tabs.Count)return;
        savedClosing=false;
        if(dst==this){
            if(tabs.IndexOf(t)<at)at--;
            tabs.Remove(t);tabs.Insert(at,t);RenderTabs();
        }else{
            Move(t,dst);
            if(dst.tabs.Remove(t)){dst.tabs.Insert(at,t);dst.RenderTabs();}
        }
    }

    static readonly XmlSerializer layouts=new XmlSerializer(typeof(List<WindowLayout>));
    static bool savedClosing;
    void ShowRestore(){Btn("Resume").Visibility=Vis(File.Exists(db.LayoutPath));}
    [System.Runtime.InteropServices.DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr MonitorFromRect(ref System.Drawing.Rectangle bounds,uint flags);
    static Rect MonitorArea(System.Windows.Forms.Screen screen){
        var r=screen.WorkingArea;
        // RECT stores right and bottom, not width and height.
        var rect=new System.Drawing.Rectangle(r.Left,r.Top,r.Right,r.Bottom);
        uint dx,dy;double factor=1;
        try{
            if(GetDpiForMonitor(MonitorFromRect(ref rect,2),0,out dx,out dy)==0&&dx>=48&&dx<=960)
                factor=96.0/dx;
        }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
        return new Rect(r.Left*factor,r.Top*factor,r.Width*factor,r.Height*factor);
    }
    static Rect FitLayout(WindowLayout item,Rect area,bool same){
        double width=Math.Min(item.Width,area.Width),height=Math.Min(item.Height,area.Height);
        double left=same?area.Left+item.OffsetX:item.Left,top=same?area.Top+item.OffsetY:item.Top;
        return new Rect(Math.Max(area.Left,Math.Min(left,area.Right-width)),
            Math.Max(area.Top,Math.Min(top,area.Bottom-height)),width,height);
    }
    WindowLayout Current(bool includeContext=true){
        // A native PuTTY Conf can include proxy, command and authentication
        // settings. Replaying only its host and port would change the route.
        var saved=tabs.Where(t=>!t.Target.NativeConfig).ToList();
        var first=saved.Contains(pane.Active)?pane.Active:saved.Contains(side.Active)?side.Active:saved.FirstOrDefault();
        var second=first==pane.Active&&saved.Contains(side.Active)?side.Active:null;
        var bounds=w.RestoreBounds;
        if(bounds.IsEmpty)bounds=new Rect(w.Left,w.Top,w.ActualWidth,w.ActualHeight);
        var monitor=System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(w).Handle);
        var area=MonitorArea(monitor);
        return new WindowLayout{
            Focused=w.IsActive,Context=includeContext?PackContext(saved):"",
            Display=monitor.DeviceName,OffsetX=bounds.Left-area.Left,OffsetY=bounds.Top-area.Top,
            Tabs=saved.Select(t=>t.Target.Copy()).ToList(),First=saved.IndexOf(first),Second=saved.IndexOf(second),
            Selected=saved.IndexOf(active==second&&second!=null?second:first),Stacked=stacked,Ratio=Ratio(),
            Left=bounds.Left,Top=bounds.Top,Width=bounds.Width,Height=bounds.Height,
            Maximized=w.WindowState==WindowState.Maximized,Rail=Get<ColumnDefinition>("RailCol").Width.Value>0
        };
    }
    static void Validate(List<WindowLayout> list){
        if(list==null||list.Count<1||list.Count>12||list.Sum(x=>x.Tabs.Count)>32)
            throw new InvalidDataException("工作區可保留 12 個視窗、共 32 個連線。");
        foreach(var item in list)item.Validate();
    }
    void Remember(bool auto){
        if(auto&&savedClosing)return;
        string path=db.LayoutPath,temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            var list=windows.Where(x=>!x.closing&&x.tabs.Count!=0).Select(x=>x.Current()).Where(x=>x.Tabs.Count!=0).ToList();
            if(list.Count==0&&windows.Any(x=>x.tabs.Any(t=>t.Target.NativeConfig))){
                if(!auto)Warn("請先在完整 PuTTY 設定中儲存具名 SSH 站台。未儲存的臨時設定無法還原。");
                return;
            }
            Validate(list);Directory.CreateDirectory(Path.GetDirectoryName(path));
            using(var stream=File.Create(temp))layouts.Serialize(stream,list);
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            savedClosing=auto;
            foreach(var v in windows)v.ShowRestore();
            if(!auto)Text("Status").Text="已儲存工作區   ·   "+list.Count+" 個視窗，"+list.Sum(x=>x.Tabs.Count)+" 個分頁";
        }catch(Exception e){Warn("無法記住工作區。\n"+e.Message);}
        finally{try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}}
    }
    static List<WindowLayout> Saved(){
        var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4194304};
        using(var reader=XmlReader.Create(db.LayoutPath,settings)){
            var result=(List<WindowLayout>)layouts.Deserialize(reader);Validate(result);return result;
        }
    }
    void Restore(){
        try{
            var items=Saved();
            ResolveLayouts(items,false);
            string targets=DescribeRestore(items);
            if(items.SelectMany(x=>x.Tabs).Any(x=>x.Linked))targets+=NativeNotice;
            if(!Ask("還原 "+items.Count+" 個視窗並重新登入下列 SSH 連線？\n自動貼圖將改為首次確認。\n\n"+targets))return;
            ApplyLayouts(items);
        }catch(Exception e){Warn("無法完整還原工作區。\n"+e.Message);}
    }
    void ApplyLayouts(List<WindowLayout> items,Queue<SessionPlan> plans=null,bool forward=false){
        Validate(items);
        if(plans!=null&&plans.Count!=items.Sum(i=>i.Tabs.Count))throw new InvalidDataException();
        var groups=items.Select(i=>plans==null?UnpackContext(i):i.Tabs.Select(s=>plans.Dequeue()).ToList()).ToList();
        if(plans!=null)for(int i=0;i<items.Count;i++)for(int j=0;j<groups[i].Count;j++){
            CheckPlan(groups[i][j]);
            if(!MatchesSite(items[i].Tabs[j],groups[i][j]))throw new IOException("專案連線路徑已變更。");
        }
        Workspace focused=null;
        foreach(var item in items){
            var v=tabs.Count==0&&!closing?this:OpenWindow();
            if(item.Focused)focused=v;
            var group=groups[items.IndexOf(item)];
            var display=System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==item.Display);
            var bounds=FitLayout(item,display==null?SystemParameters.WorkArea:MonitorArea(display),display!=null);
            var win=v.w;
            win.WindowState=WindowState.Normal;
            win.Width=bounds.Width;win.Height=bounds.Height;
            win.Left=bounds.Left;win.Top=bounds.Top;
            if(item.Maximized)win.WindowState=WindowState.Maximized;
            v.railChoice=item.Rail;
            try{
                int index=0;
                foreach(var saved in item.Tabs){
                    var site=saved.Copy();if(site.Paste==2)site.Paste=1;
                    var plan=group[index++];
                    if(plan!=null&&!MatchesSite(site,plan))plan=null;
                    if(plan!=null&&site.RememberLocation)site.ReturnPoint=plan.Point;
                    var tab=new Session(site);v.tabs.Add(tab);
                    if(plan!=null)ApplyContext(tab,plan,forward);
                }
            }catch{
                if(v.tabs.Count>0)v.Select(v.tabs[0]);
                throw;
            }
            v.pane.Active=v.tabs[item.First];
            v.side.Active=item.Second<0?null:v.tabs[item.Second];
            v.active=v.tabs[item.Selected];
            v.stacked=item.Stacked;v.Arrange(item.Ratio);v.Present();
        }
        if(focused!=null)focused.w.Activate();
        savedClosing=false;
    }
 }
}
