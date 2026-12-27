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
 [DataContract] internal class TurnSummary {
    [DataMember] public string activity {get;set;}
    [DataMember] public string error {get;set;}
    [DataMember] public long started {get;set;}
    [DataMember] public long duration {get;set;}
    [DataMember] public int count {get;set;}
    public string Action {
        get{
            switch(activity){
              case "commandExecution":return "執行指令";
              case "fileChange":return "修改檔案";
              case "agentMessage":return "回覆訊息";
              case "userMessage":return "收到輸入";
              case "reasoning":return "推理";
              case "webSearch":return "網路搜尋";
              case "mcpToolCall":return "工具呼叫";
              case "plan":return "規劃";
              default:return "未提供";
            }
        }
    }
 }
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
    void Summary(Window owner,AiJob job){
        var t=job.Tab;var record=job.Record;int epoch=job.Epoch;
        var d=Sheet("工作摘要",680,512);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page(JobTitle(job),record.Name+"   ·   "+t.Target.Endpoint+"    ·    "+record.ShortId);
        var summary=Info("狀態    "+workLabels[(int)record.State]+
            (record.since>0?"\n工作階段已建立    "+Age(NowSeconds()-record.since):"")+
            "\n目錄    "+record.cwd+"\n"+LinkHint(job),"#E6EFFC");page.Children.Add(summary);
        var extra=Info(record.tool=="codex"?"正在取得最近一輪的活動類型…":"Claude Code 僅提供工作狀態與等待原因。");
        page.Children.Add(extra);
        var git=Info("可另外讀取整個 Git 工作區的變更。可能包含其他人或工具的修改。");
        page.Children.Add(git);root.Children.Add(Scroll(page));
        var stats=PeekAction("統計工作區變更",delegate{});var diff=PeekAction("Git Diff",()=>Changes(d,t,record.cwd));
        foot.Children.Add(stats);foot.Children.Add(diff);foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        stats.IsEnabled=FilePick.Absolute(record.cwd);
        stats.Click+=async delegate{
            if(!Live(t,epoch)||!stats.IsEnabled||MessageBox.Show(d,"讀取這個受信任目錄的 Git 差異並統計？\n\n"+t.Target.Endpoint+
                "\n"+record.cwd,"工作區變更",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            stats.IsEnabled=diff.IsEnabled=false;git.Text="讀取中…";
            try{
                var set=ReadChanges(await Query(t,epoch,Sftp.GitDiff,record.cwd));
                git.Text="Git   ·   "+set.branch+"    "+ChangeCounts(set)+"\n含暫存區和未暫存變更。未追蹤檔案只計檔數。";
            }catch(Exception ex){git.Text=ex.Message;}
            finally{stats.IsEnabled=diff.IsEnabled=true;}
        };
        d.ContentRendered+=async delegate{
            if(record.tool=="claude"){
                if(record.reason=="permission prompt")extra.Text="等待核准工具操作";
                if(record.reason=="sandbox request")extra.Text="等待沙箱權限確認";
                if(record.reason=="input needed")extra.Text="等待使用者回答";
                if(record.reason=="worker request"||record.reason=="dialog open")extra.Text="等待使用者處理互動要求";
                return;
            }
            stats.IsEnabled=diff.IsEnabled=false;
            try{
                var item=ReadReport<TurnSummary>(await Query(t,epoch,Sftp.Summary,record.key));
                if(item==null||item.error!=null)throw new InvalidDataException();
                extra.Text="最近活動    "+item.Action+"    ·    "+item.count+" 項事件";
                if(item.duration>0)extra.Text+="\n最近一輪耗時    "+Age(item.duration/1000);
                else if(item.started>0&&record.State==WorkState.Running)extra.Text+="\n本輪已進行    "+Age(NowSeconds()-item.started);
            }catch(Exception){extra.Text="此工作未提供可讀取的活動摘要。";}
            finally{stats.IsEnabled=FilePick.Absolute(record.cwd);diff.IsEnabled=true;}
        };
        d.ShowDialog();
    }
    static string[] HealthRows(byte[] data){
        var lines=SafeLines(data).ToArray();string[] bins={"python3","git","tmux","codex","claude"};
        if(lines.Length!=6||lines[0]!="PW1")throw new IOException("主機未提供完整檢查結果。");
        return bins.Select((name,i)=>{
            var fields=lines[i+1].Split(new[]{'|'},3);
            if(fields.Length!=3||fields[0]!=name||Regex.IsMatch(fields[2],@"[\p{Cc}\p{Cf}]"))throw new InvalidDataException();
            string label=fields[1]=="ok"?"可用":fields[1]=="empty"?"目前沒有工作階段":
                fields[1]=="missing"?"找不到程式":fields[1]=="found"?"已安裝，未驗證版本":"請檢查版本或功能";
            return name+"    ·    "+label+(fields[2]==""?"":"    ·    "+fields[2]);
        }).ToArray();
    }
    void Health(Session t){
        int epoch=t.Epoch;
        var d=Sheet("遠端環境健康檢查",690,526);
        var root=Body(d);var foot=Footer(root);
        var page=Page("遠端環境健康檢查",t.Target.Endpoint+
            "\n透過目前 SSH 連線檢查非互動 PATH、版本、tmux 是否可用及兩套 CLI 的說明選項。請只檢查信任的主機。");
        var items=new StackPanel();page.Children.Add(items);
        var note=Info("不安裝工具，也不讀取 AI 對話。檢查不代表帳號已登入或共用服務已啟動。");
        page.Children.Add(note);root.Children.Add(Scroll(page));
        var check=Link("開始檢查",delegate{},true);foot.Children.Add(Link("關閉",()=>d.Close()));foot.Children.Add(check);
        check.Click+=async delegate{
            check.IsEnabled=false;items.Children.Clear();note.Text="檢查中…";
            try{
                foreach(var row in HealthRows(await Query(t,epoch,Sftp.Health)))
                    items.Children.Add(Info(row,row.Contains("可用")?"#72DFC0":"#F4BD78"));
                note.Text="官方狀態需 Python 3.8 以上與對應 CLI，綁定新工作另需 tmux。版本檢查不驗證帳號與共用服務。";
            }catch(Exception ex){note.Text="檢查失敗。"+ex.Message;}
            finally{check.IsEnabled=true;}
        };
        d.ShowDialog();
    }
 }
}
