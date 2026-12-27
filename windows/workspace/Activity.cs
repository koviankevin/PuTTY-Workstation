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

 internal partial class Workspace {
    static string TimeLabel(long seconds){
        if(seconds<=0||seconds>253402214400)return "時間未提供";
        return new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd  HH:mm");
    }
    static string Identity(StudioRow entry){
        Guid id;
        if((entry.tool!="codex"&&entry.tool!="claude")||!Guid.TryParseExact(entry.key,"D",out id)||
            !FilePick.Absolute(entry.path))throw new InvalidDataException("工作缺少可驗證的代號或路徑。");
        return entry.tool+"."+entry.key;
    }
    static string JobCaption(Session t,StudioRow item){
        var saved=Linked(t,Identity(item));string title=saved!=null&&saved.Name!=""?saved.Name:item.title;
        return (saved!=null&&saved.Star?"★  ":"")+(item.tool=="codex"?"Codex":"Claude Code")+
            "    ·    "+(String.IsNullOrWhiteSpace(title)?Brief(item.key):title);
    }
    void Activity(Window owner,Session t,int epoch,string tool,string key,string cwd){
        if(!Live(t,epoch)||!Confirm(owner,"工作完成報告",
            "透過 SSH 讀取此工作最近的指令、結果節錄、最後回覆和可用的用量資訊？可能含敏感資料。若有 Git 起點，將同時比較檔案清單。\n\n"+
            t.Target.Endpoint+"\n"+tool+"   "+key+"\n"+cwd))return;
        DisplayReport(owner,t,epoch,tool,key,cwd);
    }
    void DisplayReport(Window owner,Session t,int epoch,string tool,string key,string cwd){
        var d=Sheet("工作完成報告",850,648);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var page=Page("工作完成報告",t.Target.Endpoint+"    ·    "+tool+"    ·    "+Brief(key)+"    ·    "+cwd);
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var text=ReadOnlyText();text.Text="讀取中…";root.Children.Add(text);
        foot.Children.Add(PeekAction("成果與比對",()=>Results(d,t,epoch,Linked(t,tool+"."+key),cwd)));
        var diff=PeekAction("目前 Git Diff",()=>Changes(d,t,cwd));foot.Children.Add(diff);
        var handoff=PeekAction("工作交接",()=>Handoff(d,t,cwd,tool+"."+key,text.Text));
        handoff.IsEnabled=false;foot.Children.Add(handoff);
        foot.Children.Add(PeekAction("審查與復原",()=>Checkpoints(d,t,Linked(t,tool+"."+key))));
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        d.ContentRendered+=async delegate{
            diff.IsEnabled=false;
            var buffer=new StringBuilder();var mark=Linked(t,tool+"."+key);
            if(mark!=null&&FilePick.Absolute(mark.Root)&&ObjectId(mark.Base)){
                buffer.AppendLine("自 "+Brief(mark.Base)+" 以來的工作目錄變更    ·    含其他工作可能的修改");
                try{
                    var changes=await Studio(t,epoch,"delta",mark.Root,mark.Base);
                    buffer.AppendLine(String.IsNullOrEmpty(changes.text)?"未發現變更":CleanText(changes.text));
                }catch(Exception e){buffer.AppendLine(e.Message);}
            }else buffer.AppendLine("沒有記錄乾淨的 Git 起點，可另行查看目前的 Git Diff。");
            if(!d.IsVisible||!Live(t,epoch))return;
            try{
                var result=await Studio(t,epoch,"report",tool,key);
                buffer.Insert(0,"需求節錄\n"+CleanText(result.title??"未提供")+"\n\n");
                buffer.AppendLine().Append("Token 用量").Append(tool=="claude"?"（最近訊息）    ":"（工作累計）    ");
                buffer.Append(result.tokens>0?result.tokens.ToString("N0"):"未提供");
                buffer.Append("    ·    上下文剩餘估計    ").AppendLine(result.remaining>=0?result.remaining.ToString("N0"):"未提供");
                buffer.AppendLine().AppendLine(TestSummary(result.detail));
                buffer.AppendLine("\n最近指令與測試輸出節錄").AppendLine(CleanText(String.IsNullOrEmpty(result.detail)?"未提供":result.detail));
                buffer.AppendLine("\n最後回覆節錄").AppendLine(CleanText(String.IsNullOrEmpty(result.text)?"未提供":result.text));
            }catch(Exception ex){buffer.AppendLine("\n未取得工具紀錄。"+ex.Message);}
            text.Text=buffer.ToString();handoff.IsEnabled=Live(t,epoch);text.ScrollToHome();diff.IsEnabled=FilePick.Absolute(cwd);
        };
        d.ShowDialog();
    }
    async Task<Site> ResumeWork(Session t,int epoch,StudioRow item,bool fresh){
        var key=Identity(item);
        var mark=Linked(t,key);
        if(!fresh&&mark!=null&&!String.IsNullOrEmpty(mark.Pane)){
            var job=new AiJob{Tab=t,Epoch=epoch,Record=new AgentRecord{tool=item.tool,key=item.key}};
            var bound=await BoundJob(job);
            if(bound==null||bound.Row==null)throw new IOException("請重新查詢。");
            return bound.Row.Destination();
        }
        var data=await Studio(t,epoch,"resume",item.tool,item.path,item.key);
        if(item.key!=data.key||String.IsNullOrEmpty(data.pane)||!Site.ValidTarget(data.pane)||data.pane.Split('.').Length!=4)
            throw new IOException("找不到可接回的窗格，請先查看 tmux 清單。");
        var link=mark==null?new JobLink():mark.Clone();
        link.Pane=data.pane;link.Direct=null;
        SaveLink(t,key,link);
        var site=t.Target.Copy();site.Attach=data.pane;site.Launch=1;site.Check();return site;
    }
    void HistoryPanel(Window owner,Session t){
        var d=Sheet("AI 工作歷史",900,640);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);int epoch=t.Epoch;
        var page=Page("AI 工作歷史",t.Target.Endpoint+"    ·    讀取 Codex 共用服務及 Claude Code 本機歷史的目錄、標題與對話開頭。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var search=Input(page,"搜尋標題、路徑、分支、工作代號或分類","",160);
        var strip=new WrapPanel{Margin=new Thickness(0,6,0,0)};page.Children.Add(strip);
        var load=PeekAction("讀取最近工作",delegate{});strip.Children.Add(load);
        var stars=Flag(strip,"只顯示收藏",false);
        var note=Info("只在按下讀取後查詢。收藏和工作綁定一併儲存在本機。");DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        var list=StudioList();root.Children.Add(list);StudioRow[] rows=new StudioRow[0];
        var star=PeekAction("切換收藏",delegate{});var report=PeekAction("完成報告",delegate{});
        var reconnect=PeekAction("接回窗格",delegate{});var resume=Link("Resume",delegate{},true);
        foreach(var button in new[]{star,report,reconnect,resume})foot.Children.Add(button);
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        Func<StudioRow> selected=()=>list.SelectedItem==null?null:(StudioRow)((ListBoxItem)list.SelectedItem).Tag;
        Action buttons=delegate{
            var x=selected();var link=x==null?null:Linked(t,Identity(x));
            star.IsEnabled=report.IsEnabled=resume.IsEnabled=x!=null;
            reconnect.IsEnabled=link!=null&&!String.IsNullOrEmpty(link.Pane);
            star.Content=link!=null&&link.Star?"取消收藏":"收藏";
        };
        Action render=delegate{
            var was=selected();list.Items.Clear();
            foreach(var x in rows){
                var saved=Linked(t,Identity(x));string label=JobCaption(t,x);
                if(stars.IsChecked==true&&(saved==null||!saved.Star))continue;
                string desc=TimeLabel(x.stamp)+"     "+(x.branch??"")+"    ·    "+x.path+"    ·    "+Brief(x.key);
                string all=label+" "+desc+" "+x.key+" "+x.title+" "+(saved==null?"":saved.Group);
                if(!search.Text.Split(' ').All(s=>all.IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0))continue;
                var view=StudioItem(x,label,desc,saved!=null&&saved.Star);
                list.Items.Add(view);if(x==was)list.SelectedItem=view;
            }
            if(list.SelectedItem==null&&list.Items.Count>0)list.SelectedIndex=0;buttons();
        };
        list.SelectionChanged+=delegate{buttons();};search.TextChanged+=delegate{render();};stars.Click+=delegate{render();};
        load.Click+=async delegate{
            if(!Live(t,epoch))return;
            load.IsEnabled=foot.IsEnabled=false;note.Text="讀取中…";
            try{
                var data=await Studio(t,epoch,"history");
                if(data.entries==null)throw new InvalidDataException();
                foreach(var item in data.entries)Identity(item);
                rows=data.entries;render();
                note.Text="最近 "+rows.Length+" 項    ·    每套工具最多取 80 項，合併列出前 100 項。"+
                    (String.IsNullOrEmpty(data.text)?"":"   未取得 "+CleanText(data.text));
            }catch(Exception e){note.Text=e.Message;}finally{load.IsEnabled=foot.IsEnabled=true;}
        };
        star.Click+=delegate{
            var x=selected();if(x==null||!Live(t,epoch))return;
            try{
                string key=Identity(x);var old=Linked(t,key);var link=old==null?new JobLink():old.Clone();
                link.Star=!link.Star;SaveLink(t,key,link);render();
            }catch(Exception ex){note.Text=ex.Message;}
        };
        report.Click+=delegate{var x=selected();if(x!=null)Activity(d,t,epoch,x.tool,x.key,x.path);};
        bool waiting=false;
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(waiting&&!locked)e.Cancel=true;};
        Action<bool> open=async fresh=>{
            var x=selected();if(x==null||!Live(t,epoch)||waiting)return;
            if(!Confirm(d,"接續工作",(fresh?"在新的 tmux 工作階段啟動 Resume 並更新綁定？若原工作仍執行中，請先取消並接回舊窗格。":
                "重新登入並選取已綁定的 tmux 窗格？其他用戶端也可能看到切換。")+"\n\n"+t.Target.Endpoint+"\n"+x.tool+"    "+x.key+"\n"+x.path))return;
            waiting=true;root.IsEnabled=false;
            try{
                var site=await ResumeWork(t,epoch,x,fresh);
                waiting=false;if(!Live(t,epoch)||!d.IsVisible)return;
                d.Close();if(owner!=w&&owner.IsVisible)owner.Close();Open(site);
            }catch(Exception e){note.Text=e.Message;}finally{waiting=false;root.IsEnabled=true;}
        };
        reconnect.Click+=delegate{open(false);};resume.Click+=delegate{open(true);};
        render();d.ShowDialog();
    }
 }
}
