using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    static ScrollViewer TextScroller(DependencyObject node){
        var viewer=node as ScrollViewer;
        if(viewer!=null)return viewer;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
            viewer=TextScroller(VisualTreeHelper.GetChild(node,i));
            if(viewer!=null)return viewer;
        }
        return null;
    }
    // The virtual list scrolls in items, the unwrapped text box in pixels.
    static double RowHeight(TextBox text){
        return text==null||text.LineCount<=0?1:Math.Max(1,text.ExtentHeight/text.LineCount);
    }
    static readonly Regex LogError=new Regex(@"\b(ERROR|FATAL|FAIL(?:ED|URE)?|PANIC|EXCEPTION)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static bool NewLog(TextSlice previous,TextSlice current){
        if(current.Size<previous.Size)return true;
        if(previous.End!=previous.Size||current.End!=current.Size||current.Start!=previous.Start)return false;
        return !current.Text.StartsWith(previous.Text,StringComparison.Ordinal);
    }
    Task ShowText(Window owner,Session t,int epoch,string path,string dir,string name,TextSlice initial,PreviewPlan saved=null){
        bool csv=Regex.IsMatch(name,@"(?i)\.(csv|tsv)$"),md=Regex.IsMatch(name,@"(?i)\.(md|markdown)$");
        bool hash=Regex.IsMatch(name,@"(?i)\.(py|sh|bash|ps1|toml|yaml|yml|tcl|pl|rb|ini|conf)$");
        Func<bool> dismiss=null;
        var d=Sheet("檔案預覽   ·   "+name,965,654,()=>dismiss!=null&&dismiss());d.Owner=owner;
        WrapPanel bar;var root=PreviewBody(d,t,path,csv?"表格":md?"Markdown":"UTF-8",out bar);
        var info=Label("","#A4BDD6",12);info.Margin=new Thickness(0,8,0,0);
        DockPanel.SetDock(info,Dock.Bottom);root.Children.Add(info);
        var find=new WrapPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,9)};
        DockPanel.SetDock(find,Dock.Top);root.Children.Add(find);
        var filterBar=new WrapPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,9)};
        DockPanel.SetDock(filterBar,Dock.Top);root.Children.Add(filterBar);
        var filter=new TextBox{Height=32,Width=222,MaxLength=140,ToolTip="目前載入的記錄，忽略大小寫"};
        var errors=new CheckBox{Content="只看錯誤",Foreground=ColorOf("#FFB8A8"),Margin=new Thickness(12,6,12,0)};
        filterBar.Children.Add(filter);filterBar.Children.Add(errors);
        var query=new TextBox{Width=260,Height=32,MaxLength=160,ToolTip="搜尋整份檔案",Margin=new Thickness(0,0,8,0)};
        find.Children.Add(query);
        var hit=Label("","#A3C0D9",13);
        var view=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,
            VerticalContentAlignment=VerticalAlignment.Stretch};root.Children.Add(view);
        var first=PeekAction("開頭",delegate{});var prev=PeekAction("上一段",delegate{});
        var next=PeekAction("下一段",delegate{});var tail=PeekAction("檔尾",delegate{});
        var follow=PeekAction("即時追蹤",delegate{});var toggle=PeekAction("原文",delegate{});
        var search=PeekAction("搜尋   Ctrl+F",delegate{});
        foreach(var b in new[]{search,toggle,first,prev,next,tail,follow})bar.Children.Add(b);
        bar.Children.Add(PeekAction("關閉",()=>d.Close()));
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
        var page=initial;
        var history=new TextHistory(initial);
        if(Regex.IsMatch(name,@"(?i)\.(csv|tsv|json|ya?ml|svg|vcd)$"))
            bar.Children.Insert(0,PeekAction(csv?"折線圖":name.EndsWith(".vcd",StringComparison.OrdinalIgnoreCase)?"波形":
                name.EndsWith(".svg",StringComparison.OrdinalIgnoreCase)?"基本圖形":"樹狀",()=>ShowFormat(d,name,PlainSlice(page))));
        bool raw=false,reading=false,closed=false,tracking=false;
        if(initial.FocusLine>0)csv=md=false;
        bool continuous=!csv&&!md,paused=false;
        int revision=0,layout=0;
        string summary="",eventNote="";
        bool log=Regex.IsMatch(name,@"(?i)(\.log(?:\.\d+)?|\.out|\.err|\.trace)$");
        string login=Receipt.SiteKey(t);
        var colors=LogColors.Load(t);
        long catchupEnd=0;
        var watch=new LogWatch();TextSlice cursor=null;
        string feedName=Tag(t.Target)+"    "+name;
        if(saved!=null){
            raw=saved.Raw;
            if(continuous){
                watch.Words=saved.Words??new string[0];
                filter.Text=saved.Filter??"";errors.IsChecked=saved.Errors;
                if(saved.Errors||filter.Text!="")filterBar.Visibility=Visibility.Visible;
            }
        }
        ScrollViewer scroll=null;
        Slice? pending=null;
        bool atTail=saved!=null?saved.Follow&&!saved.Paused:initial.FocusLine==0&&StartsAtTail(name,(ulong)initial.Size);
        var lines=new List<CodeRow>();int misses=0;
        ListBox code=null;TextBox plain=null;
        Action controls=delegate{
            first.IsEnabled=prev.IsEnabled=!reading&&page.Start>0;
            next.IsEnabled=!reading&&page.End<page.Size;
            tail.IsEnabled=!reading;
            follow.IsEnabled=!reading||tracking;
            follow.Content=tracking?"停止追蹤":"即時追蹤";
            follow.Background=ColorOf(tracking&&!paused?"#206653":"#253447");
            toggle.Content=raw?(csv?"表格":md?"排版":"行號與上色"):"原文";
            toggle.IsEnabled=!reading;
            bool partial=!find.IsVisible&&(page.Start>0||page.End<page.Size);
            first.Visibility=Vis(partial);
            prev.Visibility=next.Visibility=Vis(partial&&(!continuous||page.Text.IndexOf('\n')<0));
            follow.Visibility=Vis(continuous);
            tail.Visibility=Vis(!find.IsVisible&&continuous&&(partial||lines.Count>500||raw||paused));
        };
        Action status=delegate{
            info.Text=summary+eventNote+(paused?"    ·    已暫停，捲到底部恢復追蹤":
                tracking?"    ·    追蹤中    "+DateTime.Now.ToString("HH:mm:ss"):"");
            info.ToolTip=info.Text;
        };
        Action<bool,bool> track=(enabled,hold)=>{
            if(!enabled||!tracking){watch.Reset(page.Size);cursor=page.TailBytes==null?null:page;}
            pending=null;revision++;tracking=enabled;paused=enabled&&hold;misses=0;
            if(tracking&&!paused)timer.Start();else timer.Stop();
            status();controls();
        };
        Action<int?> draw=shift=>{
            // Anchor the row visible at completion, even if the user scrolled during SFTP I/O.
            bool restore=shift.HasValue&&scroll!=null;
            double top=restore?scroll.VerticalOffset/RowHeight(plain)+shift.Value:0;
            double left=restore?scroll.HorizontalOffset:0;
            bool focus=view.IsKeyboardFocusWithin;
            scroll=null;
            int drawId=++layout;
            var value=PlainSlice(page);
            string message=(page.Start==0&&page.End==page.Size?"完整檔案":String.Format("位元組 {0:N0}–{1:N0} / {2:N0}",page.Start+1,page.End,page.Size));
            code=null;plain=null;lines.Clear();
            if(!raw&&csv&&page.Start==0){
                try{
                    var data=TableSample.Parse(value,name.EndsWith(".tsv",StringComparison.OrdinalIgnoreCase)?'\t':',',page.End<page.Size);
                    view.Content=CsvGrid(data);
                    message+="    ·    "+data.Rows.Count+" 列 × "+data.Columns+" 欄"+(data.Limited?"    ·    僅顯示前段，切至原文可繼續瀏覽":"");
                }catch(InvalidDataException ex){raw=true;message+="    ·    "+ex.Message;}
            }else if(!raw&&md&&page.Start==0){
                bool limited;view.Content=MarkdownView(value,out limited);
                if(limited||page.End<page.Size)message+="    ·    僅排版前段，切至原文可繼續瀏覽";
            }else if(!raw&&!md&&!csv){
                if(value.Count(ch=>ch=='\n')>40000||value.Split('\n').Any(row=>row.Length>16384)){
                    raw=true;message+="    ·    超長內容以原文顯示";
                }else{
                    string[] rows=value.Split('\n');
                    int n=rows.Length-(value.EndsWith("\n",StringComparison.Ordinal)?1:0);
                    bool filtering=filterBar.Visibility==Visibility.Visible;
                    int count=0;
                    for(int i=0;i<n;i++){
                        bool error=(log||tracking||filtering)&&colors.IsError(rows[i]);
                        if(filtering&&((errors.IsChecked==true&&!error)||rows[i].IndexOf(filter.Text,StringComparison.OrdinalIgnoreCase)<0))continue;
                        if(error)count++;
                        lines.Add(new CodeRow{Number=page.FirstNumber+i,Value=rows[i],Hash=hash,Error=error,Colors=(log||tracking||filtering)?colors:null});
                    }
                    code=CodeList();code.ItemsSource=lines;ScrollViewer.SetCanContentScroll(code,true);view.Content=code;
                    message+="    ·    "+n+" 行"+(page.Start>0&&!page.Numbered?"，行號從本段起算":"");
                    if(filtering)message+="    ·    篩選後 "+lines.Count+" 行";
                    if(count>0)message+="    ·    "+count+" 筆錯誤";
                }
            }else if(page.Start!=0)raw=true;
            if(raw){
                filterBar.Visibility=Visibility.Collapsed;
                plain=ReadOnlyText();plain.Text=value;plain.IsInactiveSelectionHighlightEnabled=true;view.Content=plain;
            }
            if(tracking&&page.Size>page.End)message+="    ·    補讀中，剩餘 "+(page.Size-page.End).ToString("N0")+" B";
            if(page.Limited)message+="    ·    尾端僅讀取 2 MiB";
            summary=message;status();
            controls();
            if(!continuous)return;
            // Ignore scroll events caused by layout and offset restoration.
            d.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(closed||drawId!=layout)return;
                view.UpdateLayout();
                var viewer=TextScroller(view);
                if(viewer==null)return;
                if(focus)((Control)view.Content).Focus();
                if(restore){
                    viewer.ScrollToHorizontalOffset(left);
                    viewer.ScrollToVerticalOffset(Math.Max(0,top)*RowHeight(plain));
                }else if(atTail&&query.Text=="")viewer.ScrollToBottom();
                viewer.UpdateLayout();
                if(!closed&&drawId==layout)scroll=viewer;
            }));
        };
        Action resetFilter=delegate{
            if(filterBar.Visibility!=Visibility.Visible)return;
            filterBar.Visibility=Visibility.Collapsed;filter.Clear();errors.IsChecked=false;draw(null);
        };
        var filterDelay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        filterDelay.Tick+=delegate{filterDelay.Stop();if(!closed&&filterBar.IsVisible)draw(null);};
        filter.TextChanged+=delegate{filterDelay.Stop();if(filterBar.IsVisible)filterDelay.Start();};
        errors.Click+=delegate{draw(null);};
        filterBar.Children.Add(PeekAction("清除篩選",resetFilter));
        if(continuous)bar.Children.Insert(bar.Children.Count-1,PeekAction("篩選",delegate{
            if(filterBar.IsVisible){resetFilter();return;}
            if(find.IsVisible&&dismiss!=null)dismiss();
            raw=false;filterBar.Visibility=Visibility.Visible;draw(null);filter.Focus();
        }));
        int inFlight=0;
        Action<Slice,bool> read=null;
        if(continuous){
            var alert=PeekAction(watch.Enabled?"通知已開啟":"通知關鍵字",delegate{});
            alert.Click+=async delegate{
                string defaults=null;
                try{
                    var profiles=ProfilesFor(t);
                    string current=path;
                    if(profiles.Length>0&&!FilePick.Absolute(path)){
                        int sessionEpoch=t.Epoch;
                        current=await TerminalDirectory(t,sessionEpoch);
                        if(!d.IsVisible||!Live(t,sessionEpoch))return;
                    }
                    var profile=BestProfile(profiles,current);if(profile!=null)defaults=profile.Words;
                }
                catch(Exception ex){Warn(ex.Message);return;}
                if(!ConfigureWatch(d,watch,page.Size,defaults))return;
                alert.Content=watch.Enabled?"通知已開啟":"通知關鍵字";
                if(watch.Enabled&&(!tracking||paused)){
                    query.Clear();find.Visibility=Visibility.Collapsed;track(true,false);read(Slice.Tail,false);
                }
            };
            filterBar.Children.Add(PeekAction("標色",delegate{
                colors=ColorSettings(d,t,colors);draw(0);
            }));
            filterBar.Children.Add(PeekAction("下一筆錯誤",delegate{
                if(code==null||!lines.Any(row=>row.Error)){info.Text="目前載入的內容沒有相符錯誤。";return;}
                int nextError=lines.FindIndex(code.SelectedIndex+1,row=>row.Error);
                if(nextError<0)nextError=lines.FindIndex(row=>row.Error);
                if(tracking&&!paused)track(true,true);
                code.SelectedIndex=nextError;code.ScrollIntoView(lines[nextError]);code.Focus();
            }));
            filterBar.Children.Add(alert);
            filterBar.Children.Add(PeekAction("合併日誌",CombinedLogs));
        }
        read=async (mode,poll)=>{
            if(closed||locked)return;
            if(reading){if(!poll&&inFlight!=revision)pending=mode;return;}
            if(!Live(t,epoch)){
                if(tracking&&t.Retrying){info.Text="已暫停讀取，等待原分頁重新登入…";return;}
                if(tracking&&Live(t,t.Epoch)&&Phase(t)==7&&Receipt.SiteKey(t)==login&&!String.IsNullOrEmpty(t.Target.User)){
                    epoch=t.Epoch;revision++;misses=0;mode=Slice.Tail;
                    eventNote="    ·    已重新連線";poll=false;catchupEnd=-1;
                }else{track(false,false);info.Text="連線已變更，請核對帳號後重新開啟預覽。";return;}
            }
            if(t.Files.Busy){if(!poll)info.Text="此分頁忙碌中，請稍後重試。";return;}
            bool join=continuous&&!find.IsVisible&&page.Text.IndexOf('\n')>=0&&(mode==Slice.Previous||mode==Slice.Next);
            var snapshot=page;
            var before=tracking&&mode==Slice.Tail?cursor:null;
            var pendingWatch=watch.Copy();LogAnchor alertHit=null;
            bool reset=false;TextSlice incoming=null;
            long boundary=mode==Slice.Previous?page.Start:mode==Slice.Next?page.End:0;
            if((mode==Slice.Previous&&boundary==0)||(mode==Slice.Next&&boundary>=page.Size))return;
            inFlight=revision;
            reading=true;controls();t.Files.Busy=true;
            if(!poll&&!join)info.Text="讀取中…";
            try{
                var result=await Task.Run(()=>{
                    var file=FindRemote(t,dir,name);
                    if(file.Folder)throw new IOException("路徑已變成資料夾。");
                    if(join){
                        if(file.Size<(ulong)snapshot.Size)throw new IOException("檔案已縮短，請按「檔尾」重新讀取。");
                        return TextSlice.Read(t,path,(ulong)snapshot.Size,mode,boundary,snapshot);
                    }
                    if(before!=null){
                        var resultPage=TextSlice.Advance(t,path,file.Size,before,out incoming,out reset);
                        if(incoming!=null&&pendingWatch.Enabled)alertHit=pendingWatch.Match(incoming,reset,path,dir,name);
                        return resultPage;
                    }
                    return TextSlice.Read(t,path,file.Size,mode,boundary);
                });
                if(closed||!Live(t,epoch)||inFlight!=revision)return;
                if(tracking&&mode==Slice.Tail){
                    if(catchupEnd<0)catchupEnd=result.Size;
                    cursor=result;
                    timer.Interval=TimeSpan.FromMilliseconds(result.Size-result.End>4?130:2000);
                }
                if(poll&&misses==0&&result==snapshot){catchupEnd=0;status();return;}
                bool rotated=tracking&&mode==Slice.Tail&&(before!=null?reset:NewLog(snapshot,result));
                if(rotated)
                    eventNote="    ·    檔案已輪替或重寫 "+DateTime.Now.ToString("HH:mm:ss");
                if(tracking&&mode==Slice.Tail&&feed!=null)feed.Add(d,feedName,before??snapshot,incoming??result,rotated);
                if(tracking&&mode==Slice.Tail&&watch.Enabled){
                    var anchor=before==null?watch.Match(result,rotated,path,dir,name):alertHit;
                    if(before!=null&&pendingWatch.Words==watch.Words)watch=pendingWatch;
                    else if(before!=null)anchor=null;
                    if(anchor!=null)Broadcast((catchupEnd>0?"重連補查 · ":"")+"日誌關鍵字通知",Tag(t.Target)+"   ·   "+name+"   ·   "+anchor.Count+" 行命中",t,anchor);
                }
                if(result.End>=catchupEnd)catchupEnd=0;
                misses=0;
                if(join){
                    int shift;
                    page=history.Extend(result,mode==Slice.Previous,out shift);
                    atTail=false;draw(shift);
                }else{
                    page=result;history=new TextHistory(page);atTail=mode==Slice.Tail;
                    draw(null);
                }
            }catch(Exception ex){
                if(!closed&&Live(t,epoch)&&inFlight==revision){
                    if(poll&&tracking&&++misses<15)info.Text="等待日誌重新出現…  "+misses+" / 15";
                    else{track(false,false);info.Text="已停止讀取。"+ex.Message;}
                    info.ToolTip=info.Text;
                }
            }finally{
                t.Files.Busy=reading=false;
                if(!closed){
                    controls();
                    if(pending.HasValue){
                        var queued=pending.Value;pending=null;
                        read(queued,false);
                    }
                }
            }
        };
        Action<bool> browse=up=>{
            if(scroll==null||find.IsVisible||closed||locked||page.Text.IndexOf('\n')<0)return;
            double gap=scroll.ScrollableHeight-scroll.VerticalOffset;
            double margin=6*RowHeight(plain);
            if(up){
                if(tracking&&!paused&&(gap>0.01||page.Start>0))track(true,true);
                if(scroll.VerticalOffset<=margin&&page.Start>0)read(Slice.Previous,false);
            }else if(page.End<page.Size){
                if(gap<=margin)read(Slice.Next,false);
            }else if(paused&&gap<=0.01){
                track(true,false);read(Slice.Tail,false);
            }
        };
        view.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((sender,e)=>{
            if(e.OriginalSource!=scroll||e.VerticalChange==0||e.ExtentHeightChange!=0||e.ViewportHeightChange!=0)return;
            browse(e.VerticalChange<0);
        }));
        // Short pages and a thumb already against an edge may not raise ScrollChanged.
        view.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e){
            if(scroll==null||e.Delta==0)return;
            if(e.Delta>0?scroll.VerticalOffset<=0:scroll.VerticalOffset>=scroll.ScrollableHeight)browse(e.Delta>0);
        };
        first.Click+=delegate{track(tracking,true);read(Slice.First,false);};
        prev.Click+=delegate{track(false,false);read(Slice.Previous,false);};
        next.Click+=delegate{track(false,false);read(Slice.Next,false);};
        tail.Click+=delegate{track(tracking,false);read(Slice.Tail,false);};
        follow.Click+=delegate{
            track(!tracking,false);
            if(tracking){query.Clear();find.Visibility=Visibility.Collapsed;eventNote="";read(Slice.Tail,false);}
            else info.Text="已停止追蹤";
        };
        timer.Tick+=delegate{if(tracking&&!paused&&(d.IsVisible||watch.Enabled||feed!=null))read(Slice.Tail,true);};
        d.IsVisibleChanged+=delegate{if(!closed&&d.IsVisible&&tracking&&!paused)read(Slice.Tail,true);};
        var delay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};
        var previousHit=PeekAction("上一筆",delegate{});
        var nextHit=PeekAction("下一筆",delegate{});
        var hide=PeekAction("收起",delegate{});
        foreach(var button in new[]{previousHit,nextHit,hide})find.Children.Add(button);
        find.Children.Add(hit);
        TextSearch index=null;
        TextSearch.Results shown=null;
        CancellationTokenSource running=null;
        long selected=-1,total=0;
        long selectedLine=0;
        Func<string> selectedLabel=()=>(selected+1)+" / "+total+" 筆    第 "+selectedLine+" 行";
        Action clearSearch=delegate{
            delay.Stop();
            if(running!=null)running.Cancel();
            index=null;shown=null;total=0;selected=-1;
            if(code!=null){
                foreach(var row in lines){row.Search=null;row.ActiveMatch=-1;}
                code.SelectedIndex=-1;code.Items.Refresh();
            }
            if(plain!=null)plain.Select(plain.SelectionStart,0);
            previousHit.IsEnabled=nextHit.IsEnabled=false;
            hit.ToolTip=null;hit.Text="搜尋整份檔案";
        };
        Action<TextSearch.Results,long> selectHit=(results,number)=>{
            if(results.Page!=page){
                page=results.Page;history=new TextHistory(page);atTail=false;draw(null);
            }
            int pos=results.Positions[(int)(number-results.Before)];
            int rowIndex=0;
            if(code!=null){
                int start=0;
                for(int i=0;i<lines.Count;i++){
                    var row=lines[i];
                    row.Search=query.Text;row.ActiveMatch=-1;row.RevealMatch=false;
                    if(pos>=start&&pos<start+row.Value.Length){
                        row.ActiveMatch=pos-start;row.RevealMatch=true;rowIndex=i;
                    }
                    start+=row.Value.Length+1;
                }
                code.Items.Refresh();
                code.SelectedIndex=rowIndex;
                code.ScrollIntoView(lines[rowIndex]);
            }else if(plain!=null){
                plain.Select(pos,query.Text.Length);
                plain.UpdateLayout();
                rowIndex=plain.GetLineIndexFromCharacterIndex(pos);
                if(rowIndex>=0)plain.ScrollToLine(rowIndex);
                else rowIndex=Workspace.PlainSlice(page).Take(pos).Count(c=>c=='\n');
                var rect=plain.GetRectFromCharacterIndex(pos);
                if(!rect.IsEmpty)plain.ScrollToHorizontalOffset(Math.Max(0,plain.HorizontalOffset+rect.Left-60));
            }
            shown=results;selected=number;
            selectedLine=page.FirstNumber+rowIndex;hit.Text=selectedLabel();
        };
        Action<int> jump=async direction=>{
            if(closed||!find.IsVisible||query.Text.Length==0)return;
            delay.Stop();
            if(reading){if(running==null||running.IsCancellationRequested)delay.Start();return;}
            if(!Live(t,epoch)){hit.Text="連線已變更，請重新開啟預覽。";return;}
            string term=query.Text;
            bool scan=shown==null;
            long target=scan?0:direction<0?(selected==0?total-1:selected-1):(selected+1)%total;
            if(!scan&&shown.Contains(target)){selectHit(shown,target);return;}
            if(t.Files.Busy){hit.Text="此分頁忙碌中，按 Enter 重試。";return;}
            var source=new CancellationTokenSource();
            var token=source.Token;
            running=source;reading=t.Files.Busy=true;
            controls();
            previousHit.IsEnabled=nextHit.IsEnabled=false;
            hit.Text=scan?"搜尋中…":"讀取中…";
            try{
                if(scan){
                    var result=await Task.Run(()=>{
                        var file=FindRemote(t,dir,name);
                        if(file.Folder||file.Size>Int64.MaxValue)throw new IOException("無法確認檔案大小。");
                        return TextSearch.Search(t,path,term,(long)file.Size,token,(percent,count,firstHit)=>{
                            d.Dispatcher.BeginInvoke(new Action(delegate{
                                if(closed||running!=source||token.IsCancellationRequested)return;
                                if(!Live(t,epoch)){source.Cancel();return;}
                                if(firstHit!=null){total=count;selectHit(firstHit,0);}
                                hit.Text="搜尋中 "+percent+"%    "+count+" 筆";
                            }));
                        });
                    });
                    if(closed||token.IsCancellationRequested||!Live(t,epoch))return;
                    index=result;total=index.Count;
                    hit.ToolTip=index.UsedGrep?"遠端 grep 搜尋":"SFTP 分段搜尋";
                    if(total==0){hit.Text="找不到相符文字";return;}
                    if(shown==null)selectHit(index.First,0);
                    else hit.Text=selectedLabel();
                }else{
                    var savedIndex=index;
                    var result=await Task.Run(()=>{
                        var file=FindRemote(t,dir,name);
                        if(file.Folder||file.Size<(ulong)savedIndex.First.Page.Size)throw new IOException("檔案已變更，請重新搜尋。");
                        return savedIndex.Fetch(t,path,target,token);
                    });
                    if(!closed&&!token.IsCancellationRequested&&Live(t,epoch))selectHit(result,target);
                }
            }catch(Exception ex){
                if(!closed&&!token.IsCancellationRequested){
                    clearSearch();hit.Text=ex.Message;hit.ToolTip=ex.Message;
                }
            }finally{
                running=null;source.Dispose();t.Files.Busy=reading=false;
                if(!closed){
                    if(!Live(t,epoch)){clearSearch();hit.Text="連線已變更，請重新開啟預覽。";}
                    controls();
                    previousHit.IsEnabled=nextHit.IsEnabled=total>0;
                }
            }
        };
        delay.Tick+=delegate{jump(0);};
        query.TextChanged+=delegate{
            clearSearch();
            if(query.Text.Length==0||!find.IsVisible)return;
            // Short, complete previews need no additional round trip.
            if(page.Start==0&&page.End==page.Size&&page.Size<=TextSlice.Block){
                var local=new TextSearch.Results(page,query.Text,0);
                total=local.Positions.Count;
                if(total>0){
                    selectHit(local,0);
                    previousHit.IsEnabled=nextHit.IsEnabled=true;
                }else hit.Text="找不到相符文字";
            }else{
                hit.Text="搜尋整份檔案…";delay.Start();
            }
        };
        dismiss=delegate{
            if(filterBar.IsVisible){resetFilter();return true;}
            if(!find.IsVisible)return false;
            find.Visibility=Visibility.Collapsed;query.Clear();controls();return true;
        };
        previousHit.Click+=delegate{jump(-1);};
        nextHit.Click+=delegate{jump(1);};
        hide.Click+=delegate{dismiss();};
        Action showFind=delegate{
            resetFilter();
            if(!find.IsVisible){
                pending=null;revision++;
                if(tracking){track(false,false);info.Text="搜尋期間已停止追蹤";}
                if(!raw&&(csv||md)){raw=true;draw(null);}
                find.Visibility=Visibility.Visible;clearSearch();controls();
            }
            query.Focus();query.SelectAll();
        };
        search.Click+=delegate{showFind();};
        toggle.Click+=delegate{
            query.Clear();find.Visibility=Visibility.Collapsed;raw=!raw;
            if(!raw&&(md||csv)&&page.Start>0)read(Slice.First,false);else draw(continuous&&(!tracking||paused)?(int?)0:null);
        };
        bar.Children.Insert(bar.Children.Count-1,PeekAction("編輯   F2",()=>{if(!reading){track(false,false);EditRemote(d,t,path);}}));
        d.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.F2&&!reading){e.Handled=true;track(false,false);EditRemote(d,t,path);}
            else if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;showFind();}
            else if(e.Key==Key.F3||e.Key==Key.Enter&&query.IsKeyboardFocusWithin){
                e.Handled=true;if(find.IsVisible)jump(Keyboard.Modifiers==ModifierKeys.Shift?-1:1);else showFind();
            }
        };
        d.Closed+=delegate{closed=true;timer.Stop();filterDelay.Stop();delay.Stop();if(running!=null)running.Cancel();view.Content=null;};
        d.ContentRendered+=delegate{
            if(saved!=null&&!atTail){
                var viewer=TextScroller(view);
                if(viewer!=null)viewer.ScrollToVerticalOffset(saved.Row*RowHeight(plain));
                return;
            }
            int initialRow=(int)(initial.FocusLine-initial.FirstNumber);
            if(initialRow>=0&&code!=null&&initialRow<lines.Count){
                code.SelectedIndex=initialRow;code.ScrollIntoView(lines[initialRow]);
            }else if(initialRow>=0&&plain!=null&&initialRow<plain.LineCount)plain.ScrollToLine(initialRow);
            else if(code!=null&&atTail&&lines.Count!=0)code.ScrollIntoView(lines.Last());
        };
        if(saved!=null&&saved.Follow&&continuous)track(true,saved.Paused);
        draw(null);
        Func<PreviewPlan> state=delegate{
            var viewer=scroll??TextScroller(view);
            int row=viewer==null?0:(int)(viewer.VerticalOffset/RowHeight(plain));
            long start=page.Start;
            // Retain a nearby UTF-8 boundary even when several pages have been joined.
            if(continuous&&viewer!=null&&row>0&&page.End-page.Start>TextSlice.Block&&
               filterBar.Visibility!=Visibility.Visible&&page.Text.Length>0){
                int offset=0;
                for(int i=0;i<row;i++){
                    int pos=page.Text.IndexOf('\n',offset);
                    if(pos<0)break;offset=pos+1;
                }
                if(offset<page.Text.Length&&System.Text.Encoding.UTF8.GetByteCount(page.Text)==page.End-page.Start){
                    start+=System.Text.Encoding.UTF8.GetByteCount(page.Text.Substring(0,offset));row=0;
                }
            }
            return new PreviewPlan{Start=start,Size=page.Size,Row=Math.Max(0,row),Raw=raw,Follow=tracking,Paused=paused,
                Words=watch.Words,Filter=filter.Text,Errors=errors.IsChecked==true};
        };
        Action emit=delegate{if(feed!=null)feed.Add(d,feedName,null,page,true);};
        return ShowDocument(d,t,path,state,continuous?emit:null,()=>tracking&&!paused);
    }
 }
}
