using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workstation {
 public sealed class JumpUse {
    public string Id;
    public int Count;
    public long Last;
    public bool Pin;
 }
 internal partial class Workspace {
    static string LocalId(string value){
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
    }
    static LocalRecord ActivityFile(string kind,Session tab){
        return new LocalRecord(kind,Path.Combine(HomePath,kind,(tab==null?"desktop":LocalId(Receipt.SiteKey(tab)))+".dat"));
    }
    static T[] HistoryRead<T>(string kind,Session tab){
        using(var f=ActivityFile(kind,tab))return File.Exists(f.FileName)?f.Read<T[]>():new T[0];
    }
    static void HistoryWrite<T>(string kind,Session tab,IEnumerable<T> rows){
        var items=rows.ToArray();
        using(var f=ActivityFile(kind,tab)){
            if(items.Length==0)f.Delete();else f.Write(items);
        }
    }
    // Never persist snippets or remote search results as palette labels.
    sealed class Usage {
        readonly Dictionary<string,JumpUse> rows=new Dictionary<string,JumpUse>();
        internal Usage(){
            try{foreach(var row in HistoryRead<JumpUse>("JumpUsage",null))rows[row.Id]=row;}
            catch(Exception){Unavailable=true;}
        }
        internal bool Unavailable;
        internal JumpUse Get(JumpResult hit){
            JumpUse row;
            return hit.Id!=null&&rows.TryGetValue(hit.Id,out row)?row:null;
        }
        internal void Record(JumpResult hit,bool pin){
            if(hit.Id==null||Unavailable)return;
            var row=Get(hit)??new JumpUse{Id=hit.Id};
            if(pin)row.Pin=!row.Pin;
            else{row.Count=Math.Min(1000000,row.Count+1);row.Last=DateTime.UtcNow.Ticks;}
            rows[hit.Id]=row;
            try{HistoryWrite("JumpUsage",null,rows.Values.OrderByDescending(x=>x.Pin).ThenByDescending(x=>x.Last).Take(400));}
            catch(Exception){Unavailable=true;}
        }
        internal double Rank(JumpResult hit,long now){
            var row=Get(hit);
            if(row==null)return 0;
            return (row.Pin?10000:0)+Math.Min(40,Math.Log(1+row.Count,2)*5)+
                (row.Last==0?0:35/(1+Math.Max(0,(double)(now-row.Last)/TimeSpan.TicksPerDay)));
        }
    }
    static int WordScore(string text,string word){
        if(String.IsNullOrEmpty(text))return -1;
        int pos=text.IndexOf(word,StringComparison.OrdinalIgnoreCase);
        if(pos>=0)return text.Length==word.Length?110:pos==0?95:80;
        if(word.Length<2)return -1;
        int i=0,first=-1;
        for(int n=0;n<text.Length;n++){
            if(Char.ToUpperInvariant(text[n])!=Char.ToUpperInvariant(word[i]))continue;
            if(first<0)first=n;
            if(++i==word.Length)return 44-Math.Min(35,n-first+1-i);
        }
        return -1;
    }
    static int JumpScore(JumpResult r,string[] terms){
        int total=0;
        foreach(string term in terms){
            int name=WordScore(r.Title,term);
            int other=Math.Max(WordScore(r.Keywords,term),Math.Max(WordScore(r.Type,term),WordScore(r.Detail,term)));
            if(name<0&&other<0)return -1;
            total+=Math.Max(name<0?-1:20+name,other);
        }
        return total;
    }

    internal sealed class DirectoryTrail {
        readonly List<string> items=new List<string>();
        int cursor=-1;
        internal string Step(int offset){
            int i=cursor+offset;return i>=0&&i<items.Count?items[i]:null;
        }
        // Advance the cursor only after the server returned the requested directory.
        internal void Accept(string path,int offset){
            if(offset!=0&&Step(offset)==path){cursor+=offset;return;}
            if(Step(0)==path)return;
            if(cursor+1<items.Count)items.RemoveRange(cursor+1,items.Count-cursor-1);
            items.Add(path);if(items.Count>80)items.RemoveAt(0);
            cursor=items.Count-1;
        }
    }
    static void RememberDocument(Session tab,string path){
        if(tab==null||String.IsNullOrEmpty(path)||path.Length>4096||String.IsNullOrEmpty(tab.Target.User))return;
        try{
            var all=HistoryRead<string>("RecentFiles",tab);
            if(all.FirstOrDefault()!=path)HistoryWrite("RecentFiles",tab,new[]{path}.Concat(all.Where(s=>s!=path)).Take(32));
        }catch(Exception){ /* A busy local record must not prevent opening a preview. */ }
    }
    void HistoryMove(Session t,int step){
        if(active!=t||!Live(t,t.Epoch)||t.Files.Busy)return;
        string path=t.Trail.Step(step);if(path==null)return;
        t.Files.Open=true;Request(t,Sftp.List,path,null,historyStep:step);
    }
    void RecentDocuments(Session t){
        try{
            if(String.IsNullOrEmpty(t.Target.User)){Warn("請先在站台指定登入帳號，才能保存最近開啟的檔案。");return;}
            int epoch=t.Epoch;
            var paths=HistoryRead<string>("RecentFiles",t);
            var d=Sheet("最近開啟的檔案",680,458);var root=Body(d);var foot=Footer(root);
            var note=Info(Tag(t.Target)+"    ·    "+(paths.Length==0?"尚無檔案":"重新讀取目前的遠端內容。只記住路徑。"));
            DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
            var list=StudioList();root.Children.Add(list);
            foreach(var path in paths)list.Items.Add(StudioItem(path,Path.GetFileName(path),path));
            if(paths.Length>0)list.SelectedIndex=0;
            Action open=async delegate{
                var row=list.SelectedItem as ListBoxItem;
                if(row==null||t!=active||!Live(t,epoch))return;
                var path=(string)row.Tag;d.Close();
                try{await OpenRemote(w,t,epoch,path);}catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
            };
            list.MouseDoubleClick+=delegate{open();};
            list.KeyDown+=(o,e)=>{if(e.Key==Key.Enter){e.Handled=true;open();}};
            foot.Children.Add(PeekAction("清除紀錄",delegate{
                try{HistoryWrite("RecentFiles",t,new string[0]);d.Close();}catch(Exception ex){note.Text=ex.Message;}
            }));
            foot.Children.Add(PeekAction("關閉",()=>d.Close()));foot.Children.Add(Link("預覽",open,true));
            d.ShowDialog();
        }catch(Exception ex){Warn(ex.Message);}
    }
 }
}
