using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    sealed class HostReport {
        internal StudioRow Left,Right;
        internal string Summary;
    }
    sealed class Change {
        internal string Name,Source,Dest,Hash,Previous;
        internal bool Folder;
        internal string Label {get{return (Folder?"新增目錄":Previous==null?"新增檔案":"更新檔案")+"    "+Name;}}
    }
    static List<Change> Changes(HostReport report,bool reverse){
        var src=reverse?report.Right:report.Left;
        var dst=reverse?report.Left:report.Right;
        var rows=new List<Change>();
        if(src.text=="file"){
            if(src.key!=dst.key)rows.Add(new Change{Name=src.path,Source=src.path,Dest=dst.path,Hash=src.key,Previous=dst.key});
            return rows;
        }
        var old=CheckTree(dst,dst.path,true).ToDictionary(x=>x.name,StringComparer.Ordinal);
        foreach(var entry in CheckTree(src,src.path,true).OrderBy(x=>x.name,StringComparer.Ordinal)){
            if(entry.name.Split('/').Any(Excluded))continue;
            TreeHit other;old.TryGetValue(entry.name,out other);
            if(entry.name.Split('/').Any(p=>p.StartsWith(".pw-")&&p.EndsWith(".part")))continue;
            if(other!=null&&(other.kind!=entry.kind||entry.kind=="dir"||other.value==entry.value))continue;
            string parent=entry.name;
            bool blocked=false;
            while(parent.Contains("/")){
                parent=parent.Substring(0,parent.LastIndexOf('/'));
                TreeHit ancestor;
                if(old.TryGetValue(parent,out ancestor)&&ancestor.kind!="dir"){blocked=true;break;}
            }
            if(blocked)continue;
            rows.Add(new Change{Name=entry.name,Source=src.path.TrimEnd('/')+"/"+entry.name,Dest=dst.path.TrimEnd('/')+"/"+entry.name,
                Folder=entry.kind=="dir",Hash=entry.kind=="dir"?null:entry.value,Previous=other==null?null:other.value});
        }
        return rows;
    }
    static List<FileTask> ChangePlan(Session from,Session to,List<Change> all,IEnumerable<Change> selected){
        var required=new HashSet<Change>(selected);
        var parents=all.Where(r=>r.Folder).ToDictionary(r=>r.Dest,StringComparer.Ordinal);
        foreach(var row in required.ToArray()){
            string path=row.Dest;Change parent;
            while(parents.TryGetValue(Sftp.Parent(path),out parent)){required.Add(parent);path=parent.Dest;}
        }
        var tasks=new List<FileTask>();
        var dirs=new Dictionary<string,FileTask>(StringComparer.Ordinal);
        foreach(var row in all.Where(required.Contains).OrderBy(r=>r.Dest.Length)){
            FileTask parent;dirs.TryGetValue(Sftp.Parent(row.Dest),out parent);
            if(!SafeTreePath(row.Source)||!SafeTreePath(row.Dest)||!row.Folder&&!ValidDigest(row.Hash))
                throw new InvalidDataException("路徑或摘要無法核對。");
            var task=new FileTask{Source=row.Source,Dest=row.Dest,From=from,To=to,Digest=row.Hash,
                NewFolder=row.Folder,ReplaceDigest=row.Previous,Parent=parent};
            if(task.NewFolder)dirs.Add(row.Dest,task);
            tasks.Add(task);
        }
        return tasks;
    }
    void SelectChanges(Window owner,Session first,Session second,HostReport report){
        int a=first.Epoch,b=second.Epoch;
        var d=Sheet("選擇同步",810,600);d.Owner=owner;
        var body=Body(d);var foot=Footer(body);
        var top=Page("差異同步","只傳勾選項目和必要的上層目錄。保留目的端多出的檔案，略過類型衝突與連結。");
        DockPanel.SetDock(top,Dock.Top);body.Children.Add(top);
        var left=first.Target.Endpoint+"   "+report.Left.path;
        var right=second.Target.Endpoint+"   "+report.Right.path;
        var way=Choice(top,"方向",new[]{left+"  →  "+right,right+"  →  "+left},0);
        var note=Info("");top.Children.Add(note);
        var box=new StackPanel();body.Children.Add(Scroll(box));
        var options=new Dictionary<CheckBox,Change>();
        List<Change> rows=null;
        Action render=delegate{
            rows=Changes(report,way.SelectedIndex==1);
            box.Children.Clear();options.Clear();
            foreach(var row in rows){
                var tick=Flag(box,row.Label,false);tick.ToolTip=row.Source+"\n→ "+row.Dest;
                options.Add(tick,row);
            }
            note.Text=rows.Count+" 項可選。選取目錄只建立該目錄。更新既有檔案前會另外確認。";
        };
        way.SelectionChanged+=delegate{render();};render();
        foot.Children.Add(PeekAction("勾選全部新增",()=>{foreach(var option in options)option.Key.IsChecked=option.Value.Previous==null;}));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));
        foot.Children.Add(Link("核對並同步",async delegate{
            try{
                bool rev=way.SelectedIndex==1;
                var jobs=ChangePlan(rev?second:first,rev?first:second,rows,options.Where(p=>p.Key.IsChecked==true).Select(p=>p.Value));
                if(jobs.Count==0){note.Text="請先勾選檔案或目錄。";return;}
                int updates=jobs.Count(q=>q.ReplaceDigest!=null);
                if(!Confirm(d,"確認差異同步",(rev?right:left)+"\n→ "+(rev?left:right)+"\n\n共 "+jobs.Count+" 項，含更新既有檔案 "+updates+
                    " 個。內容若有變更會停止該項。\n"+String.Join("\n",jobs.Where(q=>q.ReplaceDigest!=null).Take(8).Select(q=>q.Dest))))return;
                if(!Live(first,a)||!Live(second,b))throw new IOException("連線已變更，請重新比較。");
                d.IsEnabled=false;try{await AddBatchAsync(jobs);}finally{d.IsEnabled=true;}RecordNotice("差異同步",jobs.Count+" 項已排入傳輸佇列",jobs[0].To);
                d.Close();owner.Close();
            }catch(Exception ex){note.Text=ex.Message;}
        },true));
        d.ShowDialog();
    }
 }
}
