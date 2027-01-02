using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    // Each document keeps its own viewer, scroll position and cancellation
    // lifecycle. Only the selected one is visible or polls a log.
    sealed class Document {
        internal Window View;
        internal Session Tab;
        internal string Path;
        internal StackPanel Strip;
        internal ScrollViewer Header;
        internal Func<PreviewPlan> State;
        internal Action Feed;
        internal Func<bool> IsFollowing;
    }
    readonly List<Document> documents=new List<Document>();
    Document currentDocument;
    void RenderDocuments(){
        foreach(var doc in documents){
            doc.Header.Visibility=Vis(documents.Count>1);
            doc.Strip.Children.Clear();
            if(documents.Count<=1)continue;
            foreach(var entry in documents){
                var title=Path.GetFileName(entry.Path);
                if(documents.Count(x=>Path.GetFileName(x.Path)==title)>1)title=entry.Tab.Target.Name+"  ·  "+title;
                var button=PeekAction(title,()=>SelectDocument(entry));
                button.ToolTip=entry.Tab.Target.Endpoint+"\n"+entry.Path;button.MaxWidth=238;
                if(entry==doc)button.Background=ColorOf("#206653");
                button.PreviewMouseDown+=(o,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;entry.View.Close();}};
                doc.Strip.Children.Add(button);
                if(doc==entry)doc.View.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(button.IsVisible)button.BringIntoView();}));
            }
        }
    }
    void SelectDocument(Document doc){
        if(locked||closing||!documents.Contains(doc))return;
        var old=currentDocument;
        if(old!=null&&old!=doc){
            var bounds=old.View.RestoreBounds;
            if(!bounds.IsEmpty){
                doc.View.WindowStartupLocation=WindowStartupLocation.Manual;
                doc.View.WindowState=WindowState.Normal;
                doc.View.Left=bounds.Left;doc.View.Top=bounds.Top;
                doc.View.Width=bounds.Width;doc.View.Height=bounds.Height;
                if(old.View.WindowState==WindowState.Maximized)doc.View.WindowState=WindowState.Maximized;
            }
            old.View.Hide();
        }
        currentDocument=doc;
        if(doc.View.WindowState==WindowState.Minimized)doc.View.WindowState=WindowState.Normal;
        doc.View.Show();doc.View.Activate();RenderDocuments();
    }
    Task ShowDocument(Window view,Session tab,string path,Func<PreviewPlan> state=null,Action send=null,Func<bool> following=null){
        if(view.Owner!=w){RememberDocument(tab,path);view.ShowDialog();return Task.FromResult(true);}
        if(documents.Count>=12){Warn("已開啟 12 個預覽，請先關閉一個分頁。");view.Close();return Task.FromResult(false);}
        var doc=new Document{State=state,Feed=send,IsFollowing=following,View=view,Path=path,Tab=tab,Strip=new StackPanel{Orientation=Orientation.Horizontal}};
        var panel=new DockPanel();
        doc.Header=new ScrollViewer{Content=doc.Strip,Margin=new Thickness(12,6,12,0),
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(doc.Header,Dock.Top);panel.Children.Add(doc.Header);
        var body=(UIElement)view.Content;view.Content=null;panel.Children.Add(body);view.Content=panel;
        var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        documents.Add(doc);RememberDocument(tab,path);
        view.PreviewKeyDown+=(o,e)=>{
            if(locked||!documents.Contains(doc))return;
            if(e.Key==Key.Tab&&(Keyboard.Modifiers&ModifierKeys.Control)!=0){
                int offset=(Keyboard.Modifiers&ModifierKeys.Shift)!=0?-1:1;
                e.Handled=true;SelectDocument(documents[(documents.IndexOf(doc)+offset+documents.Count)%documents.Count]);
            }else if(e.Key==Key.W&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;view.Close();}
        };
        view.Closed+=delegate{
            int previous=documents.IndexOf(doc)-1;documents.Remove(doc);
            if(currentDocument==doc){
                currentDocument=null;
                if(!locked&&!closing&&w.IsVisible&&documents.Count>0)
                    SelectDocument(documents[Math.Max(0,previous)]);
            }
            RenderDocuments();done.TrySetResult(true);
        };
        SelectDocument(doc);return done.Task;
    }
 }
}
