using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {

 internal partial class Workspace {

    static string TestSummary(string transcript){
        var hits=Regex.Matches(transcript??"",@"(?i)\b(?:[0-9]{1,8}\s+(?:passed|failed|errors?|skipped|xfailed)|(?:passed|failed|skipped|errors?)\s*[:=]\s*\d{1,8})\b")
            .Cast<Match>().Select(x=>x.Value.Trim()).Take(12).ToArray();
        return hits.Length==0?"測試輸出未提供可辨識的統計。":"測試輸出節錄（未合計）    "+String.Join("   ·   ",hits);
    }
    static async Task<Dictionary<string,StudioRow>> ResultFiles(Session t,int epoch,JobLink job,string root,Action limited){
        var rows=new Dictionary<string,StudioRow>(StringComparer.Ordinal);
        if(job!=null&&ObjectId(job.Base)&&root==job.Root){
            var changes=await Studio(t,epoch,"review",root,job.Base);
            if(changes.limited)limited();
            foreach(var row in changes.entries??new StudioRow[0])rows[row.title]=row;
        }
        long stamp=job==null||job.Started==0?DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds():job.Started;
        var data=await Studio(t,epoch,"artifacts",root,stamp.ToString());
        if(data.limited)limited();
        foreach(var row in data.entries??new StudioRow[0]){
            if(String.IsNullOrEmpty(row.title)||row.path!=root.TrimEnd('/')+"/"+row.title||
                row.title.Split('/').Any(x=>x==".."||x=="."||x.Length==0))continue;
            row.detail=(rows.ContainsKey(row.title)?"Git  ·  ":"")+row.tokens.ToString("N0")+" B";rows[row.title]=row;
        }
        return rows;
    }
    void Results(Window parent,Session t,int epoch,JobLink job,string cwd){
        var rootDir=job!=null&&FilePick.Absolute(job.Root)?job.Root:cwd;
        if(!FilePick.Absolute(rootDir)||rootDir=="/"||!Live(t,epoch))return;
        var d=Sheet("成果與比對",895,625);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page("成果與比對",rootDir+"  ·  Git 變更及"+(job!=null&&job.Started>0?"啟動後":"近 24 小時")+"修改的圖片、報告等。可能含其他工作，時間依兩端時鐘。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        JobLink[] jobs;
        try{jobs=CheckpointList(t).Where(x=>x!=job&&x.Root!=rootDir).ToArray();}
        catch(IOException ex){MessageBox.Show(parent,ex.Message);return;}
        var pick=Choice(page,"同一主機的其他工作目錄",new[]{"只看此工作"}.Concat(jobs.Select(x=>(x.Name==""?x.Identity:x.Name)+"   ·   "+x.Root)).ToArray(),0);
        var note=Info("讀取中…");page.Children.Add(note);var list=StudioList();root.Children.Add(list);
        Action reload=async delegate{
            if(!pick.IsEnabled||!Live(t,epoch))return;
            pick.IsEnabled=false;list.Items.Clear();bool partial=false;
            try{
                var left=await ResultFiles(t,epoch,job,rootDir,()=>partial=true);
                var right=new Dictionary<string,StudioRow>();
                if(pick.SelectedIndex>0){
                    var other=jobs[pick.SelectedIndex-1];right=await ResultFiles(t,epoch,other,other.Root,()=>partial=true);
                }
                int count=0;
                foreach(string file in left.Keys.Union(right.Keys).OrderByDescending(x=>left.ContainsKey(x)&&right.ContainsKey(x)).ThenBy(x=>x)){
                    StudioRow a,b;left.TryGetValue(file,out a);right.TryGetValue(file,out b);
                    bool overlap=a!=null&&b!=null;if(overlap)count++;
                    list.Items.Add(StudioItem(new[]{a,b},file,(overlap?"兩邊同名，請檢查":a!=null?"此工作":"另一工作")+"    ·    "+((a??b).detail??"Git 變更"),overlap));
                }
                note.Text=list.Items.Count+" 個路徑    ·    "+count+" 個重疊，非衝突判定。"+(partial?" 已達掃描上限。":"");
                if(list.Items.Count>0)list.SelectedIndex=0;
            }catch(Exception ex){note.Text=ex.Message;}
            finally{pick.IsEnabled=true;}
        };
        Action<int> open=async side=>{
            var selected=list.SelectedItem as ListBoxItem;if(selected==null||!pick.IsEnabled||!Live(t,epoch))return;
            var pair=(StudioRow[])selected.Tag;
            pick.IsEnabled=false;
            try{
                if(side<2){
                    if(pair[side]==null){note.Text="此側沒有項目。";return;}
                    await OpenRemote(d,t,epoch,pair[side].path);
                }else{
                    if(pair.Any(x=>x==null)){note.Text="請選取兩邊同名的文字檔。";return;}
                    var a=await Studio(t,epoch,"open",pair[0].path);
                    var b=await Studio(t,epoch,"open",pair[1].path);
                    if(!d.IsVisible||!Live(t,epoch))return;
                    var view=Sheet("並排比對",1080,670);view.Owner=d;
                    var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
                    foreach(var item in new[]{a,b}){
                        var panel=new DockPanel{Margin=new Thickness(6)};
                        var title=Info(pair[item==a?0:1].path);DockPanel.SetDock(title,Dock.Top);panel.Children.Add(title);
                        var box=ReadOnlyText();box.Text=CleanText(Encoding.UTF8.GetString(Convert.FromBase64String(item.text??"")));panel.Children.Add(box);grid.Children.Add(panel);
                    }
                    view.Content=grid;view.ShowDialog();
                }
            }catch(Exception ex){note.Text=ex.Message;}finally{pick.IsEnabled=true;}
        };
        list.MouseDoubleClick+=delegate{open(0);};
        foot.Children.Add(PeekAction("預覽",()=>open(0)));foot.Children.Add(PeekAction("另一側",()=>open(1)));
        foot.Children.Add(PeekAction("並排文字",()=>open(2)));foot.Children.Add(Link("關閉",()=>d.Close(),true));
        pick.SelectionChanged+=delegate{reload();};d.ContentRendered+=delegate{reload();};d.ShowDialog();
    }
 }
}
