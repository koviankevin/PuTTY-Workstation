using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Workstation {
 public sealed class PreviewPlan {
    public string Path;
    public long Start,Size;
    public int Row;
    public bool Follow,Paused,Raw,Selected,Errors;
    public string[] Words;
    public string Filter;
    internal void Validate(){
        if(!FilePick.Absolute(Path)&&!(Path!=null&&Path.StartsWith("./")&&FilePick.Absolute(Path.Substring(1)))||
           Start<0||Size<Start||Row<0||Row>2097152||Words!=null&&(Words.Length>12||Words.Any(x=>String.IsNullOrWhiteSpace(x)||x.Length>320))||
           Filter!=null&&Filter.Length>140)throw new InvalidDataException();
    }
 }
 internal partial class Workspace {
    static PreviewPlan[] CaptureViews(Session t){
        var host=windows.FirstOrDefault(v=>v.tabs.Contains(t));
        if(host==null)return null;
        var result=new List<PreviewPlan>();
        foreach(var doc in host.documents.Where(d=>d.Tab==t)){
            if(!FilePick.Absolute(doc.Path)&&!doc.Path.StartsWith("./"))continue;
            var p=doc.State==null?new PreviewPlan():doc.State();
            p.Path=doc.Path;p.Selected=doc==host.currentDocument;
            p.Validate();result.Add(p);
        }
        return result.Count==0?null:result.ToArray();
    }
    static string PreviewSummary(SessionPlan p){
        if(p.Views==null||p.Views.Length==0)return "";
        return "    ·    預覽 "+p.Views.Length+"，追蹤 "+p.Views.Count(v=>v.Follow)+"，通知 "+p.Views.Count(v=>v.Words!=null&&v.Words.Length>0);
    }
    static async Task ReopenViews(Session t,int epoch,SessionPlan plan){
        if(plan.Views==null||plan.Views.Length==0||!Live(t,epoch))return;
        var host=windows.First(v=>v.tabs.Contains(t));
        if(String.IsNullOrEmpty(t.Target.User)){
            RecordNotice("未還原預覽","請先在站台指定登入帳號。",t);return;
        }
        foreach(var p in plan.Views.OrderBy(x=>x.Selected)){
            for(int i=0;i<100&&t.Files.Busy&&Live(t,epoch);i++)await Task.Delay(100);
            if(!Live(t,epoch)||host.closing||!host.tabs.Contains(t)||!MatchesSite(t.Target,plan))return;
            try{
                if(host.documents.Count>=12)throw new IOException("預覽分頁已滿。");
                await host.OpenRemote(host.w,t,epoch,p.Path,0,p);
            }catch(Exception ex){if(Live(t,epoch))RecordNotice("略過預覽",System.IO.Path.GetFileName(p.Path)+"    "+ex.Message,t);}
        }
    }
    static TextSlice ReadSaved(Session t,string path,ulong size,PreviewPlan p){
        if(p.Follow&&!p.Paused)return TextSlice.Read(t,path,size,Slice.Tail,0);
        if(p.Start>=0&&(ulong)p.Start<size&&(ulong)p.Size==size){
            var slice=TextSlice.Read(t,path,size,Slice.Next,p.Start);
            return slice;
        }
        p.Row=0;
        return TextSlice.Read(t,path,size,StartsAtTail(Path.GetFileName(path),size)?Slice.Tail:Slice.First,0);
    }

    // Reuse the existing per-view readers, never open another SSH connection.
    sealed class LogFeed {
        internal Window View;
        internal readonly List<LogLine> Lines=new List<LogLine>();
        internal int Revision;
        internal void Add(Window window,string source,TextSlice before,TextSlice next,bool reset){
            string content=next.Text;
            if(!reset&&before!=null){
                if(next.End<=before.End)return;
                int take=(int)Math.Min(next.End-before.End,next.TailBytes==null?0:next.TailBytes.Length);
                if(take==0)return;
                content=System.Text.Encoding.UTF8.GetString(next.TailBytes,next.TailBytes.Length-take,take).Replace("\r\n","\n");
            }
            string stamp=DateTime.Now.ToString("HH:mm:ss.fff");
            var rows=content.Split('\n');
            foreach(string row in rows.Skip(Math.Max(0,rows.Length-2001))){
                if(row.Trim().Length==0)continue;
                Lines.Add(new LogLine{View=window,Title=stamp+"    "+source,Text=row.Length>2048?row.Substring(0,2048)+"…":row,Error=LogError.IsMatch(row)});
            }
            if(Lines.Count>2000)Lines.RemoveRange(0,Lines.Count-2000);
            Revision++;
        }
    }
    sealed class LogLine {
        internal Window View;
        internal string Title,Text;
        internal bool Error;
        public override string ToString(){return Title+"    "+Text;}
    }
    static LogFeed feed;
    static IEnumerable<Document> LogDocuments(){
        return windows.Where(v=>!v.closing).SelectMany(v=>v.documents).Where(x=>x.Feed!=null);
    }
    void CombinedLogs(){
        if(feed!=null){feed.View.Activate();return;}
        var d=Sheet("合併日誌",940,600);
        var panel=Body(d);var page=Page("合併日誌","開啟文字預覽並啟用即時追蹤。按本機接收時間排列，雙擊回到來源。");
        DockPanel.SetDock(page,Dock.Top);panel.Children.Add(page);
        var bar=new WrapPanel();page.Children.Add(bar);
        var match=new TextBox{Height=34,Width=225,MaxLength=140,ToolTip="篩選關鍵字"};
        bar.Children.Add(match);
        var errors=Flag(page,"只看錯誤",false);page.Children.Remove(errors);bar.Children.Add(errors);
        var note=Info("");page.Children.Add(note);
        var list=StudioList();panel.Children.Add(list);
        var model=feed=new LogFeed{View=d};
        var known=new HashSet<Document>();int last=-1;
        Action refresh=delegate{
            if(locked||feed!=model||closing){d.Close();return;}
            var docs=LogDocuments().Where(doc=>doc.IsFollowing()).ToArray();
            foreach(var doc in docs)if(known.Add(doc))doc.Feed();
            var open=LogDocuments().Select(x=>x.View).ToArray();
            known.RemoveWhere(x=>!open.Contains(x.View));
            if(model.Lines.RemoveAll(x=>!open.Contains(x.View))!=0)model.Revision++;
            note.Text=docs.Length+" 份追蹤中    ·    最近 "+model.Lines.Count+" 行（最多 2,000）";
            if(last==model.Revision)return;
            last=model.Revision;
            var rows=model.Lines.Where(x=>(errors.IsChecked!=true||x.Error)&&x.ToString().IndexOf(match.Text,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            list.ItemsSource=rows;if(rows.Length>0)list.ScrollIntoView(rows.Last());
        };
        match.TextChanged+=delegate{last=-1;refresh();};
        errors.Click+=delegate{last=-1;refresh();};
        list.MouseDoubleClick+=delegate{
            var entry=list.SelectedItem as LogLine;if(entry==null)return;
            foreach(var host in windows){
                var doc=host.documents.FirstOrDefault(x=>x.View==entry.View);
                if(doc!=null){host.SelectDocument(doc);return;}
            }
        };
        var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        tick.Tick+=delegate{refresh();};
        d.Closed+=delegate{tick.Stop();model.Lines.Clear();known.Clear();feed=null;};
        d.Show();refresh();tick.Start();
    }
 }
}
