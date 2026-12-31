using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Workstation {
 public sealed class EditorSnapshot {
    public string Binding,Path,Key,External;
    public byte[] Content;
 }
 internal partial class Workspace {
    const string DraftDir="Drafts";
    sealed class EditJournal : IDisposable {
        LocalRecord record;
        readonly EditorSnapshot state;
        internal EditJournal(Session tab,string path,string key){
            state=new EditorSnapshot{Binding=BindSite(tab.Target),Path=path,Key=key};
        }
        internal void Store(byte[] data,string local=null,string key=null){
            if(record==null)record=new LocalRecord(DraftDir);
            state.Content=data;state.External=local;
            if(key!=null)state.Key=key;
            record.Write(state);
        }
        internal void Clear(){if(record!=null)record.Delete();}
        internal void DisposeRecord(bool remove){
            try{if(remove)Clear();}catch(Exception){RecordNotice("無法清除草稿","請在「找回編輯草稿」中檢查。",null);}
            finally{Dispose();}
        }
        public void Dispose(){if(record!=null)record.Dispose();record=null;}
    }
    static EditorSnapshot ReadDraft(LocalRecord file,Session tab){
        var item=file.Read<EditorSnapshot>();
        if(item==null||item.Binding!=BindSite(tab.Target)||!FilePick.Absolute(item.Path)||!ObjectId(item.Key))
            throw new InvalidDataException();
        LocalText(item.Content);
        if(!String.IsNullOrEmpty(item.External)){
            string name=Path.GetFileName(item.External);
            if(!Regex.IsMatch(name,@"\Apw-[a-f0-9]{32}\.[A-Za-z0-9]+\z")||
                !String.Equals(item.External,Path.Combine(Path.GetTempPath(),name),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            if(File.Exists(item.External)){
                CheckLocalPath(item.External);
                using(var stream=new FileStream(item.External,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(stream.Length>EditLimit)throw new InvalidDataException();
                    var local=new BinaryReader(stream).ReadBytes((int)stream.Length);
                    LocalText(local);
                    item.Content=local;
                }
            }
        }
        return item;
    }
    void RecoverDrafts(Session t){
        int epoch=t.Epoch;
        var d=Sheet("找回編輯草稿",820,490);var root=Body(d);var foot=Footer(root);
        var note=Info(t.Target.Endpoint+"   ·   只列出此站台的草稿。先比較再編輯，寫回前會重新驗證。");
        DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        Action refresh=delegate{
            list.Items.Clear();
            foreach(string path in LocalRecord.List(DraftDir)){
                try{
                    using(var f=new LocalRecord(DraftDir,path)){
                        var item=ReadDraft(f,t);
                        var row=StudioItem(path,item.Path,File.GetLastWriteTime(path).ToString("g")+"    ·    "+
                            (item.External==null?"內建編輯器":"本機編輯器")+"    ·    "+item.Content.Length+" bytes");
                        row.ToolTip=item.External??item.Path;list.Items.Add(row);
                    }
                }catch(Exception){continue;}
            }
            if(list.Items.Count==0)note.Text="此站台沒有可讀取的草稿。仍在編輯中的項目不會列出。";
            else list.SelectedIndex=0;
        };
        refresh();
        Action<int> open=async mode=>{
            var row=list.SelectedItem as ListBoxItem;if(row==null||locked||!foot.IsEnabled)return;
            foot.IsEnabled=false;
            try{
                using(var file=new LocalRecord(DraftDir,(string)row.Tag)){
                    var item=ReadDraft(file,t);
                    if(mode==0){
                        if(Confirm(d,"移除草稿","移除這份復原紀錄？不刪除外部編輯器的暫存檔。\n"+item.Path))file.Delete();
                    }else if(mode==1)PlainView("本機草稿   ·   "+item.Path,LocalText(item.Content));
                    else{
                        if(!Live(t,epoch))throw new IOException("請重新登入原站台後再比對。");
                        var current=await Studio(t,epoch,"open",item.Path);
                        if(!d.IsVisible||!Live(t,epoch)||current.path!=item.Path)return;
                        var mine=LocalText(item.Content);var fresh=LocalText(Convert.FromBase64String(current.text));
                        if(mine==fresh){note.Text="草稿與遠端文字相同，可移除草稿。";return;}
                        string title=item.Key!=current.key?"遠端版本已變更，請核對差異":"復原草稿";
                        var review=Sheet(title,880,590);review.Owner=d;
                        var panel=Body(review);var buttons=Footer(panel);
                        var caption=Info(t.Target.Endpoint+"   ·   "+item.Path+"\n− 目前遠端      + 本機草稿");
                        DockPanel.SetDock(caption,Dock.Top);panel.Children.Add(caption);
                        var patch=ReadOnlyText();patch.Text=CompareLines(fresh,mine);panel.Children.Add(patch);
                        buttons.Children.Add(Link("取消",()=>review.Close()));
                        buttons.Children.Add(Link("載入編輯器",()=>review.DialogResult=true,true));
                        if(review.ShowDialog()==true&&Live(t,epoch)){
                            if(EditBuffer(d,t,epoch,item.Path,current,mine)&&!locked){
                                var latest=ReadDraft(file,t);
                                if(latest.Content.SequenceEqual(item.Content))file.Delete();
                            }
                        }
                    }
                }
                if(d.IsVisible)refresh();
            }catch(Exception ex){note.Text=ex.Message;}finally{foot.IsEnabled=true;}
        };
        foot.Children.Add(PeekAction("移除紀錄",()=>open(0)));
        foot.Children.Add(PeekAction("查看草稿",()=>open(1)));
        foot.Children.Add(Link("關閉",()=>d.Close()));
        foot.Children.Add(Link("比對遠端",()=>open(2),true));
        list.MouseDoubleClick+=delegate{open(2);};d.ShowDialog();
    }
 }
}
