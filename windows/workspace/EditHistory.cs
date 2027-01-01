using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    const string VersionsDir="Versions";
    // Keep the exact UTF-8 bytes accepted by the editor. The remote version
    // token binds them to the guarded write. No remote backup files.
    static string RememberVersion(Session t,string path,string key,byte[] original){
        if(!SafeTreePath(path)||!ValidDigest(key)||original==null||original.Length>EditLimit)
            throw new IOException("無法核對編輯歷史，未寫回遠端。");
        LocalText(original);
        var item=new EditorSnapshot{Binding=BindSite(t.Target),Path=path,Key=key,Content=original};
        using(var file=new LocalRecord(VersionsDir)){
            file.Write(item);
            return file.FileName;
        }
    }
    static async Task<string> SaveVersioned(Session t,int epoch,string path,string key,byte[] original,byte[] changed){
        if(!Live(t,epoch)||t.Files.Busy)throw new IOException("連線已變更或忙碌中。");
        RememberVersion(t,path,key,original);
        foreach(string expired in LocalRecord.List(VersionsDir).Skip(100)){
            try{using(var file=new LocalRecord(VersionsDir,expired))file.Delete();}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return await SaveChecked(t,epoch,path,key,changed);
    }
    void EditVersions(Session t){
        int epoch=t.Epoch;
        var d=Sheet("遠端編輯歷史",810,530);var root=Body(d);var foot=Footer(root);
        var note=Info(t.Target.Endpoint+"   ·   寫回前保存在本機，全部站台共保留最近 100 份。");
        DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        Action reload=delegate{
            list.Items.Clear();
            foreach(string path in LocalRecord.List(VersionsDir)){
                try{
                    using(var file=new LocalRecord(VersionsDir,path)){
                        var version=ReadDraft(file,t);
                        list.Items.Add(StudioItem(path,version.Path,
                            File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss")+"    ·    "+version.Content.Length+" bytes"));
                    }
                }catch(Exception){}
            }
            if(list.Items.Count!=0)list.SelectedIndex=0;
            else note.Text="此站台沒有編輯歷史。";
        };
        Action<int> show=async mode=>{
            var row=list.SelectedItem as ListBoxItem;
            if(locked||row==null||!foot.IsEnabled)return;
            foot.IsEnabled=list.IsEnabled=false;
            try{
                EditorSnapshot item;
                using(var file=new LocalRecord(VersionsDir,(string)row.Tag)){
                    item=ReadDraft(file,t);
                    if(mode==0){
                        if(Confirm(d,"移除本機版本",item.Path+"\n只移除這份編輯歷史？")){
                            file.Delete();list.Items.Remove(row);
                            if(list.Items.Count>0)list.SelectedIndex=0;else note.Text="此站台沒有編輯歷史。";
                        }
                        return;
                    }
                }
                string text=LocalText(item.Content);
                if(mode==1){PlainView("寫回前的版本   ·   "+item.Path,text);return;}
                var current=await Studio(t,epoch,"open",item.Path);
                if(!d.IsVisible||!Live(t,epoch)||current.path!=item.Path)return;
                var fresh=LocalText(Convert.FromBase64String(current.text));
                if(fresh==text){note.Text="選取的版本與遠端文字相同。";return;}
                var review=Sheet("比對編輯歷史",880,590);review.Owner=d;
                var panel=Body(review);var buttons=Footer(panel);
                var title=Info(t.Target.Endpoint+"    "+item.Path+"\n− 目前遠端    + 歷史版本");
                DockPanel.SetDock(title,Dock.Top);panel.Children.Add(title);
                var diff=ReadOnlyText();diff.Text=CompareLines(fresh,text);panel.Children.Add(diff);
                buttons.Children.Add(Link("取消",()=>review.Close()));
                buttons.Children.Add(Link("還原到編輯器",()=>review.DialogResult=true,true));
                if(review.ShowDialog()==true&&Live(t,epoch)){
                    EditBuffer(d,t,epoch,item.Path,current,text);
                    if(d.IsVisible)reload();
                }
            }catch(Exception ex){note.Text=ex.Message;}
            finally{foot.IsEnabled=list.IsEnabled=true;}
        };
        foot.Children.Add(PeekAction("移除版本",()=>show(0)));
        foot.Children.Add(PeekAction("預覽",()=>show(1)));
        foot.Children.Add(Link("關閉",()=>d.Close()));
        foot.Children.Add(Link("比對與還原",()=>show(2),true));
        list.MouseDoubleClick+=delegate{show(2);};
        reload();d.ShowDialog();
    }
 }
}
