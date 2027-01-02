using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {
 public sealed class SavedNotice {
    public string Title,Text,Origin;
    public DateTime When;
    public bool Read;
 }
 internal partial class Workspace {
    sealed class Notice {
        internal LogAnchor Anchor;
        internal Action<Workspace,Session> Open,Download;
        internal string Origin;
        internal bool Archived;
        internal string Title,Text;
        internal DateTime When;
        internal WeakReference Target;
        internal int Epoch;
        internal bool Read;
        internal Session Tab {
            get{var t=Target==null?null:Target.Target as Session;return t!=null&&Live(t,Epoch)?t:null;}
        }
    }
    static readonly List<Notice> inbox=new List<Notice>();
    static bool muted;
    static event Action InboxChanged;
    static int Unread {get{return inbox.Count(n=>!n.Read);}}
    static DispatcherTimer noticeSave;
    static bool noticeDirty,noticeError;
    static void RestoreNotices(){
        try{
            foreach(var n in HistoryRead<SavedNotice>("NoticeHistory",null).Take(100))
                inbox.Add(new Notice{Title=n.Title,Text=n.Text,Origin=n.Origin,Read=n.Read,When=n.When,Archived=true});
        }catch(Exception){noticeError=true;}
    }
    static SavedNotice Summary(Notice n){
        string text=n.Text??"";
        return new SavedNotice{Title=n.Title,Text=text.Substring(0,Math.Min(512,text.Length)),Origin=n.Origin,When=n.When,Read=n.Read};
    }
    static void SaveNotices(){
        if(noticeSave!=null)noticeSave.Stop();
        if(!noticeDirty)return;
        try{
            HistoryWrite("NoticeHistory",null,inbox.Select(Summary));
            noticeDirty=noticeError=false;
        }catch(Exception){noticeError=true;}
    }
    static bool Groupable(Notice a,Notice b){
        return a.Title==b.Title&&a.Origin==b.Origin&&a.Archived==b.Archived&&a.Epoch==b.Epoch&&
            (a.Archived||Object.ReferenceEquals(a.Target==null?null:a.Target.Target,b.Target==null?null:b.Target.Target))&&
            (a.When-b.When).Duration()<=TimeSpan.FromSeconds(30);
    }
    static List<List<Notice>> NoticeGroups(bool expanded){
        var groups=new List<List<Notice>>();
        foreach(var n in inbox){
            var group=expanded?null:groups.FirstOrDefault(g=>Groupable(g[0],n));
            if(group==null)groups.Add(new List<Notice>{n});else group.Add(n);
        }
        return groups;
    }
    static void MarkNotices(){
        if(db!=null){
            noticeDirty=true;
            if(noticeSave==null){
                noticeSave=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
                noticeSave.Tick+=delegate{SaveNotices();};
            }
            if(!noticeSave.IsEnabled)noticeSave.Start();
        }
        foreach(var v in windows)if(!v.closing)v.UpdateTitle();
        if(InboxChanged!=null)InboxChanged();
    }
    void UpdateTitle(){
        string prefix=Unread==0?"":"● "+Unread+"    ";
        if(active!=null&&active.Picks.Count>0)prefix+="已選取 "+active.Picks.Count+" 項    ";
        var s=active==null?null:active.Target;
        w.Title=prefix+(s==null?"PuTTY Workstation   —   "+number:
            (active.Retrying?(active.RetryPaused?"[已暫停重連]  ":"[重連中]  "):"")+(active.RemotePriority?"[遠端按鍵]  ":"")+
            (active.LocalMouse?"[本機滑鼠]  ":"")+Tag(s)+(tabs.Count>1?"  ["+(tabs.IndexOf(active)+1)+"/"+tabs.Count+"]":"")+"  —  PuTTY");
    }
    static void RecordNotice(string title,string text,Session t){
        PostNotice(title,text,t,null);
    }
    static Notice PostNotice(string title,string text,Session t,LogAnchor anchor,Action<Workspace,Session> open=null,Action<Workspace,Session> download=null){
        var item=new Notice{Title=title,Text=text,When=DateTime.Now,Anchor=anchor,Open=open,Download=download,
            Origin=LocalId(Receipt.SiteKey(t)+"\n"+(anchor==null?"":anchor.Path)),
            Target=t==null?null:new WeakReference(t),Epoch=t==null?0:t.Epoch};
        inbox.Insert(0,item);
        if(inbox.Count>100)inbox.RemoveAt(100);
        MarkNotices();return item;
    }
    void Notifications(){
        if(locked||closing)return;
        var d=Sheet("通知中心",780,515);var root=Body(d);
        var top=new DockPanel{Margin=new Thickness(0,0,0,14)};DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var quiet=PeekAction("",delegate{});DockPanel.SetDock(quiet,Dock.Right);top.Children.Add(quiet);
        var title=Label("通知中心","#E9F2FF",21);top.Children.Add(title);
        var foot=Footer(root);
        var list=new ListBox{Background=ColorOf("#0E1722"),BorderThickness=new Thickness(0),ItemContainerStyle=PreviewItemStyle()};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        var note=Info("保留最近 100 筆。雙擊通知可跳轉。");DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        root.Children.Add(list);
        Func<Notice> selected=()=>list.SelectedItem==null?null:(Notice)((ListBoxItem)list.SelectedItem).Tag;
        var go=PeekAction("開啟工作",delegate{});
        var download=PeekAction("下載產物",delegate{});
        var expand=PeekAction("逐筆顯示",delegate{});
        bool expanded=false;
        Action buttons=delegate{
            var n=selected();bool live=n!=null&&n.Tab!=null;
            go.IsEnabled=n!=null;
            go.Content=!live?"查看摘要":n.Anchor!=null?"跳至命中行":n.Download!=null?"查看產物":n.Open!=null?"查看結果":"開啟工作";
            download.Visibility=Vis(live&&n.Download!=null);
        };
        Action render=delegate{
            var before=selected();list.Items.Clear();
            quiet.Content=muted?"解除勿擾":"開啟勿擾";
            title.Text="通知中心    ·    "+Unread+" 則未讀";
            foreach(var group in NoticeGroups(expanded)){
                var item=group[0];bool read=group.All(x=>x.Read);
                string count=group.Count>1?"    × "+group.Count:"";
                var line=new StackPanel{Margin=new Thickness(12,8,10,8)};
                line.Children.Add(Label((read?"":"●   ")+item.Title+count,read?"#C4D1E3":"#72E0C5",15));
                line.Children.Add(Label(item.When.ToString("MM/dd HH:mm:ss")+"    ·    "+item.Text,"#A7BBD4",13));
                var view=new ListBoxItem{Content=line,Tag=item};list.Items.Add(view);
                if(group.Contains(before))list.SelectedItem=view;
            }
            if(list.SelectedItem==null&&list.Items.Count>0)list.SelectedIndex=0;
            if(inbox.Count==0)note.Text="目前沒有通知。執行指令前，可從「工具」選擇「為目前指令加上完成通知」。";
            else note.Text=noticeError?"無法讀寫通知歷史。":muted?"勿擾中，仍會保留紀錄和未讀數量。":
                expanded?"依時間逐筆顯示。歷史通知只供查閱。":"30 秒內同來源同類通知合併，按鈕作用於最新一筆。保留最近 100 筆。";
            buttons();
        };
        list.SelectionChanged+=delegate{buttons();};
        expand.Click+=delegate{expanded=!expanded;expand.Content=expanded?"合併顯示":"逐筆顯示";render();};
        download.Click+=delegate{
            var n=selected();var t=n==null?null:n.Tab;
            if(t==null||n.Download==null||locked)return;
            var host=windows.FirstOrDefault(v=>v.tabs.Contains(t)&&!v.closing);
            if(host==null)return;
            d.Close();if(n.Tab!=t||!JumpTab(t))return;
            n.Read=true;MarkNotices();n.Download(host,t);
        };
        Action open=delegate{
            var n=selected();if(n==null||locked)return;
            n.Read=true;MarkNotices();
            var t=n.Tab;if(t==null){MessageBox.Show(d,n.Text,n.Title,MessageBoxButton.OK,MessageBoxImage.Information);return;}
            d.Close();if(n.Anchor!=null||n.Open!=null)OpenNotice(n);else JumpTab(t);
        };
        go.Click+=delegate{open();};
        list.MouseDoubleClick+=delegate(object o,MouseButtonEventArgs e){
            if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem)open();
        };
        list.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;open();}};
        quiet.Click+=delegate{muted=!muted;MarkNotices();};
        foot.Children.Add(PeekAction("全部已讀",()=>{foreach(var n in inbox)n.Read=true;MarkNotices();}));
        foot.Children.Add(PeekAction("清除已讀",()=>{inbox.RemoveAll(n=>n.Read);MarkNotices();}));
        foot.Children.Add(expand);foot.Children.Add(download);foot.Children.Add(go);foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        InboxChanged+=render;
        try{render();d.ShowDialog();}finally{InboxChanged-=render;}
    }
 }
}
