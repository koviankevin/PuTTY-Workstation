using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Workstation {
#pragma warning disable 0649 // Fields populated by DataContractJsonSerializer
 [DataContract] internal sealed class ChangeSet {
    [DataMember] public string root,branch,head,error;
    [DataMember] public bool limited;
    [DataMember] public ChangedPath[] files;
 }
 [DataContract] internal sealed class ChangedPath {
    [DataMember] public string name,area,kind,patch;
    public string Area {get{return area=="new"?"未追蹤":area=="staged"?"已暫存":"未暫存";}}
    public string Stats {
        get{
            if(String.IsNullOrEmpty(patch))return "";
            var lines=patch.Split('\n').SkipWhile(x=>!x.StartsWith("@@")).ToArray();
            return "  +"+lines.Count(x=>x.StartsWith("+"))+"  −"+lines.Count(x=>x.StartsWith("-"));
        }
    }
 }
#pragma warning restore 0649
 internal partial class Workspace {
    static ChangeSet ReadChanges(byte[] data){
        var c=ReadReport<ChangeSet>(data);
        if(c==null)throw new InvalidDataException();
        if(c.error=="timeout")throw new IOException("讀取逾時，請稍後重試。");
        if(c.error=="large")throw new IOException("變更清單過大，請用終端檢視。");
        if(c.error=="filters")throw new IOException("這個環境設定了 Git 內容過濾器，為避免執行外部程式，請在終端檢視。");
        if(c.error!=null)throw new IOException("無法讀取 Git 工作區，請確認目錄、Git 安裝和權限。");
        if(!FilePick.Absolute(c.root)||c.files==null||c.files.Length>240||
           Regex.IsMatch(c.branch+c.head,@"[\p{Cc}\p{Cf}]"))throw new InvalidDataException();
        foreach(var f in c.files){
            if(f==null||String.IsNullOrEmpty(f.name)||f.name.Contains("\\")||
                f.name.Split('/').Any(x=>x==""||x=="."||x=="..")||
                Regex.IsMatch(f.name,@"[\p{Cc}\p{Cf}]")||f.kind==null||!Regex.IsMatch(f.kind,@"\A[AMDTU?]\z")||
                (f.area!="staged"&&f.area!="work"&&f.area!="new"))throw new InvalidDataException();
        }
        return c;
    }
    static void PaintPatch(RichTextBox pane,string patch){
        var doc=new FlowDocument{FontFamily=new FontFamily("Consolas"),FontSize=14,
            Foreground=ColorOf("#D6E2F4"),PagePadding=new Thickness(10),LineHeight=20};
        var paragraph=new Paragraph{Margin=new Thickness(0)};doc.Blocks.Add(paragraph);
        int count=0;
        foreach(string line in CleanText(patch).Replace("\r","").Split('\n')){
            if(++count>3000){paragraph.Inlines.Add(new Run("… 顯示前 3,000 行"));break;}
            string color=line.StartsWith("@@")?"#80B8FF":line.StartsWith("+")?"#78E6B5":
                line.StartsWith("-")?"#FFA19A":line.StartsWith("diff ")||line.StartsWith("index ")?"#9CACBF":null;
            var run=new Run((line.Length>1600?line.Substring(0,1600)+"…":line)+"\n");
            if(color!=null)run.Foreground=ColorOf(color);
            paragraph.Inlines.Add(run);
        }
        pane.Document=doc;pane.ScrollToHome();
    }
    void Changes(Window owner,Session t,string path){
        int epoch=t.Epoch;
        if(!Live(t,epoch))return;
        var d=Sheet("Git Diff",1030,660);d.Owner=owner;d.MinWidth=740;d.MinHeight=415;
        var root=Body(d);
        var row=new DockPanel();DockPanel.SetDock(row,Dock.Top);root.Children.Add(row);
        var h=Label("Git Diff","#EDF5FF",22);h.Margin=new Thickness(0,0,18,0);row.Children.Add(h);
        var read=PeekAction("讀取變更",delegate{});DockPanel.SetDock(read,Dock.Right);row.Children.Add(read);
        var dir=new TextBox{Text=String.IsNullOrWhiteSpace(path)?".":path,MaxLength=4096,
            Height=36,Margin=new Thickness(0,0,10,0)};row.Children.Add(dir);
        var summary=Info(t.Target.Endpoint+"    ·    請確認可信任的 Git 目錄。以 Python 3 和 Git 讀取，不會暫存或提交。");
        DockPanel.SetDock(summary,Dock.Top);root.Children.Add(summary);
        var footer=Footer(root);var open=PeekAction("預覽工作檔",delegate{});open.IsEnabled=false;
        footer.Children.Add(open);footer.Children.Add(PeekAction("關閉",()=>d.Close()));
        var list=new ListBox{Width=285,ItemContainerStyle=PreviewItemStyle(),Background=ColorOf("#101823"),
            BorderThickness=new Thickness(0),Margin=new Thickness(0,0,12,0)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        DockPanel.SetDock(list,Dock.Left);root.Children.Add(list);
        var output=new RichTextBox{IsReadOnly=true,Background=ColorOf("#0F141D"),BorderThickness=new Thickness(0),
            IsDocumentEnabled=false,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        root.Children.Add(output);
        ChangeSet current=null;ChangedPath chosen=null;
        list.SelectionChanged+=delegate{
            var item=list.SelectedItem as ListBoxItem;
            chosen=item==null?null:item.Tag as ChangedPath;
            open.IsEnabled=chosen!=null&&chosen.kind!="D"&&chosen.kind!="T";
            if(chosen==null){output.Document.Blocks.Clear();return;}
            PaintPatch(output,String.IsNullOrEmpty(chosen.patch)?
                (chosen.area=="new"?"此檔案未追蹤。按「預覽工作檔」經 SFTP 查看。":"此變更未附差異內容，請在終端查看。"):chosen.patch);
        };
        Action load=async delegate{
            if(!read.IsEnabled||!Live(t,epoch))return;
            string folder=dir.Text;
            if(folder!="."&&!FilePick.Absolute(folder)){summary.Text="請輸入絕對路徑，或用 . 代表 SSH 登入目錄。";return;}
            read.IsEnabled=dir.IsEnabled=false;list.Items.Clear();current=null;
            summary.Text=t.Target.Endpoint+"    ·    讀取變更…";
            try{
                var result=ReadChanges(await Query(t,epoch,Sftp.GitDiff,folder));
                if(!d.IsVisible||!Live(t,epoch))return;
                current=result;
                summary.Text=t.Target.Endpoint+"    ·    "+result.branch+"    "+result.head+"    ·    "+result.root+
                    "    ·    "+result.files.Length+" 筆變更"+(result.limited?"    ·    只顯示部分資料":"");
                foreach(var f in result.files){
                    var box=new StackPanel{Margin=new Thickness(10,6,6,6)};
                    box.Children.Add(Label(f.kind+"   "+f.name,"#EEF5FF",14));
                    box.Children.Add(Label(f.Area+f.Stats,f.area=="staged"?"#67D8B8":"#A3B7D2",12));
                    list.Items.Add(new ListBoxItem{Content=box,Tag=f,ToolTip=f.name});
                }
                if(list.Items.Count>0)list.SelectedIndex=0;
                else PaintPatch(output,result.limited?"變更過多，請在終端檢查。":"目前沒有變更。");
            }catch(Exception ex){if(d.IsVisible)summary.Text=ex is IOException?ex.Message:"無法解析變更清單，請確認遠端 Python 3 和 Git。";}
            finally{read.IsEnabled=dir.IsEnabled=true;}
        };
        read.Click+=delegate{load();};
        dir.KeyDown+=delegate(object s,System.Windows.Input.KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;load();}
        };
        dir.TextChanged+=delegate{list.Items.Clear();current=null;output.Document.Blocks.Clear();summary.Text=t.Target.Endpoint+"    ·    確認目錄後按「讀取變更」。";};
        open.Click+=delegate{
            if(chosen!=null&&current!=null&&Live(t,epoch))FilePrompt(d,t,current.root.TrimEnd('/')+"/"+chosen.name,null);
        };
        d.ContentRendered+=delegate{dir.Focus();dir.SelectAll();};
        d.ShowDialog();
    }
 }
}
