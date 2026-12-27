using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {

 internal partial class Workspace {

    static bool Reserved(Site s,int key){
        return (s.RemoteKeys??"").Contains(key==1||key==2?"#":((char)key).ToString())||
            (s.PassSpace&&key==32)||(s.PassStudio&&"AGE".IndexOf((char)key)>=0);
    }
    static readonly string[] Keys17={
        "P常用操作"," 快速搜尋","B顯示或收起管理介面","J通知中心","F搜尋終端",
        "AAI 工作台","GGit 工作台","ESFTP 檔案總管","#切換分頁","T新增連線","N新增視窗",
        "D移至新視窗","W關閉分頁","1常用指令 1","2常用指令 2","3常用指令 3",
        "4常用指令 4","5常用指令 5","6常用指令 6"};
    void KeyGuide(Window parent,Site source,bool save){
        var saved=db.All.FirstOrDefault(x=>x.Name==source.Name&&x.Endpoint==source.Endpoint);
        var site=save&&saved!=null?saved:source;
        var d=Sheet("快捷鍵一覽",746,652);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page("快捷鍵",save&&saved==null?"檢視目前設定。請從站台進階設定調整。":
            Tag(site)+"    ·    勾選由工作台處理，取消則交回 PuTTY。下次連線套用。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var find=Input(page,"搜尋按鍵或功能","",80);
        var note=Info("可隨時從標題列右鍵開啟工作台選單。");page.Children.Add(note);
        var body=new StackPanel();root.Children.Add(Scroll(body));
        var boxes=new Dictionary<char,CheckBox>();
        foreach(var item in Keys17){
            char k=item[0];
            var keys=Chords(String.IsNullOrEmpty(site.KeyMap)?options.KeyMap:site.KeyMap);
            string key=k=='#'?KeyText(keys[1])+"  /  "+KeyText(keys[2]):KeyText(keys[k]);
            var b=Flag(body,key+"      ·      "+item.Substring(1),!Reserved(site,k));boxes.Add(k,b);
            b.IsEnabled=!save||saved!=null;
        }
        var hints=new[]{"Ctrl + F    "+(site.CtrlFind?"工作台搜尋，可能與 Vim 向下翻頁衝突":"留給遠端"),
            "Shift + ←    "+(site.LegacyArrows?"傳統模式會失去 Shift，Codex 建議選 xterm":"保留 Shift，請用診斷確認 tmux 收到的內容"),
            "Shift + 拖曳／右鍵    暫時交給 PuTTY 選字或貼上","Ctrl + 左鍵    網址",
            "Ctrl + Shift + 左鍵    檔案、行號、Git 提交、IP 與埠、PID",
            "Ctrl + V    圖片上傳（依站台設定）","SFTP    空白鍵預覽、F2 編輯、Shift + 拖曳到另一視窗的 SFTP",
            "F8    AI 工作台下一個待處理項目","Esc    關閉工具視窗"};
        foreach(var hint in hints)body.Children.Add(Info(hint));
        find.TextChanged+=delegate{
            foreach(FrameworkElement row in body.Children){
                string label=row is CheckBox?(string)((CheckBox)row).Content:((TextBlock)row).Text;
                row.Visibility=Vis(label.Replace(" ","").IndexOf(find.Text.Replace(" ",""),StringComparison.OrdinalIgnoreCase)>=0);
            }
        };
        Action check=delegate{
            var list=new List<string>();
            if(boxes[' '].IsChecked==true)list.Add("Ctrl + Shift + Space 可能被輸入法占用");
            if(boxes['#'].IsChecked==true)list.Add("Ctrl + Tab 由本機處理");
            if(boxes['P'].IsChecked!=true)list.Add("從標題列右鍵開啟選單");
            if(boxes['F'].IsChecked==true&&site.CtrlFind)list.Add("Ctrl + F 會攔截 Vim 翻頁");
            if(site.LegacyArrows)list.Add("Shift + ← 與 ← 編碼相同");
            note.Text=String.Join("    ·    ",list);
        };
        foreach(var b in boxes.Values)b.Click+=delegate{check();};
        check();
        if(save&&active!=null)foot.Children.Add(PeekAction("診斷",()=>{d.Close();Diagnostics(active);}));
        if(!save||saved!=null){
            foot.Children.Add(PeekAction("改鍵…",()=>Customize(d,site,save)));
            foot.Children.Add(PeekAction("全部交給 PuTTY",()=>{foreach(var b in boxes.Values)b.IsChecked=false;check();}));
            foot.Children.Add(PeekAction("預設",()=>{foreach(var b in boxes.Values)b.IsChecked=true;check();}));
            foot.Children.Add(Link(save?"儲存站台":"套用",delegate{
                try{
                    var next=save?site.Copy():site;
                    next.RemoteKeys=new string(boxes.Where(p=>p.Key!=' '&&p.Value.IsChecked!=true).Select(p=>p.Key).ToArray());
                    next.PassStudio=false;next.PassSpace=boxes[' '].IsChecked!=true;
                    if(save){db.Update(site,next);foreach(var v in windows)v.RefreshSites();}
                    d.Close();
                }catch(Exception ex){note.Text=ex.Message;}
            },true));
        }
        d.ContentRendered+=delegate{find.Focus();};d.ShowDialog();
    }
    static async void UpdatePin(Session t){
        if(!t.Target.Retry||!t.Docked||locked||t.Retrying||t.Files.Busy||t.LastPin==t.ResumeKey||t.ResumeKey==null)return;
        var key=t.ResumeKey;
        if(key!=""&&!Site.ValidTarget(key))return;
        t.Files.Busy=true;
        try{
            await Task.Run(()=>Sftp.Operation(t.Engine,33,".",key));t.LastPin=key;
        }catch(Exception){t.LastPin=key;RecordNotice("未更新重連目標",t.Target.Name,t,null);}
        finally{t.Files.Busy=false;}
    }
    void PlainView(string title,string content){
        var d=Sheet(title,860,596);var root=Body(d);var foot=Footer(root);
        var box=ReadOnlyText();box.Text=content;root.Children.Add(box);
        foot.Children.Add(PeekAction("另存文字",()=>SaveText(d,"output.txt",box.SelectedText.Length>0?box.SelectedText:content)));
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));d.ShowDialog();
    }
    async void Previous(Session t){
        try{
            var data=await ReadTool(t,32);
            if(active==t&&!locked)PlainView("斷線前畫面",Encoding.Unicode.GetString(data).TrimEnd('\0'));
        }catch(Exception){if(!locked)Warn("此分頁沒有可讀的斷線快照，或連線忙碌。");}
    }
    static async void TrackPicture(Session t){
        int epoch=t.Epoch;
        try{
            for(int i=0;i<40&&t.Files.Busy;i++)await Task.Delay(100);
            var path=Encoding.ASCII.GetString(await Query(t,epoch,34));
            if(Regex.IsMatch(path,@"\A/tmp/putty-[a-f0-9]{32}\.png\z"))t.Temporary[path]=DateTime.MaxValue;
        }catch(Exception){}
    }
    void ImageShelf(Session t){
        int epoch=t.Epoch;var d=Sheet("已貼圖片",720,490);var root=Body(d);var foot=Footer(root);
        var page=Page("已貼圖片",t.Target.Endpoint+"    ·    僅列出此次登入所記錄的上傳路徑。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);var note=Info("");page.Children.Add(note);
        var items=StudioList();root.Children.Add(items);
        Action refresh=delegate{
            items.Items.Clear();
            foreach(var v in t.Temporary)items.Items.Add(StudioItem(v.Key,v.Key,v.Value==DateTime.MaxValue?"手動清理":"預計清理   "+v.Value.ToLocalTime()));
            note.Text=items.Items.Count+" 張";
        };
        foot.Children.Add(PeekAction("預覽",delegate{
            if(items.SelectedItem!=null&&Live(t,epoch))FilePrompt(d,t,(string)((ListBoxItem)items.SelectedItem).Tag,null);
        }));
        foot.Children.Add(PeekAction("清理選取",async delegate{
            var item=items.SelectedItem as ListBoxItem;if(item==null||!Live(t,epoch))return;
            var path=(string)item.Tag;
            if(!Confirm(d,"刪除圖片","確認此路徑仍是你上傳的圖片？刪除後無法復原。\n"+path)||
                !t.Temporary.ContainsKey(path)||!Regex.IsMatch(path,@"\A/(?:[a-zA-Z0-9._-]+/)+putty-[0-9a-f]{32}\.png\z"))return;
            try{await Query(t,epoch,Sftp.Clean,path);t.Temporary.Remove(path);refresh();}catch(Exception e){note.Text=e.Message;}
        }));
        refresh();d.ShowDialog();
    }
    static void SaveText(Window owner,string name,string content){
        var save=new Microsoft.Win32.SaveFileDialog{FileName=name,OverwritePrompt=true};
        try{if(save.ShowDialog(owner)==true&&!locked)File.WriteAllText(save.FileName,content,new UTF8Encoding(false));}
        catch(Exception ex){MessageBox.Show(owner,ex.Message);}
    }

 }
}
