using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace Workstation {
 internal partial class Workspace {
    static string TreeChanges(StudioRow a,StudioRow b,string left,string right){
        var one=CheckTree(a,left,true).ToDictionary(x=>x.name,StringComparer.Ordinal);
        var two=CheckTree(b,right,true).ToDictionary(x=>x.name,StringComparer.Ordinal);
        var changes=new List<string>();int same=0;
        foreach(var key in one.Keys.Union(two.Keys).OrderBy(x=>x,StringComparer.Ordinal)){
            TreeHit x,y;
            if(!one.TryGetValue(key,out x))changes.Add("+  僅右側    "+key);
            else if(!two.TryGetValue(key,out y))changes.Add("−  僅左側    "+key);
            else if(x.kind!=y.kind)changes.Add("≠  類型不同    "+key);
            else if(x.size!=y.size||x.value!=y.value)changes.Add("≠  內容不同    "+key);
            else same++;
        }
        return "目錄逐檔 SHA-256    ·    "+same+" 項相同    "+changes.Count+" 項差異    略過 "+(a.stamp+b.stamp)+" 項\r\n\r\n"+
            String.Join("\r\n",changes);
    }
    static string ComparedText(Session t,StudioRow row){
        var bytes=PeekBytes(t,row.path,(ulong)row.stamp,EditLimit);
        using(var src=new MemoryStream(bytes))if(FileTask.Hash(src)!=row.key)throw new IOException("讀取期間檔案已變更，請重新比較。");
        return LocalText(bytes);
    }
    static string HostDiff(Session first,Session second,string left,string right){
        return CompareReport(first,second,left,right).Summary;
    }
    static HostReport CompareReport(Session first,Session second,string left,string right){
        var a=FileTask.Inspect(first,"manifest",left);
        var b=FileTask.Inspect(second,"manifest",right);
        var report=new HostReport{Left=a,Right=b};
        report.Summary=DescribeDiff(first,second,left,right,a,b);
        return report;
    }
    static string DescribeDiff(Session first,Session second,string left,string right,StudioRow a,StudioRow b){
        if(a.text!=b.text)throw new IOException("請選兩個一般檔案或兩個目錄。");
        if(a.text=="directory")return TreeChanges(a,b,left,right);
        foreach(var row in new[]{a,b}){
            string requested=row==a?left:right;
            if(row.text!="file"||!SafeTreePath(row.path)||!ValidDigest(row.key)||row.stamp<0||
                requested.StartsWith("/")&&requested!=row.path)throw new InvalidDataException();
        }
        string report=(a.key==b.key?"內容相同":"內容不同")+"\r\n\r\nSHA-256    "+a.stamp+" bytes\r\n"+a.key+
            "\r\nSHA-256    "+b.stamp+" bytes\r\n"+b.key;
        if(a.key!=b.key&&a.stamp<=EditLimit&&b.stamp<=EditLimit){
            try{report=CompareLines(ComparedText(first,a),ComparedText(second,b))+"\r\n\r\n"+report;}
            catch(DecoderFallbackException){}catch(InvalidDataException){}
        }
        return report;
    }
    void CompareHosts(Session first,string source){
        var hosts=ConnectedTabs().Where(x=>x!=first&&Phase(x)==7).ToList();
        if(hosts.Count==0){Warn("請先在另一個分頁登入第二個站台。");return;}
        int epoch=first.Epoch;
        var d=Sheet("跨主機比較",920,650);var root=Body(d);
        var p=Page("跨主機比較","比較僅讀取兩端。核對差異後可選擇同步，最多 400 項、256 MiB。");
        DockPanel.SetDock(p,Dock.Top);root.Children.Add(p);
        var left=Input(p,"−   "+Tag(first.Target)+"   ·   "+first.Target.Endpoint,source,4096);
        var other=Choice(p,"＋   另一條連線",hosts.Select((x,i)=>(i+1)+"    "+Tag(x.Target)+"   ·   "+x.Target.Endpoint).ToArray(),0);
        var right=Input(p,"",source,4096);
        var row=new WrapPanel();p.Children.Add(row);
        row.Children.Add(PeekAction("相同路徑",()=>right.Text=left.Text));
        row.Children.Add(PeekAction("對方 SFTP 目錄",()=>{if(other.SelectedIndex>=0)right.Text=hosts[other.SelectedIndex].Files.Directory;}));
        var run=Link("比較",delegate{},true);row.Children.Add(run);
        var result=ReadOnlyText();root.Children.Add(result);
        HostReport report=null;Session compared=null;int comparedEpoch=0;
        var sync=PeekAction("選擇同步…",delegate{
            if(report!=null&&Live(first,epoch)&&Live(compared,comparedEpoch))
                SelectChanges(d,first,compared,report);
            else result.Text="連線已變更，請重新比較。";
        });
        sync.Visibility=Visibility.Collapsed;row.Children.Add(sync);
        Action clear=()=>{report=null;sync.Visibility=Visibility.Collapsed;result.Clear();};
        other.SelectionChanged+=delegate{clear();};left.TextChanged+=delegate{clear();};right.TextChanged+=delegate{clear();};
        run.Click+=async delegate{
            if(other.SelectedIndex<0)return;
            var peer=hosts[other.SelectedIndex];int version=peer.Epoch;
            if(!Live(first,epoch)||!Live(peer,version)||first.Files.Busy||peer.Files.Busy||
               String.IsNullOrWhiteSpace(left.Text)||String.IsNullOrWhiteSpace(right.Text)){
                result.Text="請核對兩端路徑並等候連線可用。";return;
            }
            string a=left.Text,b=right.Text;
            clear();p.IsEnabled=false;first.Files.Busy=peer.Files.Busy=true;result.Text="正在兩端計算檔案摘要…";
            try{
                var output=await Task.Run(()=>CompareReport(first,peer,a,b));
                if(!d.IsVisible||locked)return;
                if(!Live(first,epoch)||!Live(peer,version)){result.Text="連線已變更，請重新比較。";return;}
                result.Text=output.Summary;report=output;compared=peer;comparedEpoch=version;
                sync.Visibility=Vis(output.Left.text=="directory"||output.Left.key!=output.Right.key);
            }catch(Exception ex){result.Text=ex.Message;}
            finally{first.Files.Busy=peer.Files.Busy=false;p.IsEnabled=true;}
        };
        d.ShowDialog();
    }
 }
}
