using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    static bool SafeTreePath(string value){
        return FilePick.Absolute(value)&&!value.Contains("//")&&!value.Split('/').Any(x=>x=="."||x=="..");
    }
    static TreeHit[] CheckTree(StudioRow result,string requested,bool compare){
        if(result==null||result.text!="directory"||!SafeTreePath(result.path)||
            (requested.StartsWith("/")&&requested.TrimEnd('/')!=result.path.TrimEnd('/'))||
            result.hits==null||result.hits.Length>(compare?400:200)||result.stamp<0||
            !(result.detail=="complete"||!compare&&result.detail=="partial"))throw new InvalidDataException("無法確認目錄清單。");
        foreach(var row in result.hits){
            if(row==null||String.IsNullOrEmpty(row.name)||row.name.StartsWith("/")||row.name.EndsWith("/")||
                !SafeTreePath(result.path.TrimEnd('/')+"/"+row.name)||row.size<0||row.value==null||
                row.line<0||row.line>8388609||!(row.kind=="file"||compare&&row.kind=="dir")||
                (compare&&row.kind=="file"&&!ValidDigest(row.value)))throw new InvalidDataException("遠端清單含無效項目。");
        }
        return result.hits;
    }
    void SearchRemote(Session t,string initial,string directory){
        if(t!=active||!Live(t,t.Epoch))return;
        int epoch=t.Epoch;
        var d=Sheet("遠端檔案搜尋",870,596);var root=Body(d);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var path=Input(top,t.Target.Endpoint+"    ·    搜尋目錄",directory??t.Files.Directory,4096);
        var fields=new Grid{Margin=new Thickness(0,10,0,8)};top.Children.Add(fields);
        fields.ColumnDefinitions.Add(new ColumnDefinition());fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var files=new TextBox{Text=initial,MaxLength=256,Height=36,ToolTip="檔名或萬用字元，例如 *.tflite"};
        var content=new TextBox{MaxLength=256,Height=36,ToolTip="檔案內容，使用固定字串搜尋",Margin=new Thickness(8,0,8,0)};
        var go=Link("搜尋",delegate{},true);
        top.Children.Add(Info("左欄輸入檔名或 *.log，右欄輸入檔案內容。可只填一欄。"));
        Grid.SetColumn(content,1);Grid.SetColumn(go,2);
        fields.Children.Add(files);fields.Children.Add(content);fields.Children.Add(go);
        var note=Info("Enter 預覽    ·    Ctrl + Enter 編輯    ·    拖出下載    ·    右鍵更多操作");
        DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        string baseDir=null;
        Func<TreeHit> selected=()=>list.SelectedItem==null?null:(TreeHit)((ListBoxItem)list.SelectedItem).Tag;
        Func<bool> ready=()=>d.IsVisible&&Live(t,epoch)&&t==active&&!t.Files.Busy;
        Action run=async delegate{
            if(!top.IsEnabled||!ready()){note.Text="請切回原連線並等候檔案通道。";return;}
            if(files.Text==""&&content.Text==""){files.Focus();return;}
            top.IsEnabled=false;list.Items.Clear();note.Text="正在遠端搜尋…   ·   Esc 關閉";
            try{
                string dir=path.Text;
                if(String.IsNullOrWhiteSpace(dir))throw new IOException("請指定搜尋目錄。");
                var report=await Studio(t,epoch,"search",dir,files.Text,content.Text);
                if(!d.IsVisible||!Live(t,epoch))return;
                var rows=CheckTree(report,dir,false);baseDir=report.path;
                foreach(var hit in rows){
                    var label=hit.name+(hit.line==0?"":"   ·   "+hit.line);
                    list.Items.Add(StudioItem(hit,label,hit.line==0?hit.size+" bytes":CleanText(hit.value)));
                }
                note.Text=rows.Length+" 筆"+(report.detail=="partial"?"   ·   僅顯示部分結果，請縮小範圍":"")+
                    (report.stamp>0?"   ·   略過 "+report.stamp+" 項":"")+"    ·    Enter 預覽    Ctrl + Enter 編輯    拖出下載";
                if(rows.Length>0){list.SelectedIndex=0;list.Focus();((ListBoxItem)list.SelectedItem).Focus();}
            }catch(Exception ex){note.Text=ex.Message;}finally{top.IsEnabled=true;}
        };
        Action<int> use=async mode=>{
            var hit=selected();if(hit==null||!ready()){note.Text="請切回原連線，待通道可用再試。";return;}
            var full=baseDir.TrimEnd('/')+"/"+hit.name;
            try{
                if(mode==0)await OpenRemote(w,t,epoch,full,hit.line);
                else if(mode==1)EditRemote(d,t,full);
                else if(mode==2)Clipboard.SetText(full);
                else if(mode==3){d.Close();t.Files.Open=true;t.Files.Reveal=Path.GetFileName(full);BrowseTo(t,Sftp.Parent(full));}
                else if(mode==4)CompareHosts(t,full);
            }catch(Exception ex){note.Text=ex.Message;}
        };
        var menu=new ContextMenu();
        Menu(menu,"預覽",()=>use(0));Menu(menu,"編輯…",()=>use(1));Menu(menu,"複製完整路徑",()=>use(2));
        Menu(menu,"在 SFTP 中顯示",()=>use(3));Menu(menu,"跨主機比較…",()=>use(4));list.ContextMenu=menu;
        Point? start=null;
        list.PreviewMouseDown+=(o,e)=>{
            var row=ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
            start=null;if(row==null)return;
            row.IsSelected=true;
            if(e.ChangedButton==MouseButton.Left)start=e.GetPosition(list);
        };
        list.PreviewMouseMove+=(o,e)=>{
            if(!start.HasValue||e.LeftButton!=MouseButtonState.Pressed||selected()==null||!ready())return;
            var delta=e.GetPosition(list)-start.Value;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            start=null;e.Handled=true;
            if(list.IsMouseCaptured)list.ReleaseMouseCapture();
            var row=selected();var full=baseDir.TrimEnd('/')+"/"+row.name;
            t.Files.Busy=true;
            try{
                var entry=new RemoteEntry{Name=Path.GetFileName(full),Size=(ulong)row.size,Remote=full};
                using(var drag=new RemoteDrag(t,new[]{entry})){
                    var ok=drag.Start();note.Text=drag.Failed?"下載失敗，請重新搜尋。":ok?"已交給檔案總管。":"已取消拖曳。";
                }
            }catch(Exception ex){note.Text=ex.Message;}finally{FinishRequest(t);}
        };
        go.Click+=delegate{run();};
        list.MouseDoubleClick+=(o,e)=>{if(e.ChangedButton==MouseButton.Left&&selected()!=null)use(0);};
        d.PreviewKeyDown+=(o,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;if(list.IsKeyboardFocusWithin)use(Keyboard.Modifiers==ModifierKeys.Control?1:0);else run();}
        };
        d.ContentRendered+=async delegate{
            if(directory==null){
                top.IsEnabled=false;note.Text="確認 Shell 或 tmux 目前目錄…";
                var cwd=await TerminalDirectory(t,epoch);
                if(!d.IsVisible||!Live(t,epoch))return;
                top.IsEnabled=true;path.Text=cwd??t.Files.Directory;
                note.Text=cwd==null?"無法辨識目前目錄。請核對上方的 SFTP 路徑再搜尋。":"已帶入目前目錄。";
                files.Focus();if(cwd!=null&&initial!="")run();
            }else files.Focus();
        };
        d.Show();
    }
 }
}
