using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workstation {
 internal partial class Workspace {
    sealed class SourcePaths {
        internal string Root="",Mappings="";
        internal static LocalRecord Record(Session t){
            using(var hash=SHA256.Create()){
                var id=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Receipt.SiteKey(t)))).Replace("-","");
                return new LocalRecord("SourcePaths",Path.Combine(HomePath,"SourcePaths",id+".dat"));
            }
        }
        internal static SourcePaths Load(Session t){
            if(!Directory.Exists(Path.Combine(HomePath,"SourcePaths")))return new SourcePaths();
            using(var store=Record(t)){
                if(!File.Exists(store.FileName))return new SourcePaths();
                var values=store.Read<string[]>();
                if(values.Length!=2||values.Any(x=>x==null))throw new InvalidDataException();
                var paths=new SourcePaths{Root=values[0],Mappings=values[1]};
                paths.Rules().ToArray();return paths;
            }
        }
        static bool Clean(string path){
            return path.Length>0&&path.Length<=4096&&!Regex.IsMatch(path,@"[\p{Cc}\p{Cf}\\]")&&
                !path.Contains("//")&&!path.Split('/').Any(x=>x==".."||x==".");
        }
        internal IEnumerable<KeyValuePair<string,string>> Rules(){
            if(Root!=""&&(!FilePick.Absolute(Root)||!Clean(Root)))throw new IOException("請指定遠端絕對目錄。");
            int count=0;
            foreach(string row in Mappings.Split('\n')){
                if(String.IsNullOrWhiteSpace(row))continue;
                var pair=row.Trim().Split(new[]{"=>"},StringSplitOptions.None).Select(x=>x.Trim().TrimEnd('/')).ToArray();
                if(++count>12||pair.Length!=2||!Clean(pair[0])||!Clean(pair[1])||!FilePick.Absolute(pair[1]))
                    throw new IOException("最多 12 筆，例如 /build/src => /home/me/src。");
                yield return new KeyValuePair<string,string>(pair[0],pair[1]);
            }
        }
        internal IEnumerable<string> Candidates(string name){
            if(name.StartsWith("./"))name=name.Substring(2);
            if(!Clean(name)||name.StartsWith("~/"))yield break;
            if(Root!=""&&!name.StartsWith("/"))yield return RemotePath(Root,name);
            foreach(var rule in Rules())
                if(name==rule.Key||name.StartsWith(rule.Key+"/",StringComparison.Ordinal))
                    yield return rule.Value+name.Substring(rule.Key.Length);
        }
    }
    void PathSettings(Session t){
        try{
            var settings=SourcePaths.Load(t);
            var d=Sheet("專案路徑對應",640,450);var panel=Body(d);var foot=Footer(panel);
            var page=Page("專案路徑對應",t.Target.Endpoint+"    ·    僅用於預覽。先找原路徑，找不到才套用對應。");
            var root=Input(page,"遠端專案根目錄（選填）",settings.Root,4096);
            var map=Input(page,"輸出中的前綴 => 遠端目錄（每行一組）",settings.Mappings,16384);
            map.Height=114;map.AcceptsReturn=true;map.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            var note=Info("例如 /build/src => /home/me/project/src");page.Children.Add(note);panel.Children.Add(Scroll(page));
            foot.Children.Add(Link("取消",()=>d.Close()));
            foot.Children.Add(Link("儲存",delegate{
                try{
                    var next=new SourcePaths{Root=root.Text.Trim(),Mappings=map.Text};
                    next.Rules().ToArray();
                    using(var file=SourcePaths.Record(t)){
                        if(next.Root==""&&String.IsNullOrWhiteSpace(next.Mappings))file.Delete();else file.Write(new[]{next.Root,next.Mappings});
                    }
                    d.Close();
                }catch(Exception ex){note.Text=ex.Message;}
            },true));d.ShowDialog();
        }catch(Exception ex){Warn(ex.Message);}
    }
    async Task<bool> MappedPreview(Session t,int epoch,string name,int line,string tried,string directory){
        var profiles=ProfilesFor(t);
        if(profiles.Length>0&&directory==null)directory=await TerminalDirectory(t,epoch);
        if(active!=t||!Live(t,epoch))return true;
        var match=BestProfile(profiles,directory);
        var paths=match==null?SourcePaths.Load(t):new SourcePaths{Root=match.Root,Mappings=match.Mappings};
        var options=paths.Candidates(name).Where(x=>x!=tried&&FilePick.Absolute(x)).Distinct().ToList();
        if(options.Count==0||t.Files.Busy)return false;
        t.Files.Busy=true;
        List<string> found;
        try{
            found=await Task.Run(()=>options.Where(x=>{
                if(t.Epoch!=epoch||t.Engine.HasExited)return false;
                try{return Previewable(FindRemote(t,Sftp.Parent(x),x.Substring(x.LastIndexOf('/')+1)));}
                catch(IOException){return false;}
            }).ToList());
        }finally{t.Files.Busy=false;}
        if(!Live(t,epoch)||active!=t||!w.IsEnabled)return true;
        if(found.Count==0)return false;
        var path=found[0];
        if(found.Count>1){
            var d=Sheet("選擇來源檔案",680,390);var body=Body(d);var foot=Footer(body);
            var list=StudioList();body.Children.Add(list);
            foreach(string candidate in found)list.Items.Add(candidate);
            path=null;
            Action choose=delegate{if(list.SelectedItem!=null){path=(string)list.SelectedItem;d.Close();}};
            list.MouseDoubleClick+=delegate{choose();};foot.Children.Add(Link("取消",()=>d.Close()));foot.Children.Add(Link("預覽",choose,true));d.ShowDialog();
        }
        if(path!=null&&Live(t,epoch)&&active==t)await OpenRemote(w,t,epoch,path,line);
        return true;
    }

    sealed class BuildIssue {
        internal string Path,Message;
        internal int Line;
        internal bool Warning;
        static readonly Regex pattern=new Regex(
            @"^\s*(?:(?:File ""(?<file>[^""]+)"", line (?<n>\d{1,9})\b)|(?:(?:%?(?<kind>Error|Warning)(?:-[\w-]+)?\s*:\s*)?(?<file>.+?)(?::(?<n>\d{1,9})(?::\d+)?|\((?<n>\d{1,9})(?:,\d+)?\))\s*:\s*(?(kind)|(?<kind>fatal error|error|warning|syntax error)\b)))",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(60));
        internal static BuildIssue FromLine(string row){
            if(row.Length<4||(!row.Contains(":")&&!row.Contains("File ")))return null;
            var m=pattern.Match(row);if(!m.Success)return null;
            string path=m.Groups["file"].Value.Trim();int n=Int32.Parse(m.Groups["n"].Value);
            if(n==0||path==""||path.StartsWith("<")||path.Contains("://")||Regex.IsMatch(path,@"[\\\p{Cc}\p{Cf}]"))return null;
            return new BuildIssue{Path=path,Line=n,Message=row.Trim(),Warning=String.Equals(m.Groups["kind"].Value,"warning",StringComparison.OrdinalIgnoreCase)};
        }
        internal static List<BuildIssue> Parse(string text){
            var result=new List<BuildIssue>();
            var seen=new HashSet<string>();
            using(var reader=new StringReader(text)){
                string row;
                while(result.Count<500&&(row=reader.ReadLine())!=null){
                    if(row.Length>4096)continue;
                    var issue=FromLine(row);if(issue!=null&&seen.Add(issue.Message))result.Add(issue);
                }
            }
            return result;
        }
    }
    static string DecodeHistory(byte[] data,out string cwd,out string pane){
        int end=Array.IndexOf(data,(byte)10);
        if(end<1||end>5550||data.Length>262144)throw new IOException("請先在目前連線進入 tmux，並離開複製模式。");
        var fields=Encoding.ASCII.GetString(data,0,end).Split(' ');
        if(fields.Length!=3||fields[0]!="PW-HISTORY-1"||!Regex.IsMatch(fields[1],@"\A%[0-9]{1,10}\z"))
            throw new IOException("無法確認目前 tmux 窗格。");
        pane=fields[1];cwd=PaneLocation.DirectoryName(fields[2]);
        return CleanText(Encoding.UTF8.GetString(data,end+1,data.Length-end-1)).Replace("\r\n","\n").Replace("\n","\r\n");
    }
 }
}
