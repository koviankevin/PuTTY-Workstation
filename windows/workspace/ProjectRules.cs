using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 public sealed class FolderProfile {
    public string Root="",Mappings="",Words="";
    public string[] Artifacts;
 }
 internal partial class Workspace {
    static FolderProfile BestProfile(IEnumerable<FolderProfile> profiles,string path){
        if(!FilePick.Absolute(path)||path.Contains("//")||path.Split('/').Any(x=>x==".."||x=="."))return null;
        return profiles.Where(x=>path==x.Root||path.StartsWith(x.Root.TrimEnd('/')+"/",StringComparison.Ordinal))
            .OrderByDescending(x=>x.Root.Length).FirstOrDefault();
    }
    static FolderProfile[] ProfilesFor(Session t){
        if(String.IsNullOrEmpty(t.Target.User)||!Directory.Exists(Path.Combine(HomePath,"FolderProfiles")))return new FolderProfile[0];
        return HistoryRead<FolderProfile>("FolderProfiles",t);
    }
    static void StoreProfile(Session t,FolderProfile profile,bool remove){
        var all=ProfilesFor(t).Where(x=>x.Root!=profile.Root).ToList();
        if(!remove)all.Add(profile);
        if(all.Count>32)throw new IOException("每個站台最多 32 個專案。");
        HistoryWrite("FolderProfiles",t,all);
    }
    static async Task<FolderProfile> ActiveProfile(Session t,int epoch){
        var all=ProfilesFor(t);
        if(all.Length==0)return null;
        string path=await TerminalDirectory(t,epoch);
        if(path==null)throw new IOException("無法核對目前窗格目錄，請回到即時畫面後重試。");
        return BestProfile(all,path);
    }
    static string[] LogTerms(string text){
        return text.Split(',', '，').Select(s=>s.Trim()).Where(s=>s!="").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    async void ProjectSettings(Session t){
        if(String.IsNullOrEmpty(t.Target.User)){Warn("請先在站台指定登入帳號。");return;}
        int epoch=t.Epoch;
        try{
            string cwd=await TerminalDirectory(t,epoch);
            if(active!=t||!Live(t,epoch)||!w.IsEnabled)return;
            var all=ProfilesFor(t).OrderBy(x=>x.Root).ToArray();
            var match=BestProfile(all,cwd);
            var d=Sheet("專案辨識",705,625);var body=Body(d);var foot=Footer(body);
            var page=Page("專案辨識","目前目錄    "+(cwd??"無法確認")+"    ·    依最長的完整目錄前綴匹配。");
            var choice=Choice(page,"專案",new[]{"新增專案"}.Concat(all.Select(x=>x.Root)).ToArray(),Array.IndexOf(all,match)+1);
            var folder=Input(page,"專案根目錄","",4096);
            var rules=Input(page,"路徑對應（選填，每行一組，例如 /build => /work/app）","",16384);
            rules.Height=74;rules.AcceptsReturn=true;rules.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            var terms=Input(page,"日誌通知預設關鍵字（開啟通知時可修改）","",320);
            var info=Info("");page.Children.Add(info);body.Children.Add(Scroll(page));
            var remove=PeekAction("移除專案",delegate{});foot.Children.Add(remove);
            Func<FolderProfile> current=()=>choice.SelectedIndex>0?all[choice.SelectedIndex-1]:null;
            Action render=()=>{
                var p=current();
                remove.IsEnabled=folder.IsReadOnly=p!=null;
                folder.Text=p==null?cwd??"":p.Root;
                rules.Text=p==null?"":p.Mappings;terms.Text=p==null?"":p.Words;
                info.Text=p!=null&&p.Artifacts!=null?"產物目錄    "+p.Artifacts[0]:
                    "進入此專案後，從「編譯產物與檔案通知」另存此專案的規則。";
            };
            choice.SelectionChanged+=delegate{render();};render();
            remove.Click+=delegate{
                if(current()==null||!Live(t,epoch)||MessageBox.Show(d,"移除此專案的對應與規則？檔案會保留。","移除專案",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{
                    StoreProfile(t,current(),true);
                    if(t.Artifacts!=null&&t.Artifacts.Project==current().Root)StopArtifacts(t);
                    d.Close();
                }catch(Exception ex){info.Text=ex.Message;}
            };
            foot.Children.Add(PeekAction("取消",()=>d.Close()));
            foot.Children.Add(Link("儲存",delegate{
                if(!Live(t,epoch))return;
                try{
                    string root=folder.Text.Trim().TrimEnd('/');
                    if(root=="")throw new IOException("請指定 / 下的專案目錄。");
                    if(current()==null&&all.Any(x=>x.Root==root))throw new IOException("此目錄已有設定，請從上方選取。");
                    var p=new FolderProfile{Root=root,Mappings=rules.Text,Words=terms.Text.Trim(),Artifacts=current()==null?null:current().Artifacts};
                    new SourcePaths{Root=root,Mappings=p.Mappings}.Rules().ToArray();
                    if(LogTerms(p.Words).Length>12)throw new IOException("最多 12 個日誌關鍵字。");
                    StoreProfile(t,p,false);d.Close();
                }catch(Exception ex){info.Text=ex.Message;}
            },true));d.ShowDialog();
        }catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
    }
 }
}
