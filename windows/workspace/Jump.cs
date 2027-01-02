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
        internal string Type,Title,Detail,Keywords,Id;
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
            yield return new JumpResult{Type="分頁",Title=Tag(site),Detail=site.Endpoint,Keywords=site.Group,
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
        foreach(var value in SiteList().OrderByDescending(x=>x.Favorite).ThenBy(x=>x.Name)){
            var site=value;
            yield return new JumpResult{Type="站台",Title=Tag(site),Detail=site.Endpoint+"   "+site.Group,
                Keywords=site.Favorite?"收藏":"",Run=()=>{if(SiteList().Contains(site))Open(site.Copy());}};
        }
        yield return new JumpResult{Type="站台",Title="匯入 SSH 站台",Detail="PuTTY · OpenSSH config",Run=ImportSites};
        if(recentClosed.Count>0)yield return new JumpResult{Type="分頁",Title="重開剛關閉的分頁",Detail=recentClosed[0].Endpoint,Run=Reopen};
        yield return new JumpResult{Type="工具",Title="專案工作區",Detail="工作區與連線組合",Run=()=>Projects(w)};
        if(HasSnapshot())yield return new JumpResult{Type="工作區",Title="找回異常關閉的工作區",Detail="上次未正常結束",Run=()=>OfferSnapshot()};
        yield return new JumpResult{Type="工具",Title="快捷鍵一覽",Detail="鍵盤 · 滑鼠 · 衝突",Keywords="Vim",Run=()=>KeyGuide(w,active==null?draft:active.Target,true)};
        var current=active;
        if(current==null)yield break;
        if(!Live(current,current.Epoch)||Phase(current)!=7){
            yield return new JumpResult{Type="工具",Title="連線診斷",Detail=current.Target.Endpoint,Run=()=>ConnectionInfo(current)};
            if(current.Retrying){
                yield return new JumpResult{Type="工具",Title="立即重試",Detail=current.Target.Endpoint,Run=()=>{if(current.Retrying)Terminal.Control(current,14,0);}};
                yield return new JumpResult{Type="工具",Title="斷線前畫面",Detail=current.Target.Endpoint,Run=()=>Previous(current)};
            }
            yield break;
        }
        if(!String.IsNullOrEmpty(current.Target.User))
            yield return new JumpResult{Type="工具",Title="最近開啟的檔案",Keywords="recent files 歷史",Detail=current.Target.Endpoint,Run=()=>RecentDocuments(current)};
        if(current.Trail.Step(-1)!=null)yield return new JumpResult{Type="工具",Title="上一個目錄",Keywords="back",Detail=current.Trail.Step(-1),Run=()=>HistoryMove(current,-1)};
        if(current.Trail.Step(1)!=null)yield return new JumpResult{Type="工具",Title="下一個目錄",Keywords="forward",Detail=current.Trail.Step(1),Run=()=>HistoryMove(current,1)};
        yield return new JumpResult{Type="工具",Title="專案辨識",Keywords="project rules tmux",Detail="依目錄套用路徑、日誌和產物規則",Run=()=>ProjectSettings(current)};
        yield return new JumpResult{Type="工具",Title="編譯歷史",Keywords="build history",Detail="診斷、耗時與產物版本",Run=()=>BuildHistory(current)};
        yield return new JumpResult{Type="工具",Title="tmux 窗格快速切換",Keywords="pane list cwd",Detail="工作目錄、前景程式與末行摘要",Run=()=>SearchPanes(current,"",true)};
        yield return new JumpResult{Type="工具",Title="tmux 跨窗格搜尋",Keywords="pane find history",Detail="搜尋這個工作階段，雙擊切換窗格",Run=()=>SearchPanes(current,"")};
        yield return new JumpResult{Type="工具",Title="工作完成通知",Keywords="build 編譯 成功 失敗",Detail="Shell 整合 · 指令、秒數與結束碼",Run=()=>BuildAlerts(current)};
        yield return new JumpResult{Type="工具",Title="編譯結果比較",Keywords="build diff error",Detail="比較兩次指令的輸出或貼上編譯紀錄",Run=()=>CompareBuilds(current,null)};
        yield return new JumpResult{Type="工具",Title="編譯產物與檔案通知",Keywords="監看 下載 artifact tflite bin zip",Detail=current.Artifacts==null?"設定目錄、檔名及下載位置":"監看中 · 可停止或更改規則",Run=()=>ArtifactSettings(current)};
        yield return new JumpResult{Type="工具",Title="收集編譯產物",Keywords="下載 collect artifacts",Detail="套用已儲存的下載規則",Run=()=>CollectArtifacts(current)};
        yield return new JumpResult{Type="工具",Title="tmux 歷史搜尋",Detail="只讀取目前窗格一次",Run=()=>SearchOutput(current,"",true)};
        yield return new JumpResult{Type="工具",Title="傳輸排除規則",Keywords="ignore exclude",Detail="遞迴上傳、下載與同步",Run=()=>ExclusionSettings(w)};
        yield return new JumpResult{Type="工具",Title="合併日誌",Keywords="log tail",Detail="所有視窗中即時追蹤的文字檔",Run=CombinedLogs};
        yield return new JumpResult{Type="工具",Title="編譯結果",Keywords="gcc clang error warning traceback",Detail="從終端或 tmux 整理錯誤",Run=()=>SearchOutput(current,"",false,true)};
        yield return new JumpResult{Type="工具",Title="專案路徑對應",Detail=current.Target.Endpoint,Run=()=>PathSettings(current)};
        if(RemoteAvailable()){
            yield return new JumpResult{Type="檔案",Title="貼上遠端項目",Detail=remoteClip.Caption,Run=()=>PasteRemote(current,null)};
            yield return new JumpResult{Type="檔案",Title="清除遠端剪貼簿",Detail=remoteClip.Caption,Run=()=>remoteClip=null};
        }
        yield return new JumpResult{Type="工具",Title="遠端編輯歷史",Detail=current.Target.Endpoint,Run=()=>EditVersions(current)};
        yield return new JumpResult{Type="工具",Title="遠端檔案搜尋",Detail="檔名與內容",Keywords="grep find rg",Run=()=>SearchRemote(current,"",null)};
        yield return new JumpResult{Type="工具",Title="找回編輯草稿",Detail=current.Target.Endpoint,Run=()=>RecoverDrafts(current)};
        yield return new JumpResult{Type="工具",Title="跨主機比較",Detail="檔案或目錄",Keywords="diff",Run=()=>CompareHosts(current,current.Files.Directory)};
        yield return new JumpResult{Type="分頁",Title="複製連線到新分頁",Detail=current.Target.Endpoint,Run=()=>DuplicateTab(current)};
        if(!current.Target.NativeConfig)yield return new JumpResult{Type="分頁",Title="重新連線",Detail=current.Target.Endpoint,Run=()=>Reconnect(current)};
        yield return new JumpResult{Type="工具",Title="連線診斷",Detail=current.Target.Endpoint,Keywords="TCP DNS SSH 跳板 驗證",Run=()=>ConnectionInfo(current)};
        yield return new JumpResult{Type="工具",Title="Shell 整合",Detail="Bash、Zsh 指令時間軸",Run=()=>Timeline(w,current)};
        yield return new JumpResult{Type="工具",Title="指令區塊",Detail="耗時及輸出",Run=()=>CommandBlocks(current)};
        yield return new JumpResult{Type="工具",Title="斷線前畫面",Detail="最後一次快照",Run=()=>Previous(current)};
        yield return new JumpResult{Type="工具",Title="已貼圖片",Detail="清理",Run=()=>ImageShelf(current)};
        yield return new JumpResult{Type="工具",Title="傳輸佇列與目錄比對",Detail="SFTP 續傳",Run=()=>QueuePanel(current)};
        yield return new JumpResult{Type="工具",Title="鍵盤與滑鼠診斷",Detail=current.Target.Endpoint,Keywords="Shift",Run=()=>Diagnostics(current)};
        yield return new JumpResult{Type="工具",Title="轉送組合",Detail=current.Target.Endpoint,Keywords="Port forwarding",Run=()=>Projects(w,current)};
        yield return new JumpResult{Type="工具",Title="偵測開發服務",Detail=current.Target.Endpoint,Keywords="localhost",Run=()=>Services(w,current)};
        yield return new JumpResult{Type="工具",Title="遠端環境健康檢查",Detail=current.Target.Endpoint,Keywords="health",Run=()=>{if(active==current)Health(current);}};
        yield return new JumpResult{Type="工具",Title="SFTP 檔案總管",Detail=current.Target.Endpoint,
            Run=()=>{if(active==current)ToggleFiles(true);}};
        yield return new JumpResult{Type="工具",Title="連接埠轉送",Detail="Port forwarding",Run=()=>{if(active==current)Tunnels(current);}};
    }
    void QuickJump(){
        if(locked||closing||!w.IsEnabled)return;
        var tabsNow=ConnectedTabs();
        var d=Sheet("快速搜尋",748,526);
        var root=Body(d);
        var bar=new DockPanel{Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
        var scan=PeekAction("搜尋內容",delegate{});scan.IsEnabled=tabsNow.Length>0;
        DockPanel.SetDock(scan,Dock.Right);bar.Children.Add(scan);
        var files=PeekAction("遠端檔案",delegate{});files.Visibility=Vis(active!=null);
        DockPanel.SetDock(files,Dock.Right);bar.Children.Add(files);
        var search=new TextBox{FontSize=17,Height=40,MaxLength=140,Margin=new Thickness(0,0,10,0)};
        files.Click+=delegate{if(active!=null&&scan.IsEnabled){d.Close();SearchRemote(active,search.Text,null);}};
        bar.Children.Add(search);
        var line=Label("","#9FB6CF",12);line.Margin=new Thickness(0,14,0,0);
        DockPanel.SetDock(line,Dock.Bottom);root.Children.Add(line);
        var list=new ListBox{ItemContainerStyle=PreviewItemStyle(),Background=ColorOf("#0F1722"),
            BorderThickness=new Thickness(0)};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        string info="↑ ↓ 選擇    ·    Enter 開啟";
        var local=LocalResults(tabsNow).ToArray();
        var remote=new List<JumpResult>();
        var usage=new Usage();
        foreach(var v in local)v.Id=LocalId(v.Type+"\n"+v.Title+(v.Type=="工具"?"":"\n"+v.Detail));
        var recent=PeekAction("最近",delegate{});var pin=PeekAction("釘選",delegate{});
        var bottom=Footer(root);bottom.Children.Add(recent);bottom.Children.Add(pin);root.Children.Add(list);
        bool history=false;
        Func<JumpResult> selection=()=>list.SelectedItem==null?null:(JumpResult)((ListBoxItem)list.SelectedItem).Tag;
        list.SelectionChanged+=delegate{
            var hit=selection();var u=hit==null?null:usage.Get(hit);
            pin.IsEnabled=hit!=null&&hit.Id!=null&&!usage.Unavailable;
            pin.Content=u!=null&&u.Pin?"取消釘選":"釘選";
        };
        Action render=delegate{
            var current=list.SelectedItem as ListBoxItem;
            list.Items.Clear();
            var terms=search.Text.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
            long now=DateTime.UtcNow.Ticks;
            var ranked=local.Select(x=>new{hit=x,score=JumpScore(x,terms),row=usage.Get(x)}).Where(x=>x.score>=0);
            var matches=(history?ranked.Where(x=>x.row!=null&&x.row.Last!=0).OrderByDescending(x=>x.row.Last).Select(x=>x.hit):
                ranked.OrderByDescending(x=>x.score*100000.0+usage.Rank(x.hit,now)).Select(x=>x.hit)
                    .Concat(remote.Where(x=>x.Matches(search.Text)))).ToArray();
            int index=0;
            foreach(var v in matches.Take(200)){
                var row=new DockPanel{Margin=new Thickness(10,10,10,10)};
                var use=usage.Get(v);
                var type=Label((use!=null&&use.Pin?"★ ":"")+v.Type,"#6FE0C3",12);type.Width=56;row.Children.Add(type);
                var end=Label(v.Detail,"#A7BAD2",12);end.MaxWidth=252;end.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(end,Dock.Right);row.Children.Add(end);
                row.Children.Add(Label(v.Title,"#EEF4FF",14));
                if(current!=null&&current.Tag==v)index=list.Items.Count;
                list.Items.Add(new ListBoxItem{Content=row,Tag=v,ToolTip=v.Title+"\n"+v.Detail});
            }
            if(list.Items.Count>0){list.SelectedIndex=index;list.ScrollIntoView(list.SelectedItem);}
            else pin.IsEnabled=false;
            line.Text=(usage.Unavailable?"無法儲存使用紀錄    ":"")+(matches.Length>200?"前 200 / ":"")+matches.Length+" 筆    ·    "+info;
        };
        recent.Click+=delegate{history=!history;recent.Content=history?"全部":"最近";list.SelectedIndex=-1;render();search.Focus();};
        pin.Click+=delegate{var hit=selection();if(hit!=null){usage.Record(hit,true);render();search.Focus();}};
        Action choose=delegate{
            var item=list.SelectedItem as ListBoxItem;
            if(item==null||!scan.IsEnabled&&tabsNow.Length>0)return;
            d.Close();
            if(!locked&&!closing)try{var hit=(JumpResult)item.Tag;usage.Record(hit,false);hit.Run();}catch(Exception ex){Warn(ex.Message);}
        };
        search.TextChanged+=delegate{list.SelectedIndex=-1;render();};
        list.MouseDoubleClick+=delegate(object sender,MouseButtonEventArgs e){
            if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem)choose();
        };
        d.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.Enter&&(search.IsKeyboardFocusWithin||list.IsKeyboardFocusWithin)){e.Handled=true;choose();}
            if((e.Key==Key.Down||e.Key==Key.Up)&&list.Items.Count>0){
                e.Handled=true;
                list.SelectedIndex=(list.SelectedIndex+(e.Key==Key.Down?1:list.Items.Count-1))%list.Items.Count;
                list.ScrollIntoView(list.SelectedItem);
            }
        };
        scan.Click+=async delegate{
            var term=search.Text.Trim();
            if(term.Length==0){line.Text="請先輸入搜尋文字。";return;}
            if(!scan.IsEnabled||locked)return;
            var epochs=tabsNow.Select(x=>x.Epoch).ToArray();
            var selected=SearchScope(d,tabsNow,term);if(selected==null)return;
            scan.IsEnabled=search.IsEnabled=false;remote.Clear();info="正在查詢所選連線…";render();
            int skipped=0;
            try{
                foreach(var t in selected){
                    if(!d.IsVisible||locked)return;
                    if(!Live(t,epochs[Array.IndexOf(tabsNow,t)])){skipped++;continue;}
                    skipped+=await ScanContents(t,term,remote);
                    if(d.IsVisible)render();
                }
            }finally{
                if(d.IsVisible&&!locked){
                    scan.IsEnabled=search.IsEnabled=true;
                    info="內容快照   ·   略過或截短 "+skipped+" 項   ·   更換關鍵字請重新查詢";render();search.Focus();
                }
            }
        };
        render();d.ContentRendered+=delegate{search.Focus();};d.ShowDialog();
    }
 }
}
