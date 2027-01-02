using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workstation {
 public sealed class BuildStamp {
    public string Id,Group,Diagnostics,Snapshot;
    public DateTime When;
    public int Status,Elapsed,Errors,Warnings;
    public string[] Versions=new string[0];
 }
 internal partial class Workspace {
    static BuildStamp Summarize(CommandEntry item,BuildRule rule){
        var issues=BuildIssue.Parse(item.Output);
        return new BuildStamp{Id=Guid.NewGuid().ToString("N"),When=DateTime.Now,Group=rule.Contains,
            Errors=issues.Count(x=>!x.Warning),Warnings=issues.Count(x=>x.Warning),
            Status=item.Status,Elapsed=item.Elapsed,Diagnostics=String.Join("\n",issues.Select(x=>x.Message)),
            Snapshot="未記錄產物"};
    }
    static string BuildTitle(BuildStamp r){
        return r.When.ToString("MM/dd HH:mm:ss")+"    ·    "+(r.Group==""?"工作":r.Group)+"    ·    "+
            (r.Status==0?"成功":"失敗 "+r.Status)+"    ·    "+r.Elapsed+" 秒";
    }
    static string BuildReport(BuildStamp row,BuildStamp older){
        if(older==null)return BuildTitle(row)+"\r\n"+row.Snapshot+"\r\n"+
            String.Join("\r\n",row.Versions)+"\r\n\r\n"+row.Diagnostics.Replace("\n","\r\n");
        var report=new StringBuilder(BuildTitle(older)+"\r\n→ "+BuildTitle(row)+"\r\n");
        var delta=BuildDelta.Compare(older.Diagnostics,row.Diagnostics);
        foreach(var group in new[]{new{Title="新增",Rows=delta.Added},new{Title="已解決",Rows=delta.Resolved},new{Title="仍存在",Rows=delta.Kept}}){
            report.AppendLine("\r\n"+group.Title+"    "+group.Rows.Count);
            foreach(var issue in group.Rows)report.AppendLine(issue.Message);
        }
        report.AppendLine("\r\n產物版本    "+older.Snapshot+" → "+row.Snapshot);
        if(older.Snapshot.StartsWith("SHA-256")&&row.Snapshot.StartsWith("SHA-256")){
            var a=older.Versions.ToDictionary(x=>x.Substring(65),x=>x.Substring(0,64));
            var b=row.Versions.ToDictionary(x=>x.Substring(65),x=>x.Substring(0,64));
            foreach(var name in a.Keys.Union(b.Keys)){
                string left,right;a.TryGetValue(name,out left);b.TryGetValue(name,out right);
                report.AppendLine((left==null?"新增":right==null?"未列出":left==right?"相同":"已更新")+"    "+name);
                if(left!=right)report.AppendLine((left??"—")+" → "+(right??"—"));
            }
        }
        return report.ToString();
    }
    static void StoreBuild(Session t,BuildStamp row,bool replace){
        using(var f=ActivityFile("BuildHistory",t)){
            var all=(File.Exists(f.FileName)?f.Read<BuildStamp[]>():new BuildStamp[0]).ToList();
            int index=all.FindIndex(x=>x.Id==row.Id);
            if(replace){
                // Do not recreate history cleared while the fingerprint request was running.
                if(index<0)return;
                all[index]=row;
            }else all.Insert(0,row);
            if(all.Count>40)all.RemoveRange(40,all.Count-40);
            while(all.Count>1&&Serialize(all.ToArray()).Length>3500000)all.RemoveAt(all.Count-1);
            f.Write(all.ToArray());
        }
    }
    static void KeepBuild(Session t,CommandEntry item){
        var rule=t.BuildAlert;
        if(rule==null||!rule.Keep||!rule.Matches(item)||String.IsNullOrEmpty(t.Target.User))return;
        try{
            var row=Summarize(item,rule);StoreBuild(t,row,false);
            t.PendingBuild=rule.Snapshot?row:null;
        }catch(Exception){RecordNotice("編譯歷史","無法儲存這次摘要，請檢查本機資料目錄。",t);}
    }
    static async void SnapshotBuild(Session t){
        // Only the newest event in a batch can describe the current remote files.
        var row=t.PendingBuild;t.PendingBuild=null;
        if(row==null||t.Files.Busy||!Live(t,t.Epoch))return;
        int epoch=t.Epoch;
        try{
            var project=await ActiveProfile(t,epoch);
            if(!Live(t,epoch)||t.Files.Busy)return;
            var rule=project==null?ArtifactRules.Load(t):project.Artifacts==null?null:ArtifactRules.Parse(project.Artifacts);
            if(rule==null)return;
            t.Files.Busy=true;
            try{
                row.Versions=await Task.Run(()=>{
                    Func<bool> stop=()=>t.Epoch!=epoch||locked||t.Files.Cancel;
                    var files=rule.Scan(t,stop);
                    if(files.Count>64||files.Sum(x=>(double)x.Size)>1073741824||files.Sum(x=>x.Remote.Length)>16000)
                        throw new IOException();
                    ArtifactRules.Fingerprints(t,files,null,stop);
                    return files.Select(x=>x.ContentHash+" "+x.Remote).ToArray();
                });
                row.Snapshot="SHA-256    "+row.Versions.Length+" 個檔案";
            }finally{t.Files.Busy=false;}
        }catch(Exception){row.Snapshot="無法核對產物或超過快照上限";}
        if(!Live(t,epoch))return;
        try{StoreBuild(t,row,true);}catch(Exception){RecordNotice("編譯歷史","無法更新產物摘要。",t);}
    }
    void BuildHistory(Session t){
        try{
            if(String.IsNullOrEmpty(t.Target.User)){Warn("請先在站台設定登入帳號。");return;}
            int epoch=t.Epoch;
            var rows=HistoryRead<BuildStamp>("BuildHistory",t);
            var d=Sheet("編譯歷史",820,555);var root=Body(d);var foot=Footer(root);
            var note=Info(Tag(t.Target)+"    ·    "+(rows.Length==0?"從「工作完成通知」勾選保存，啟用 Shell 整合後開始記錄。":
                "雙擊檢視。選一筆與上次同規則比較，或按 Ctrl 選兩筆。"));
            DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
            var list=StudioList();root.Children.Add(list);list.SelectionMode=SelectionMode.Extended;
            foreach(var row in rows)list.Items.Add(StudioItem(row,BuildTitle(row),"錯誤 "+row.Errors+"    警告 "+row.Warnings+"    ·    "+row.Snapshot));
            if(rows.Length>0)list.SelectedIndex=0;
            Action<bool> show=compare=>{
                var selected=list.SelectedItems.Cast<ListBoxItem>().Select(x=>(BuildStamp)x.Tag).OrderBy(x=>Array.IndexOf(rows,x)).ToArray();
                if(selected.Length<1||selected.Length>(compare?2:1)){note.Text="請選取要檢視的一筆或比較的兩筆。";return;}
                var current=selected[0];
                var old=selected.Length==2?selected[1]:rows.Skip(Array.IndexOf(rows,current)+1).FirstOrDefault(x=>x.Group==current.Group);
                if(compare&&old==null){note.Text="找不到前一次紀錄，可按 Ctrl 選取另一筆。";return;}
                try{string result=BuildReport(current,compare?old:null);d.Close();PlainView(compare?"編譯歷史比較":"編譯摘要",result);}
                catch(Exception ex){Warn(ex.Message);}
            };
            list.MouseDoubleClick+=delegate{show(false);};
            foot.Children.Add(PeekAction("工作完成通知",()=>{d.Close();if(Live(t,epoch))BuildAlerts(t);}));
            foot.Children.Add(PeekAction("清除紀錄",delegate{
                if(MessageBox.Show(d,"清除此站台與帳號的所有編譯摘要？","編譯歷史",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{HistoryWrite("BuildHistory",t,new BuildStamp[0]);d.Close();}catch(Exception ex){note.Text=ex.Message;}
            }));
            foot.Children.Add(PeekAction("檢視",()=>show(false)));
            foot.Children.Add(Link("比較",()=>show(true),true));d.ShowDialog();
        }catch(Exception ex){Warn(ex.Message);}
    }
 }
}
