using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    sealed class JumpResult {
        internal string Type,Title,Detail,Keywords;
        internal Action Run;
        internal bool Matches(string value){
            string words=Type+" "+Title+" "+Detail+" "+Keywords;
            return value.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries)
                .All(word=>words.IndexOf(word,StringComparison.OrdinalIgnoreCase)>=0);
        }
    }
    IEnumerable<JumpResult> LocalResults(Session[] connected){
        foreach(var tab in connected){
            var t=tab;var epoch=t.Epoch;var site=t.Target;
            string info=Tag(site)+"   ·   "+site.Endpoint;
            yield return new JumpResult{Type="分頁",Title=Tag(site),Detail=site.Endpoint,Keywords=site.Group+" "+launchOptions[site.Launch],
                Run=()=>{if(Live(t,epoch))JumpTab(t);}};
            foreach(var value in site.Bookmarks.Split('\n').Where(FilePick.Absolute)){
                string folder=value;
                yield return new JumpResult{Type="書籤",Title=folder,Detail=info,Keywords="目錄 SFTP",
                    Run=()=>{if(Live(t,epoch))FilePrompt(w,t,folder,null);}};
            }
            int n=0;
            foreach(var cmd in site.Snippets.Split('\n')){
                int index=n++;
                if(String.IsNullOrWhiteSpace(cmd))continue;
                yield return new JumpResult{Type="指令",Title=cmd.TrimEnd('\r'),Detail=info,Keywords="常用指令",
                    Run=()=>{
                        if(!Live(t,epoch)||!JumpTab(t))return;
                        var parent=windows.FirstOrDefault(v=>v.active==t&&!v.closing);
                        if(parent!=null)parent.Snippet(t,index);
                    }};
            }
        }
        foreach(var value in db.All.OrderByDescending(x=>x.Favorite).ThenBy(x=>x.Name)){
            var site=value;
            yield return new JumpResult{Type="站台",Title=Tag(site),Detail=site.Endpoint+"   "+site.Group,
                Keywords=site.Favorite?"收藏":"",Run=()=>{if(db.All.Contains(site))Open(site.Copy());}};
        }
        yield return new JumpResult{Type="工具",Title="AI 工作台",Detail="Codex · Claude Code",Run=AiPanel};
        yield return new JumpResult{Type="工具",Title="待處理工作",Detail="核准 · 回答 · 異常",Run=()=>AgentPanel(true,null)};
        yield return new JumpResult{Type="工具",Title="通知中心",Detail="Ctrl + Shift + J",Run=Notifications};
        yield return new JumpResult{Type="工具",Title="專案工作區",Detail="工作區與連線組合",Run=()=>Projects(w)};
        yield return new JumpResult{Type="工具",Title="快捷鍵一覽",Detail="鍵盤 · 滑鼠 · 衝突",Keywords="tmux Vim Codex",Run=()=>KeyGuide(w,active==null?draft:active.Target,true)};
        var current=active;
        if(current==null)yield break;
        yield return new JumpResult{Type="工具",Title="Shell 整合",Detail="Bash、Zsh 指令時間軸",Run=()=>Timeline(w,current)};
        yield return new JumpResult{Type="工具",Title="指令區塊",Detail="耗時及輸出",Run=()=>CommandBlocks(current)};
        yield return new JumpResult{Type="工具",Title="斷線前畫面",Detail="最後一次快照",Run=()=>Previous(current)};
        yield return new JumpResult{Type="工具",Title="AI 審查與復原",Detail="Git 檢查點",Run=()=>Checkpoints(w,current,null)};
        yield return new JumpResult{Type="工具",Title="已貼圖片",Detail="清理",Run=()=>ImageShelf(current)};
        yield return new JumpResult{Type="工具",Title="傳輸佇列與目錄比對",Detail="SFTP 續傳",Run=()=>QueuePanel(current)};
        yield return new JumpResult{Type="工具",Title="AI 工作歷史",Detail=current.Target.Endpoint,Keywords="Resume Claude Codex",Run=()=>HistoryPanel(w,current)};
        yield return new JumpResult{Type="工具",Title="Git 工作台",Detail=current.Target.Endpoint,Keywords="Worktree",Run=()=>Trees(current)};
        yield return new JumpResult{Type="工具",Title="鍵盤與滑鼠診斷",Detail=current.Target.Endpoint,Keywords="tmux Shift",Run=()=>Diagnostics(current)};
        yield return new JumpResult{Type="工具",Title="轉送組合",Detail=current.Target.Endpoint,Keywords="Port forwarding",Run=()=>Projects(w,current)};
        yield return new JumpResult{Type="工具",Title="偵測開發服務",Detail=current.Target.Endpoint,Keywords="localhost",Run=()=>Services(w,current)};
        yield return new JumpResult{Type="工具",Title="遠端環境健康檢查",Detail=current.Target.Endpoint,Keywords="health",Run=()=>{if(active==current)Health(current);}};
        yield return new JumpResult{Type="工具",Title="Git Diff",Detail="檢視變更",Run=()=>Changes(w,current,ProjectRoot(current))};
        yield return new JumpResult{Type="工具",Title="tmux 工作台",Detail="所有主機",Run=TmuxPanel};
        yield return new JumpResult{Type="工具",Title="SFTP 檔案總管",Detail=current.Target.Endpoint,
            Run=()=>{if(active==current)ToggleFiles(true);}};
        yield return new JumpResult{Type="工具",Title="連接埠轉送",Detail="Port forwarding",Run=()=>{if(active==current)Tunnels(current);}};
    }
    JumpResult AgentResult(Session t,AgentRecord item,bool recent){
        int epoch=t.Epoch;
        string label=workLabels[(int)item.State];
        var link=Linked(t,item.Identity);
        if(link!=null)label+="    "+link.Name+"    "+link.Group;
        return new JumpResult{Type="AI",Title=item.Name+"    ·    "+label+"    "+item.cwd,
            Detail=Tag(t.Target)+"    ·    "+item.ShortId+(recent?"    ·    上次查詢":""),
            Keywords=item.key+" "+t.Target.Endpoint+(NeedsAction(item.State)?" 待處理":""),
            Run=()=>{if(Live(t,epoch)&&Ask("透過 SSH 更新 "+t.Target.Endpoint+" 的官方 AI 工作狀態和目錄？每 5 秒重新查詢。"))
                ShowAi(new[]{t},true,false,item.Identity);}};
    }
    JumpResult TmuxResult(TmuxRow row){
        var tab=row.Source;
        return new JumpResult{Type="tmux",Title=row.Name+"    $"+row.Id,Detail=Tag(tab.Target)+"    ·    "+tab.Target.Endpoint,
            Run=()=>{
                if(!Live(tab,row.Epoch))return;
                var match=ConnectedTabs().FirstOrDefault(t=>SameLogin(t,tab)&&t.Target.AttachedTo(row.SessionKey,row.Name));
                if(match!=null){JumpTab(match);return;}
                if(Ask("另開 SSH 分頁接回 "+tab.Target.Endpoint+" 的 tmux 工作階段 "+row.Name+"？")&&Live(tab,row.Epoch))
                    Open(row.Destination());
            }};
    }
    void QuickJump(){
        if(locked||closing||!w.IsEnabled)return;
        var tabsNow=ConnectedTabs();
        var d=Sheet("快速搜尋",748,526);
        var root=Body(d);
        var bar=new DockPanel{Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
        var button=PeekAction("查詢遠端",delegate{});button.IsEnabled=tabsNow.Length>0;
        DockPanel.SetDock(button,Dock.Right);bar.Children.Add(button);
        var scan=PeekAction("搜尋內容",delegate{});scan.IsEnabled=tabsNow.Length>0;
        DockPanel.SetDock(scan,Dock.Right);bar.Children.Add(scan);
        var search=new TextBox{FontSize=17,Height=40,MaxLength=140,Margin=new Thickness(0,0,10,0)};
        bar.Children.Add(search);
        var line=Label("","#9FB6CF",12);line.Margin=new Thickness(0,14,0,0);
        DockPanel.SetDock(line,Dock.Bottom);root.Children.Add(line);
        var list=new ListBox{ItemContainerStyle=PreviewItemStyle(),Background=ColorOf("#0F1722"),
            BorderThickness=new Thickness(0)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);root.Children.Add(list);
        string info="↑ ↓ 選擇    ·    Enter 開啟    ·    查詢遠端可加入 tmux 與 AI 工作";
        var local=LocalResults(tabsNow).ToArray();
        var remote=tabsNow.SelectMany(t=>t.RecentAgents.Select(item=>AgentResult(t,item,true))).ToList();
        Action render=delegate{
            var current=list.SelectedItem as ListBoxItem;
            list.Items.Clear();
            var matches=local.Concat(remote).Where(x=>x.Matches(search.Text)).ToArray();
            int index=0;
            foreach(var v in matches.Take(200)){
                var row=new DockPanel{Margin=new Thickness(10,10,10,10)};
                var type=Label(v.Type,"#6FE0C3",12);type.Width=56;row.Children.Add(type);
                var end=Label(v.Detail,"#A7BAD2",12);end.MaxWidth=252;end.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(end,Dock.Right);row.Children.Add(end);
                row.Children.Add(Label(v.Title,"#EEF4FF",14));
                if(current!=null&&current.Tag==v)index=list.Items.Count;
                list.Items.Add(new ListBoxItem{Content=row,Tag=v,ToolTip=v.Title+"\n"+v.Detail});
            }
            if(list.Items.Count>0){list.SelectedIndex=index;list.ScrollIntoView(list.SelectedItem);}
            line.Text=(matches.Length>200?"前 200 / ":"")+matches.Length+" 筆    ·    "+info;
        };
        Action choose=delegate{
            var item=list.SelectedItem as ListBoxItem;
            if(item==null||!button.IsEnabled&&tabsNow.Length>0)return;
            d.Close();
            if(!locked&&!closing)try{((JumpResult)item.Tag).Run();}catch(Exception ex){Warn(ex.Message);}
        };
        search.TextChanged+=delegate{render();};
        list.MouseDoubleClick+=delegate(object sender,MouseButtonEventArgs e){
            if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem)choose();
        };
        d.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.Enter&&!button.IsKeyboardFocusWithin){e.Handled=true;choose();}
            if((e.Key==Key.Down||e.Key==Key.Up)&&list.Items.Count>0){
                e.Handled=true;
                list.SelectedIndex=(list.SelectedIndex+(e.Key==Key.Down?1:list.Items.Count-1))%list.Items.Count;
                list.ScrollIntoView(list.SelectedItem);
            }
        };
        button.Click+=async delegate{
            if(!button.IsEnabled||locked)return;
            if(MessageBox.Show(d,"查詢以下連線的 tmux 清單和 AI 狀態？將透過 SSH 執行 tmux 與內建 Python 3 查詢，不擷取畫面。\n\n"+
               String.Join("\n",tabsNow.Select(t=>t.Target.Endpoint).Distinct()),"快速搜尋",MessageBoxButton.YesNo,
               MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            info="正在查詢遠端…";button.IsEnabled=false;remote.Clear();render();
            int errors=0;
            try{
                await Task.WhenAll(tabsNow.Select(async t=>{
                    int epoch=t.Epoch;
                    try{
                        var items=await ListTmux(t,epoch);
                        if(d.IsVisible&&Live(t,epoch))remote.AddRange(items.Select(TmuxResult));
                    }catch(Exception){errors++;}
                    if(!d.IsVisible||!Live(t,epoch))return;
                    try{
                        var data=await ReadAgents(t,epoch);
                        if(d.IsVisible&&Live(t,epoch)){
                            if(data.Note!=null)errors++;
                            remote.AddRange(data.jobs.Select(item=>AgentResult(t,item,false)));
                        }
                    }catch(Exception){errors++;}
                }));
            }finally{
                if(d.IsVisible&&!locked){
                    info=(errors==0?"已更新遠端清單":"部分遠端資料不可用")+"    ·    ↑ ↓ 選擇    ·    Enter 開啟";
                    button.IsEnabled=true;render();search.Focus();
                }
            }
        };
        scan.Click+=async delegate{
            var term=search.Text.Trim();
            if(term.Length==0){line.Text="請先輸入搜尋文字。";return;}
            if(!scan.IsEnabled||!button.IsEnabled||locked)return;
            bool deep=false;
            var epochs=tabsNow.Select(x=>x.Epoch).ToArray();
            var selected=SearchScope(d,tabsNow,term,out deep);if(selected==null)return;
            scan.IsEnabled=button.IsEnabled=search.IsEnabled=false;remote.Clear();info="正在查詢所選連線…";render();
            int skipped=0;
            try{
                foreach(var t in selected){
                    if(!d.IsVisible||locked)return;
                    if(!Live(t,epochs[Array.IndexOf(tabsNow,t)])){skipped++;continue;}
                    skipped+=await ScanContents(d,t,term,deep,remote);
                    if(d.IsVisible)render();
                }
            }finally{
                if(d.IsVisible&&!locked){
                    scan.IsEnabled=button.IsEnabled=search.IsEnabled=true;
                    info="內容快照   ·   略過或截短 "+skipped+" 項   ·   更換關鍵字請重新查詢";render();search.Focus();
                }
            }
        };
        render();d.ContentRendered+=delegate{search.Focus();};d.ShowDialog();
    }
 }
}
