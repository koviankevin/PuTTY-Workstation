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
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {
#pragma warning disable 0649
 [DataContract] internal sealed class StudioRow {
    [DataMember] public TreeHit[] hits;
    [DataMember] public string text,detail,key,path,error;
    [DataMember] public int version;
    [DataMember] public long stamp;
 }
 [DataContract] internal sealed class TreeHit {
    [DataMember] public string name,kind,value;
    [DataMember] public long size;
    [DataMember] public int line;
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
          case "large":return "超過安全處理容量，請在終端操作。";
          case "exists":return "遠端已有同名檔案。";
          case "binary":case "mixed":return "僅支援 UTF-8 文字及一致的換行格式。";
          case "unsupported":return "只可編輯自己擁有的可寫一般檔案，不含硬連結、特殊權限或延伸屬性。";
          default:return "未能確認結果，請先核對遠端狀態、工具版本、路徑及權限。";
        }
    }
    internal static string EncodeArgs(string[] args){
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
            return answer;
        }finally{t.Files.Busy=false;}
    }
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
 }
}
