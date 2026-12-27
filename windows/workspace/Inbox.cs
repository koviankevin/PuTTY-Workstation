using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    sealed class Notice {
        internal string Title,Text,Key;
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
    static void MarkNotices(){
        foreach(var v in windows)if(!v.closing)v.UpdateTitle();
        if(InboxChanged!=null)InboxChanged();
    }
    void UpdateTitle(){
        string prefix=Unread==0?"":"● "+Unread+"    ";
        var s=active==null?null:active.Target;
        w.Title=prefix+(s==null?"PuTTY Workstation   —   "+number:
            (active.Retrying?"[重連中]  ":"")+Tag(s)+(tabs.Count>1?"  ["+(tabs.IndexOf(active)+1)+"/"+tabs.Count+"]":"")+"  —  PuTTY");
    }
    static void RecordNotice(string title,string text,Session t,string key){
        inbox.Insert(0,new Notice{Title=title,Text=text,Key=key,When=DateTime.Now,
            Target=t==null?null:new WeakReference(t),Epoch=t==null?0:t.Epoch});
        if(inbox.Count>100)inbox.RemoveAt(100);
        MarkNotices();
    }
    void Notifications(){
        if(locked||closing)return;
        var d=Sheet("通知中心",680,500);var root=Body(d);
        var top=new DockPanel{Margin=new Thickness(0,0,0,14)};DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var quiet=PeekAction("",delegate{});DockPanel.SetDock(quiet,Dock.Right);top.Children.Add(quiet);
        var title=Label("通知中心","#E9F2FF",21);top.Children.Add(title);
        var foot=Footer(root);
        var list=new ListBox{Background=ColorOf("#0E1722"),BorderThickness=new Thickness(0),ItemContainerStyle=PreviewItemStyle()};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        var note=Info("僅保留本次開啟程式期間最近 100 筆。雙擊通知可跳轉。");DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        root.Children.Add(list);
        Func<Notice> selected=()=>list.SelectedItem==null?null:(Notice)((ListBoxItem)list.SelectedItem).Tag;
        var go=PeekAction("開啟工作",delegate{});
        Action render=delegate{
            var before=selected();list.Items.Clear();
            quiet.Content=muted?"解除勿擾":"開啟勿擾";
            title.Text="通知中心    ·    "+Unread+" 則未讀";
            foreach(var item in inbox){
                var line=new StackPanel{Margin=new Thickness(12,8,10,8)};
                line.Children.Add(Label((item.Read?"":"●   ")+item.Title,item.Read?"#C4D1E3":"#72E0C5",15));
                line.Children.Add(Label(item.When.ToString("HH:mm:ss")+"    ·    "+item.Text,"#A7BBD4",13));
                var view=new ListBoxItem{Content=line,Tag=item};list.Items.Add(view);
                if(item==before)list.SelectedItem=view;
            }
            if(list.SelectedItem==null&&list.Items.Count>0)list.SelectedIndex=0;
            if(inbox.Count==0)note.Text="目前沒有通知。開啟工作通知後，事件會顯示在這裡。";
            else note.Text=muted?"勿擾中，仍會保留紀錄和未讀數量。":"雙擊通知可跳轉。本次使用期間最多保留 100 筆。";
            go.IsEnabled=selected()!=null&&selected().Tab!=null;
        };
        list.SelectionChanged+=delegate{go.IsEnabled=selected()!=null&&selected().Tab!=null;};
        Action open=delegate{
            var n=selected();if(n==null||locked)return;
            n.Read=true;MarkNotices();
            var t=n.Tab;if(t==null){note.Text="來源已關閉或重新連線。";return;}
            if(n.Key==null){d.Close();JumpTab(t);return;}
            if(MessageBox.Show(d,"更新 "+t.Target.Endpoint+" 的 AI 狀態並開啟這項工作？","通知中心",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes||n.Tab!=t)return;
            d.Close();ShowAi(new[]{t},true,false,n.Key);
        };
        go.Click+=delegate{open();};
        list.MouseDoubleClick+=delegate(object o,MouseButtonEventArgs e){
            if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem)open();
        };
        list.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;open();}};
        quiet.Click+=delegate{muted=!muted;MarkNotices();};
        foot.Children.Add(PeekAction("全部已讀",()=>{foreach(var n in inbox)n.Read=true;MarkNotices();}));
        foot.Children.Add(PeekAction("清除已讀",()=>{inbox.RemoveAll(n=>n.Read);MarkNotices();}));
        foot.Children.Add(go);foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        InboxChanged+=render;
        try{render();d.ShowDialog();}finally{InboxChanged-=render;}
    }
 }
}
