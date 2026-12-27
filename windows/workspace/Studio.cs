using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {
#pragma warning disable 0649
 [DataContract] internal sealed class StudioRow {
    [DataMember] public string text,detail,key,path,branch,tool,title,error,pane;
    [DataMember] public int version;
    [DataMember] public long stamp,tokens,remaining;
    [DataMember] public bool limited;
    [DataMember] public StudioRow[] entries;
 }
#pragma warning restore 0649
 internal partial class Workspace {
    static bool Confirm(Window owner,string title,string question){
        return !locked&&owner.IsVisible&&MessageBox.Show(owner,question,title,MessageBoxButton.YesNo,
            MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes&&!locked&&owner.IsVisible;
    }
    static string StudioError(string error){
        switch(error){
          case "conflict":return "遠端原檔已變更。保留本機編輯，請重新載入比對。";
          case "stale":return "分支、提交或路徑已變更，請重新整理。";
          case "dirty":return "請先整理未提交或未追蹤檔案。合併與清理也會檢查忽略檔。";
          case "large":return "超過安全處理容量，請在終端操作。";
          case "exists":return "請選擇尚未使用的新目錄，父目錄必須存在。";
          case "branch":return "分支名稱無效，請用英數字、點、連字號、底線和斜線。";
          case "git":return "Git 拒絕操作。請核對路徑、分支、提交、合併關係及權限。";
          case "filters":return "偵測到 Git 內容過濾器，請使用終端操作。";
          case "binary":case "mixed":return "僅支援 UTF-8 文字及一致的換行格式。";
          case "unsupported":return "只可編輯自己擁有的可寫一般檔案，不含硬連結、特殊權限或延伸屬性。";
          default:return "未能確認結果，請先核對遠端狀態、工具版本、路徑及權限。";
        }
    }
    static string EncodeArgs(string[] args){
        using(var buffer=new MemoryStream()){
            new DataContractJsonSerializer(typeof(string[])).WriteObject(buffer,args);
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }
    static async Task<StudioRow> Studio(Session t,int epoch,params string[] args){
        if(!Live(t,epoch)||t.Files.Busy)throw new IOException("分頁已中斷或忙碌，請稍後重試。");
        t.Files.Busy=true;
        try{
            var engine=t.Engine;
            var bytes=await Task.Run(()=>Sftp.Operation(engine,Sftp.Studio,".",EncodeArgs(args)));
            if(!Live(t,epoch))throw new IOException("連線已變更，請核對遠端狀態。");
            var answer=ReadReport<StudioRow>(bytes);
            if(answer==null||answer.error!=null||answer.version!=1)
                throw new IOException(StudioError(answer==null?null:answer.error));
            if(answer.entries!=null&&(answer.entries.Length>400||answer.entries.Any(x=>x==null||!FilePick.Absolute(x.path)||
                Regex.IsMatch((x.title??"")+(x.branch??""),@"[\p{Cc}\p{Cf}]"))))throw new InvalidDataException();
            return answer;
        }finally{t.Files.Busy=false;}
    }
    static string Brief(string value){return String.IsNullOrEmpty(value)?"—":value.Substring(0,Math.Min(10,value.Length));}
    static bool ObjectId(string value){return Regex.IsMatch(value??"",@"\A[0-9a-f]{40,64}\z");}
    static ListBox StudioList(){
        var list=new ListBox{Background=ColorOf("#0F1722"),Foreground=ColorOf("#DCE7F7"),BorderThickness=new Thickness(0),
            ItemContainerStyle=PreviewItemStyle(),Margin=new Thickness(0,6,0,0)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);return list;
    }
    static ListBoxItem StudioItem(object tag,string title,string description,bool special=false){
        var p=new StackPanel{Margin=new Thickness(11,7,9,7)};
        p.Children.Add(Label(title,special?"#74E1C6":"#E6EFFA",15));
        var detail=Label(description,"#A2B7D1",13);detail.Margin=new Thickness(0,3,0,0);p.Children.Add(detail);
        return new ListBoxItem{Content=p,Tag=tag,ToolTip=title+"\n"+description};
    }
    bool ReviewPatch(Window owner,string title,string label,string patch,bool save){
        var d=Sheet(title,970,640);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var text=Info(label);DockPanel.SetDock(text,Dock.Top);root.Children.Add(text);
        var body=new RichTextBox{IsReadOnly=true,Background=ColorOf("#101824"),BorderThickness=new Thickness(0),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        PaintPatch(body,patch);root.Children.Add(body);
        foot.Children.Add(PeekAction(save?"返回編輯":"關閉",()=>d.Close()));
        if(save)foot.Children.Add(Link("確認寫回遠端",()=>d.DialogResult=true,true));
        return d.ShowDialog()==true&&!locked;
    }
    void Trees(Session t){
        int epoch=t.Epoch;
        if(!Live(t,epoch))return;
        var d=Sheet("Git 工作台",900,646);var root=Body(d);var foot=Footer(root);
        var page=Page("Git 工作台",t.Target.Endpoint+"    ·    請僅在信任的儲存庫讀取及操作。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var dir=Input(page,"主工作目錄",t.ProjectDirectory??t.Files.Directory,4096);
        var inputs=new Grid();
        inputs.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
        inputs.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
        var a=new StackPanel{Margin=new Thickness(0,0,12,0)};var b=new StackPanel();Grid.SetColumn(b,1);inputs.Children.Add(a);inputs.Children.Add(b);
        var branch=Input(a,"新分支","",120);var dest=Input(b,"新 worktree 的絕對路徑","",4096);
        page.Children.Add(inputs);
        var tools=new WrapPanel{Margin=new Thickness(0,10,0,6)};page.Children.Add(tools);
        tools.Children.Add(PeekAction("審查與復原",()=>Checkpoints(d,t,null)));
        var note=Info("先按「列出工作目錄」，再選取要比較或接手的分支。");DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        StudioRow data=null;bool busy=false;
        Func<StudioRow> selected=()=>list.SelectedItem==null?null:(StudioRow)((ListBoxItem)list.SelectedItem).Tag;
        Action<bool> wait=value=>{busy=value;page.IsEnabled=foot.IsEnabled=list.IsEnabled=!value;};
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy&&!locked)e.Cancel=true;};
        dir.TextChanged+=delegate{data=null;list.Items.Clear();};
        Func<Task> refresh=async delegate{
            var result=await Studio(t,epoch,"trees",dir.Text);
            if(!FilePick.Absolute(result.path)||!ObjectId(result.key)||result.entries==null||
                result.entries.Any(x=>!ObjectId(x.key)))throw new InvalidDataException();
            list.Items.Clear();data=result;
            foreach(var v in data.entries)list.Items.Add(StudioItem(v,(v.path==data.path?"●  ":"")+
                (String.IsNullOrEmpty(v.branch)?"未附加分支":v.branch)+"     "+Brief(v.key)+(v.title=="locked"?"    已鎖定":""),v.path,v.path==data.path));
            if(list.Items.Count>0)list.SelectedIndex=0;
            note.Text="目前分支    "+data.branch+"    ·    "+data.path+"    ·    "+list.Items.Count+" 個工作目錄";
        };
        Action<string> run=async op=>{
            if(busy||!Live(t,epoch))return;
            var item=selected();
            if(op!="trees"&&data==null){note.Text="請先列出工作目錄。";return;}
            if(op!="create"&&op!="trees"&&item==null){note.Text="請先選擇分支。";return;}
            if(op=="diff"){Changes(d,t,item.path);return;}
            if(op=="launch"){LaunchJob(d,new[]{t},item.path);return;}
            if(op=="pin"||op=="sftp"){
                t.ProjectDirectory=item.path;t.ProjectBranch=item.branch;
                note.Text="已記住 "+item.branch+"    ·    "+item.path+"，可另存專案工作區。";
                if(op=="sftp"&&active==t){d.Close();OpenDirectory(t,item.path);}return;
            }
            wait(true);
            try{
                if(op!="trees"){
                    bool add=op=="create";
                    string path=add?dest.Text.Trim():item.path,label=add?branch.Text.Trim():item.branch;
                    if(!FilePick.Absolute(path)||String.IsNullOrEmpty(label)||path==data.path)throw new IOException("請選擇另一工作目錄及有效分支。");
                    string question=op=="merge"?"只用快轉方式將所選提交合併到 "+data.branch+"？":
                        op=="remove"?"移除已合併且乾淨的工作目錄？分支會保留。請先停止使用此目錄的工作。":
                        "從 "+data.branch+" 新建分支和工作目錄？現有未提交的變更不會複製。";
                    if(op!="compare"&&!Confirm(d,"Git 工作台",t.Target.Endpoint+"\n"+question+"\n\n"+data.path+"    "+Brief(data.key)+
                        "\n"+label+"    "+(add?"":Brief(item.key))+"\n"+path))return;
                    var answer=await Studio(t,epoch,op,data.path,data.key,data.branch,path,label,add?"":item.key);
                    if(op=="compare"){
                        ReviewPatch(d,"比較提交",data.branch+" → "+label+"    ·    不含未提交變更"+(answer.limited?"    ·    部分內容":""),
                            String.IsNullOrEmpty(answer.text)?"提交內容相同":answer.text,false);return;
                    }
                    await refresh();
                    if(add){list.SelectedItem=list.Items.Cast<ListBoxItem>().FirstOrDefault(x=>((StudioRow)x.Tag).path==path);branch.Clear();dest.Clear();}
                    note.Text="已完成    ·    "+note.Text;
                }else await refresh();
            }catch(Exception ex){note.Text=ex.Message;}finally{wait(false);}
        };
        foreach(var pair in new[]{"trees|列出工作目錄","create|新增 worktree","diff|Git Diff","compare|比較提交","sftp|SFTP","pin|記住分支","launch|在此啟動 AI"}){
            var parts=pair.Split('|');tools.Children.Add(PeekAction(parts[1],()=>run(parts[0])));
        }
        foot.Children.Add(PeekAction("移除工作目錄",()=>run("remove")));
        foot.Children.Add(PeekAction("快轉合併",()=>run("merge")));
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));d.ShowDialog();
    }
    void OpenDirectory(Session t,string path){
        if(t!=active||t.Files.Busy||!Live(t,t.Epoch))return;
        t.Files.Loaded=true;ToggleFiles(true);t.Files.Loaded=false;Request(t,Sftp.List,path,null);
    }
 }
}
