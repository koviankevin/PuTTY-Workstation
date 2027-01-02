using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workstation {
 internal partial class Workspace {
    sealed class PaneHit {
        internal string Token,Location,Text;
        internal static List<PaneHit> Decode(byte[] reply,out string summary){
            var lines=Encoding.ASCII.GetString(reply).TrimEnd('\n').Split('\n');
            if(lines.Length>181||!Regex.IsMatch(lines[0],@"^PW-PANES-1 \d{1,2} \d{1,2} [01]$"))
                throw new IOException("目前無法識別唯一的 tmux 連線，請確認登入狀態。");
            var header=lines[0].Split(' ');
            var result=new List<PaneHit>();
            foreach(var row in lines.Skip(1)){
                var m=Regex.Match(row,@"^(\d+ \d+ \$\d+ @\d+ %\d+ \d+) (\d+) (\d+) ([a-zA-Z0-9+/=]{1,2100})$");
                if(!m.Success)throw new InvalidDataException();
                result.Add(new PaneHit{Token=m.Groups[1].Value,Location="視窗 "+m.Groups[2].Value+"    ·    窗格 "+m.Groups[3].Value,
                    Text=CleanText(new UTF8Encoding(false,true).GetString(Convert.FromBase64String(m.Groups[4].Value)))});
            }
            summary=header[1]+" 個窗格   ·   略過 "+header[2]+" 個   ·   "+result.Count+" 筆"+(header[3]=="1"?"（部分結果）":"")+"   ·   雙擊切換，共用此工作階段的用戶也會切換";
            return result;
        }
    }
    void SearchPanes(Session t,string initial,bool overview=false){
        int epoch=t.Epoch;
        var d=Sheet(overview?"tmux 窗格快速切換":"tmux 跨窗格搜尋",860,510);var root=Body(d);var foot=Footer(root);
        var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var query=Input(head,"目前工作階段   ·   最多 64 個窗格，各取最近 5,000 行",initial,256);
        var note=Info("按 Enter 搜尋。複製模式中的窗格會略過。");head.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        var go=PeekAction("切換窗格",delegate{});var find=Link("搜尋",delegate{},true);
        bool busy=false;
        Func<bool,Task> run=async focus=>{
            var row=list.SelectedItem as ListBoxItem;
            if(busy||!Live(t,epoch)||t!=active||locked||focus&&row==null)return;
            bool browse=!focus&&String.IsNullOrWhiteSpace(query.Text);
            busy=true;go.IsEnabled=find.IsEnabled=query.IsEnabled=false;
            try{
                if(!focus)list.Items.Clear();
                note.Text=focus?"正在確認窗格…":"正在搜尋…";
                var data=await Query(t,epoch,Sftp.PaneSearch,focus?"focus "+((PaneHit)row.Tag).Token:
                    browse?"overview":"find "+Convert.ToBase64String(Encoding.UTF8.GetBytes(query.Text)));
                if(!d.IsVisible||!Live(t,epoch)||locked||active!=t)return;
                if(focus){
                    if(Encoding.ASCII.GetString(data)!="PW-FOCUS-1\n")throw new IOException("窗格已變更或正在複製模式，請重新搜尋。");
                    d.Close();JumpTab(t);return;
                }
                string summary;
                foreach(var hit in PaneHit.Decode(data,out summary))list.Items.Add(StudioItem(hit,hit.Location,hit.Text));
                note.Text=summary;
                if(list.Items.Count>0){list.SelectedIndex=0;list.Focus();var item=list.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;if(item!=null)item.Focus();}
            }catch(Exception ex){note.Text=ex.Message;}
            finally{busy=false;go.IsEnabled=find.IsEnabled=query.IsEnabled=true;}
        };
        go.Click+=async delegate{await run(true);};find.Click+=async delegate{await run(false);};
        list.MouseDoubleClick+=async (o,e)=>{if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem)await run(true);};
        list.KeyDown+=async (o,e)=>{if(e.Key==Key.Enter){e.Handled=true;await run(true);}};
        query.KeyDown+=async (o,e)=>{if(e.Key==Key.Enter){e.Handled=true;await run(false);}};
        foot.Children.Add(PeekAction("列出窗格",async ()=>{if(!busy){query.Clear();await run(false);}}));
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));foot.Children.Add(go);foot.Children.Add(find);
        d.ContentRendered+=async delegate{query.Focus();if(overview||initial!="")await run(false);};d.ShowDialog();
    }

    internal sealed class BuildRule {
        internal int Seconds,Condition;
        internal string Contains="";
        internal bool Keep,Snapshot;
        internal bool Matches(CommandEntry e){
            return Contains==""||e.Command.IndexOf(Contains,StringComparison.OrdinalIgnoreCase)>=0;
        }
        internal bool Accept(CommandEntry e){
            return e.Elapsed>=Seconds&&(Condition==0||(e.Status==0)==(Condition==1))&&Matches(e);
        }
    }
    void BuildAlerts(Session t){
        var d=Sheet("工作完成通知",660,590);var root=Body(d);var foot=Footer(root);
        var page=Page("工作完成通知","只套用本次連線的 Shell 整合紀錄。Windows 通知只列站台、耗時與結束碼。");
        var rule=t.BuildAlert??new BuildRule{Seconds=30};int epoch=t.Epoch;
        var seconds=Input(page,"至少執行幾秒（0 到 86400）",rule.Seconds.ToString(),5);
        var result=Choice(page,"通知條件",new[]{"成功或失敗","成功時","失敗時"},rule.Condition);
        var term=Input(page,"指令包含（留空代表任何指令）",rule.Contains,128);
        var keep=Flag(page,"加密保存符合指令文字的編譯摘要（含診斷，不限耗時與結果）",rule.Keep);
        var snapshot=Flag(page,"一併核對產物版本（最多 64 個檔案、合計 1 GiB）",rule.Snapshot);
        keep.IsEnabled=!String.IsNullOrEmpty(t.Target.User);
        snapshot.IsEnabled=keep.IsEnabled&&rule.Keep;
        keep.Click+=delegate{snapshot.IsEnabled=keep.IsChecked==true;};
        page.Children.Add(Info(keep.IsEnabled?"摘要可能含原始碼片段。只保留最近 40 筆，從「編譯歷史」清除。":"指定站台登入帳號後可儲存歷史。"));
        var note=Info(t.Recording?"已啟用 Shell 整合。":"儲存後可選擇 Shell 整合，回到提示符按 Enter 才會開始記錄。");
        page.Children.Add(note);root.Children.Add(Scroll(page));
        if(t.BuildAlert!=null)foot.Children.Add(PeekAction("恢復站台預設",()=>{t.BuildAlert=null;d.Close();}));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));
        foot.Children.Add(Link("儲存",()=>{
            int n;if(!Int32.TryParse(seconds.Text,out n)||n<0||n>86400){note.Text="請輸入 0 到 86400 的整數。";return;}
            if(!Live(t,epoch))return;
            t.BuildAlert=new BuildRule{Seconds=n,Condition=result.SelectedIndex,Contains=term.Text.Trim(),
                Keep=keep.IsChecked==true,Snapshot=keep.IsChecked==true&&snapshot.IsChecked==true};
            d.Close();if(!t.Recording)Timeline(w,t);
        },true));d.ShowDialog();
    }

    sealed class BuildDelta {
        internal List<BuildIssue> Added,Resolved,Kept;
        internal static BuildDelta Compare(string before,string after){
            return FromIssues(BuildIssue.Parse(before),BuildIssue.Parse(after));
        }
        internal static BuildDelta FromIssues(List<BuildIssue> a,List<BuildIssue> b){
            var old=new HashSet<string>(a.Select(x=>x.Message));var now=new HashSet<string>(b.Select(x=>x.Message));
            return new BuildDelta{Added=b.Where(x=>!old.Contains(x.Message)).ToList(),Resolved=a.Where(x=>!now.Contains(x.Message)).ToList(),
                Kept=b.Where(x=>old.Contains(x.Message)).ToList()};
        }
    }
    void CompareBuilds(Session t,CommandEntry current){
        int epoch=t.Epoch;
        var entries=t.Blocks.ToList();current=current??entries.FirstOrDefault();
        var older=entries.Skip(entries.IndexOf(current)+1);
        var previous=older.FirstOrDefault(e=>e.Command==current.Command)??older.FirstOrDefault();
        var d=Sheet("編譯結果比較",850,610);var root=Body(d);var foot=Footer(root);
        var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var inputs=new Grid();head.Children.Add(inputs);
        var options=new[]{"貼上編譯紀錄"}.Concat(entries.Select((e,i)=>"#"+(entries.Count-i)+"  ·  "+e.Status+"  ·  "+e.Elapsed+" 秒   "+e.Command)).ToArray();
        var boxes=new TextBox[2];
        for(int i=0;i<2;i++){
            inputs.ColumnDefinitions.Add(new ColumnDefinition());
            var panel=new StackPanel{Margin=new Thickness(3)};Grid.SetColumn(panel,i);inputs.Children.Add(panel);
            var pick=Choice(panel,i==0?"前一次":"這一次",options,entries.IndexOf(i==0?previous:current)+1);
            var edit=boxes[i]=new TextBox{AcceptsReturn=true,Height=78,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=1048576};
            panel.Children.Add(edit);
            Action select=()=>{edit.IsReadOnly=pick.SelectedIndex>0;edit.Text=edit.IsReadOnly?entries[pick.SelectedIndex-1].Output:"";};
            pick.SelectionChanged+=delegate{select();};select();
        }
        var note=Info("");head.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        Action compare=()=>{
            list.Items.Clear();
            try{
                var delta=BuildDelta.Compare(boxes[0].Text,boxes[1].Text);
                Action<string,List<BuildIssue>> add=(label,rows)=>{
                    foreach(var issue in rows)list.Items.Add(StudioItem(issue,label+"   ·   "+(issue.Warning?"警告":"錯誤")+"   "+issue.Path+":"+issue.Line,issue.Message));
                };
                add("新增",delta.Added);add("已解決",delta.Resolved);add("仍存在",delta.Kept);
                note.Text="新增 "+delta.Added.Count+"    已解決 "+delta.Resolved.Count+"    仍存在 "+delta.Kept.Count+
                    "    ·    僅比較所示文字，每份最多 500 筆。指令紀錄限 8192 字。雙擊預覽。";
            }catch(Exception ex){note.Text=ex.Message;}
        };
        foreach(var box in boxes)box.TextChanged+=delegate{list.Items.Clear();note.Text="內容有變更，請按比較。";};
        list.MouseDoubleClick+=delegate{
            var row=list.SelectedItem as ListBoxItem;if(row==null||!Live(t,epoch)||active!=t)return;
            var issue=(BuildIssue)row.Tag;d.Close();PickedFile(t,new FilePick{Name=issue.Path+":"+issue.Line});
        };
        foot.Children.Add(PeekAction("回到終端",()=>d.Close()));
        foot.Children.Add(PeekAction("收集產物",()=>{d.Close();if(Live(t,epoch))CollectArtifacts(t);}));
        foot.Children.Add(Link("比較",compare,true));compare();d.ShowDialog();
    }
 }
}
