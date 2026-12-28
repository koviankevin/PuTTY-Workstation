using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    static string Age(long seconds){
        if(seconds<0||seconds>315360000)return "未提供";
        return (seconds/3600>0?(seconds/3600)+" 小時  ":"")+(seconds/60%60)+" 分 "+seconds%60+" 秒";
    }
    static long NowSeconds(){return (long)(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;}
    static string ChangeCounts(ChangeSet set){
        var lines=set.files.SelectMany(f=>(f.patch??"").Split('\n').SkipWhile(l=>!l.StartsWith("@@"))).ToArray();
        return set.files.Select(f=>f.name).Distinct().Count()+" 個檔案    +"+lines.Count(l=>l.StartsWith("+"))+
            "   −"+lines.Count(l=>l.StartsWith("-"))+(set.limited?"   ·   部分資料":"");
    }
    static string[] HealthRows(byte[] data){
        var lines=SafeLines(data).ToArray();string[] bins={"python3","git"};
        if(lines.Length!=bins.Length+1||lines[0]!="PW1")throw new IOException("主機未提供完整檢查結果。");
        return bins.Select((name,i)=>{
            var fields=lines[i+1].Split(new[]{'|'},3);
            if(fields.Length!=3||fields[0]!=name||Regex.IsMatch(fields[2],@"[\p{Cc}\p{Cf}]"))throw new InvalidDataException();
            string label=fields[1]=="ok"?"可用":
                fields[1]=="missing"?"找不到程式":fields[1]=="found"?"已安裝，未驗證版本":"請檢查版本或功能";
            return name+"    ·    "+label+(fields[2]==""?"":"    ·    "+fields[2]);
        }).ToArray();
    }
    void Health(Session t){
        int epoch=t.Epoch;
        var d=Sheet("遠端環境健康檢查",690,526);
        var root=Body(d);var foot=Footer(root);
        var page=Page("遠端環境健康檢查",t.Target.Endpoint+
            "\n檢查 SSH 遠端指令環境中的 Python 3 和 Git。請只檢查信任的主機。");
        var items=new StackPanel();page.Children.Add(items);
        var note=Info("只檢查程式版本，不安裝工具。");
        page.Children.Add(note);root.Children.Add(Scroll(page));
        var check=Link("開始檢查",delegate{},true);foot.Children.Add(Link("關閉",()=>d.Close()));foot.Children.Add(check);
        check.Click+=async delegate{
            check.IsEnabled=false;items.Children.Clear();note.Text="檢查中…";
            try{
                foreach(var row in HealthRows(await Query(t,epoch,Sftp.Health)))
                    items.Children.Add(Info(row,row.Contains("可用")?"#72DFC0":"#F4BD78"));
                note.Text="遠端編輯與專案工具需 Python 3.8 以上。";
            }catch(Exception ex){note.Text="檢查失敗。"+ex.Message;}
            finally{check.IsEnabled=true;}
        };
        d.ShowDialog();
    }
 }
}
