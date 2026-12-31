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

    Site draft=new Site();
    static readonly string[] accents={"#68E0BF","#85B6FF","#EDAE76","#D2A0FB","#FF9090","#D6DC7B"};
    static string Accent(Site site){return site.Production?"#FF8678":accents[site.Accent];}
    static string Tag(Site s){return (s.Production?"正式機   ":"")+s.Name;}
    Window Sheet(string title,double width=610,double height=480,Func<bool> escape=null){
        var area=w.IsLoaded?MonitorArea(System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(w).Handle)):SystemParameters.WorkArea;
        var d=new Window{Owner=w,Title=title,Width=Math.Min(width,area.Width),
            Height=Math.Min(height,area.Height),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            FontFamily=w.FontFamily,FontSize=14,Background=ColorOf("#131C28"),Foreground=ColorOf("#DFEAF6"),
            ShowInTaskbar=false,MinHeight=270,MinWidth=390,UseLayoutRounding=true};
        d.Resources.MergedDictionaries.Add(w.Resources);
        d.SourceInitialized+=delegate{int mode=1;Terminal.DwmSetWindowAttribute(new WindowInteropHelper(d).Handle,20,ref mode,4);};
        d.PreviewKeyDown+=delegate(object o,KeyEventArgs e){
            if(e.Key!=Key.Escape)return;
            if(escape!=null&&escape())e.Handled=true;
            else d.Close();
        };
        return d;
    }
    static Button Link(string title,Action click,bool primary=false){
        var b=new Button{Content=title,Padding=new Thickness(15,9,15,9),Margin=new Thickness(0,3,6,3),
            Foreground=ColorOf(primary?"#062B25":"#D8E7F6"),Background=ColorOf(primary?"#60E1BE":"#253447")};
        b.Click+=delegate{click();};return b;
    }
    static TextBlock Info(string text,string color="#A2B7D1"){
        var label=Label(text,color,13);label.TextWrapping=TextWrapping.Wrap;label.LineHeight=21;
        label.Margin=new Thickness(0,6,0,9);return label;
    }
    static StackPanel Page(string title,string note){
        var box=new StackPanel{Margin=new Thickness(4,0,8,0)};
        box.Children.Add(Label(title,"#F2F6FC",21));box.Children.Add(Info(note));return box;
    }
    static void Add(Panel p,string caption,FrameworkElement elem){
        if(caption!=""){var title=Label(caption,"#BDD1E8",13);title.Margin=new Thickness(0,10,0,6);p.Children.Add(title);}
        p.Children.Add(elem);
    }
    static ComboBox Choice(Panel p,string name,string[] values,int value){
        var box=new ComboBox{ItemsSource=values,SelectedIndex=value,Height=38};Add(p,name,box);return box;
    }
    static CheckBox Flag(Panel p,string name,bool value){
        var b=new CheckBox{Content=name,Foreground=ColorOf("#D5E2F4"),IsChecked=value,Margin=new Thickness(0,14,0,4)};
        p.Children.Add(b);return b;
    }
    static TextBox Input(Panel p,string name,string value,int max=256){
        var box=new TextBox{Text=value,MaxLength=max,Height=38,FontSize=14};Add(p,name,box);return box;
    }
    static StackPanel Footer(DockPanel root){
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);return actions;
    }
    static DockPanel Body(Window dialog){
        var root=new DockPanel{Margin=new Thickness(22,20,16,16)};dialog.Content=root;return root;
    }
    static ScrollViewer Scroll(UIElement content){return new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};}
    static void Pages(DockPanel root,string[] names,params StackPanel[] pages){
        var nav=new StackPanel{Width=148,Margin=new Thickness(0,0,20,0)};
        DockPanel.SetDock(nav,Dock.Left);root.Children.Add(nav);
        var page=Scroll(pages[0]);root.Children.Add(page);
        var buttons=new List<Button>();
        Action<int> choose=i=>{
            page.Content=pages[i];page.ScrollToTop();
            for(int k=0;k<buttons.Count;k++){
                buttons[k].Background=ColorOf(k==i?"#20403E":"Transparent");
                buttons[k].Foreground=ColorOf(k==i?"#7EE8CA":"#AFC1D6");
            }
        };
        for(int i=0;i<names.Length;i++){
            int id=i;var button=Link(names[i],()=>choose(id));button.HorizontalContentAlignment=HorizontalAlignment.Left;
            buttons.Add(button);nav.Children.Add(button);
        }
        choose(0);
    }
    void ShowSummary(){
        var s=draft;
        var summary=new List<string>();
        if(s.Linked)summary.Add("連線設定由 PuTTY 管理");
        if(s.Production)summary.Add("正式機");
        if(s.Group!="")summary.Add(s.Group);
        if(s.KeyFile!="")summary.Add("PPK");
        if(!String.IsNullOrEmpty(s.Via))summary.Add("經 "+s.Via);
        if(s.Follow)summary.Add("跟隨目錄");
        if(s.Retry)summary.Add("自動重連");
        if(s.Paste>0&&s.PreviewImage)summary.Add("預覽貼圖");
        else if(s.Paste==2)summary.Add("自動貼圖");
        Text("Summary").Text=String.Join("   ·   ",summary);
        Text("Summary").Foreground=ColorOf(s.Production?"#FF948A":"#93AFC5");
    }
    void Advanced(){
        var d=Sheet("進階設定   ·   "+Text("Heading").Text,730,536);
        var root=Body(d);var foot=Footer(root);
        var s=draft.Copy();
        var connection=Page("連線與登入",s.Linked?"連線、驗證、終端外觀與方向鍵沿用原生站台。":"設定會套用到下一次連線。按「儲存站台」可保留這些偏好。");
        var hosts=new[]{"直接連線"}.Concat(db.All.Where(x=>x!=editing&&!x.Linked).Select(x=>x.Name)).ToArray();
        if(s.Linked)connection.Children.Add(Link("完整 PuTTY 設定…",delegate{d.Close();OpenProfile(draft);}));
        var via=Choice(connection,"SSH 跳板站台  ·  可串接四層",hosts,s.Via==""?0:Array.IndexOf(hosts,s.Via));
        var follow=Choice(connection,"工作目錄",new[]{"SFTP 登入家目錄","Shell · OSC 7","固定在 SFTP 目錄"},
            s.PaneMode==3?2:s.Follow?1:0);
        var hover=Flag(connection,"Ctrl 懸停預覽  ·  允許讀取目前遠端目錄的檔案",s.Hover);
        var key=Input(connection,"PuTTY 私鑰  ·  可留空",s.KeyFile,1000);
        var pickKey=Link("選擇 .ppk",delegate{
            var file=new OpenFileDialog{Title="選擇本機私鑰",Filter="PuTTY 私鑰|*.ppk",CheckFileExists=true};
            if(file.ShowDialog(d)==true)key.Text=file.FileName;
        });connection.Children.Add(pickKey);
        var agent=Flag(connection,"允許使用 Pageant 中的金鑰登入",s.Agent);
        var retry=Flag(connection,"網路中斷後持續重連，最長間隔 60 秒",s.Retry);
        var restorePorts=Flag(connection,"重連成功後重新建立已確認的轉送（需指定登入帳號）",s.RestorePorts);
        var remember=Flag(connection,"記住 Shell 目錄或目前 tmux，還原與重連時接回",s.RememberLocation);
        var tmuxName=Input(connection,"指定現有 tmux Session（選填，優先於記憶位置）",s.TmuxSession,64);
        connection.Children.Add(Info("需指定帳號、Linux 與 Python 3。記住位置會定期查詢此連線。原生啟動指令優先。不建立或強制切離 tmux。"));
        connection.Children.Add(Info("不保存密碼或私鑰內容。重連仍會驗證主機，必要時會要求重新登入。"));
        var group=Page("站台與分頁","可依專案分組，收藏的站台會排在最上面。");
        var folder=Input(group,"群組",s.Group,48);
        var fav=Flag(group,"加入收藏",s.Favorite);
        var prod=Flag(group,"正式機  ·  醒目標記並在連線前確認",s.Production);
        var color=Choice(group,"分頁顏色",new[]{"薄荷綠","天空藍","橙色","紫色","珊瑚紅","檸檬黃"},s.Accent);
        var sample=Info("●   "+Text("Heading").Text,Accent(s));group.Children.Add(sample);
        color.SelectionChanged+=delegate{sample.Foreground=ColorOf(accents[color.SelectedIndex]);};
        var style=Page("終端外觀",s.Linked?"字型與配色由 PuTTY 站台管理。":"字型與顏色只影響目前站台。視窗透明度跟隨選取的分頁。");
        var font=Choice(style,"等寬字型",new[]{"Consolas","Cascadia Mono","Lucida Console","Courier New"},s.Font);
        var size=Choice(style,"字級",Enumerable.Range(8,25).Select(x=>x+" pt").ToArray(),s.TextSize-8);
        var gap=Choice(style,"額外行距",Enumerable.Range(0,7).Select(x=>x==0?"預設":x+" px（以 96 DPI 計）").ToArray(),s.LineGap);
        var theme=Choice(style,"終端配色",new[]{"午夜藍","白晝","綠磷光","暖琥珀","高對比黑","深海藍"},s.Theme);
        var fade=new Slider{Minimum=70,Maximum=100,TickFrequency=5,IsSnapToTickEnabled=true,Value=s.Opacity};
        Add(style,"視窗不透明度  ·  70% 至 100%",fade);
        var highlight=Flag(style,"標示 ERROR、WARNING、IPv4 和路徑",s.Highlight);
        var words=Input(style,"其他高亮字詞  ·  區分大小寫，例 PASS,TODO,BUILD",s.HighlightWords,395);
        style.Children.Add(Info("僅改變未上色的一般輸出。保留遠端配色及全螢幕程式畫面。"));
        var keys=Page("指令與快捷鍵","終端中按 Ctrl + Shift + P 叫出管理選單，按 Esc 返回。");
        var arrows=Choice(keys,"Shift／Ctrl／Alt ＋ 方向鍵",new[]{"xterm  ·  保留組合鍵","PuTTY 傳統模式  ·  Ctrl 切換游標模式"},s.LegacyArrows?1:0);
        if(!s.Linked)keys.Children.Add(Info("預設保留 Shift ＋ ← 等組合鍵。傳統模式下，Shift ＋ ← 與 ← 相同。"));
        keys.Children.Add(Info("Ctrl + Shift + 1 到 6 可預覽並填入常用指令，不自動送出。請勿儲存密碼。"));
        var snippets=Input(keys,"常用指令  ·  最多六行",s.Snippets,12000);
        snippets.Height=164;snippets.AcceptsReturn=true;snippets.FontFamily=new FontFamily("Consolas");snippets.TextWrapping=TextWrapping.NoWrap;
        var space=Flag(keys,"將 Ctrl + Shift + Space 留給遠端程式",s.PassSpace);
        var studioKeys=Flag(keys,"將 Ctrl + Shift + E 留給遠端",s.PassStudio);
        keys.Children.Add(Link("逐項設定快捷鍵…",delegate{
            s.PassStudio=studioKeys.IsChecked==true;s.PassSpace=space.IsChecked==true;
            KeyGuide(d,s,false);studioKeys.IsChecked=s.PassStudio;space.IsChecked=s.PassSpace;
        }));
        var pickMenu=Flag(keys,"選字後顯示浮動選單",s.SelectionMenu);
        var marks=Input(keys,"目錄書籤  ·  每行一個絕對路徑",s.Bookmarks,4096);
        marks.Height=100;marks.AcceptsReturn=true;marks.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var find=Flag(keys,"將 Ctrl + F 改為搜尋終端  ·  預設 Ctrl + Shift + F",s.CtrlFind);
        var notice=Flag(keys,"收到終端響鈴時顯示 Windows 通知",s.Notify);
        keys.Children.Add(Info(@"在長時間工作的指令後加上  ; printf '\a'  即可在結束時通知。"));
        var images=Page("貼圖與清理","Ctrl + V 貼圖後只會填入遠端路徑。文字使用 Shift + Insert，含換行會再次確認。");
        var paste=Choice(images,"貼圖策略",imageOptions,s.Paste);
        var destination=Choice(images,"貼圖位置",new[]{"跟隨 tmux 作用中窗格  ·  一般 Shell 使用 /tmp","固定 /tmp","自訂目錄"},
            s.FollowImage?0:s.ImageDir=="/tmp"?1:2);
        var custom=new StackPanel();images.Children.Add(custom);
        var path=Input(custom,"已存在的遠端圖片目錄",s.ImageDir,220);
        Action showPath=()=>custom.Visibility=destination.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;
        destination.SelectionChanged+=delegate{showPath();};showPath();
        var preview=Flag(images,"每次預覽，可框選裁切及縮圖",s.Preview);
        var expire=Choice(images,"自動刪除本次連線上傳的圖片",new[]{"不自動清理","10 分鐘後","1 小時後","24 小時後"},s.Expire);
        images.Children.Add(Info("使用自訂目錄或清理功能會先預覽。清理只在原連線仍開啟時執行，不會掃描目錄或刪除其他檔案。"));
        if(s.Linked){
            pickKey.Visibility=agent.Visibility=Visibility.Collapsed;
            // Hide both the input and its label for PuTTY-owned options.
            foreach(var field in new Control[]{via,key,font,size,theme,arrows,paste}){
                var panel=(Panel)field.Parent;
                panel.Children[panel.Children.IndexOf(field)-1].Visibility=Visibility.Collapsed;
                field.Visibility=Visibility.Collapsed;
            }
        }
        Pages(root,new[]{"連線與登入","站台與分頁","終端外觀","貼圖與清理","指令與快捷鍵"},connection,group,style,images,keys);
        foot.Children.Add(Link("取消",()=>d.Close()));
        foot.Children.Add(Link("套用",delegate{
            s.Group=folder.Text.Trim();s.Favorite=fav.IsChecked==true;s.Production=prod.IsChecked==true;
            s.Accent=color.SelectedIndex;s.KeyFile=key.Text.Trim();s.Agent=agent.IsChecked==true;s.Retry=retry.IsChecked==true;s.RestorePorts=restorePorts.IsChecked==true;
            s.RememberLocation=remember.IsChecked==true;s.TmuxSession=tmuxName.Text.Trim();
            s.Highlight=highlight.IsChecked==true;s.HighlightWords=String.Join(",",words.Text.Split(',').Select(x=>x.Trim()));
            s.Font=font.SelectedIndex;s.TextSize=size.SelectedIndex+8;s.LineGap=gap.SelectedIndex;s.Theme=theme.SelectedIndex;s.Opacity=(int)fade.Value;
            s.PassStudio=studioKeys.IsChecked==true;s.SelectionMenu=pickMenu.IsChecked==true;s.PassSpace=space.IsChecked==true;s.Bookmarks=marks.Text.Replace("\r\n","\n").TrimEnd();
            s.LegacyArrows=arrows.SelectedIndex==1;s.CtrlFind=find.IsChecked==true;s.Snippets=snippets.Text.Replace("\r\n","\n").TrimEnd();s.Notify=notice.IsChecked==true;
            s.FixedImageDir=destination.SelectedIndex!=0;
            s.ImageDir=destination.SelectedIndex==2?path.Text.Trim().TrimEnd('/'):"/tmp";
            s.Expire=expire.SelectedIndex;s.Preview=preview.IsChecked==true;
            if(via.SelectedIndex<0){MessageBox.Show(d,"請確認跳板站台。");return;}
            s.Via=via.SelectedIndex==0?"":hosts[via.SelectedIndex];
            s.Follow=follow.SelectedIndex==1;s.PaneMode=follow.SelectedIndex==2?3:0;s.Hover=hover.IsChecked==true;
            try{s.CheckExtras();Workspace.Route(s,db.All);}catch(Exception ex){MessageBox.Show(d,ex.Message);return;}
            s.Paste=s.Via!=draft.Via&&paste.SelectedIndex==2?1:paste.SelectedIndex;draft=s;
            ShowSummary();Note("已套用。儲存站台後，下次連線會沿用這些設定。",true);d.Close();
        },true));
        d.ShowDialog();
    }
    void SiteMenu(Button b,Site s){
        var menu=new ContextMenu();
        Menu(menu,s.Favorite?"取消收藏":"加入收藏",delegate{
            try{var v=s.Copy();v.Favorite=!s.Favorite;db.Update(db.All.Contains(s)?s:null,v);
                foreach(var a in windows){if(a.editing==s){a.editing=v;a.draft.Favorite=v.Favorite;}a.RefreshSites();}}
            catch(Exception e){Warn(e.Message);}
        });
        if(s.Linked){
            Menu(menu,"完整 PuTTY 設定…",()=>OpenProfile(s));
            if(StoredSite(s)!=null)Menu(menu,"只清除工作台偏好…",()=>ForgetPreferences(s));
            Menu(menu,"刪除 PuTTY 站台…",()=>DeleteNative(s));
        }
        else if(s.Via=="")Menu(menu,"轉為 PuTTY 站台…",()=>ShareSite(s));
        Menu(menu,"編輯進階設定",delegate{Edit(s);if(active==null)Advanced();});
        menu.PlacementTarget=b;menu.IsOpen=true;
    }
 }
}
