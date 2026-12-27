using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    void ShowText(Window owner,Session t,int epoch,string path,string dir,string name,TextSlice initial){
        bool csv=Regex.IsMatch(name,@"(?i)\.(csv|tsv)$"),md=Regex.IsMatch(name,@"(?i)\.(md|markdown)$");
        bool hash=Regex.IsMatch(name,@"(?i)\.(py|sh|bash|ps1|toml|yaml|yml|tcl|pl|rb|ini|conf)$");
        var d=Sheet("檔案預覽   ·   "+name,965,654);d.Owner=owner;
        WrapPanel bar;var root=PreviewBody(d,t,path,csv?"表格":md?"Markdown":"UTF-8",out bar);
        var info=Label("","#A4BDD6",12);info.Margin=new Thickness(0,8,0,0);
        DockPanel.SetDock(info,Dock.Bottom);root.Children.Add(info);
        var find=new WrapPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,9)};
        DockPanel.SetDock(find,Dock.Top);root.Children.Add(find);
        var query=new TextBox{Width=260,Height=32,MaxLength=160,ToolTip="搜尋目前區段",Margin=new Thickness(0,0,8,0)};
        find.Children.Add(query);
        var hit=Label("","#A3C0D9",13);
        var view=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,
            VerticalContentAlignment=VerticalAlignment.Stretch};root.Children.Add(view);
        var first=PeekAction("開頭",delegate{});var prev=PeekAction("上一段",delegate{});
        var next=PeekAction("下一段",delegate{});var tail=PeekAction("末 500 行",delegate{});
        var follow=PeekAction("即時追蹤",delegate{});var toggle=PeekAction("原文",delegate{});
        var search=PeekAction("搜尋   Ctrl+F",delegate{});
        foreach(var b in new[]{search,toggle,first,prev,next,tail,follow})bar.Children.Add(b);
        bar.Children.Add(PeekAction("關閉",()=>d.Close()));
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
        var page=initial;
        if(Regex.IsMatch(name,@"(?i)\.(csv|tsv|json|ya?ml|svg|vcd)$"))
            bar.Children.Insert(0,PeekAction(csv?"折線圖":name.EndsWith(".vcd",StringComparison.OrdinalIgnoreCase)?"波形":
                name.EndsWith(".svg",StringComparison.OrdinalIgnoreCase)?"基本圖形":"樹狀",()=>ShowFormat(d,name,PlainSlice(page))));
        bool raw=false,reading=false,closed=false,tracking=false;
        if(initial.FocusLine>0)csv=md=false;
        bool atTail=initial.FocusLine==0&&StartsAtTail(name,(ulong)initial.Size);
        var lines=new List<CodeRow>();var matches=new List<int>();int current=-1,misses=0;
        ListBox code=null;TextBox plain=null;
        Action controls=delegate{
            first.IsEnabled=prev.IsEnabled=!reading&&page.Start>0;
            next.IsEnabled=!reading&&page.End<page.Size;
            tail.IsEnabled=!reading;
            follow.Content=tracking?"停止追蹤":"即時追蹤";
            follow.Background=ColorOf(tracking?"#206653":"#253447");
            toggle.Content=raw?(csv?"表格":md?"排版":"行號與上色"):"原文";
            foreach(var b in new[]{first,prev,next})b.Visibility=Vis(page.Start>0||page.End<page.Size);
            follow.Visibility=Vis(!csv&&!md);
            tail.Visibility=Vis(!csv&&!md&&(page.Start>0||page.End<page.Size||lines.Count>500||raw));
        };
        Action<bool> track=enabled=>{
            tracking=enabled;misses=0;if(enabled)timer.Start();else timer.Stop();
            controls();
        };
        Action<int> move=delta=>{
            if(matches.Count==0){hit.Text=query.Text==""?"搜尋目前區段":"找不到相符文字";return;}
            current=(current+delta+matches.Count)%matches.Count;
            int index=matches[current];
            if(plain!=null){
                plain.Select(index,query.Text.Length);
                int line=plain.GetLineIndexFromCharacterIndex(index);
                if(line>=0)plain.ScrollToLine(line);
            }else if(code!=null){
                code.SelectedIndex=index;code.ScrollIntoView(lines[index]);
            }
            hit.Text=(current+1)+" / "+matches.Count+(plain==null?" 行":" 筆");
        };
        Action findText=delegate{
            matches.Clear();current=-1;
            string term=query.Text;
            if(plain!=null){
                string value=plain.Text;
                if(term.Length!=0)for(int p=0;(p=value.IndexOf(term,p,StringComparison.OrdinalIgnoreCase))>=0;p+=term.Length)
                    matches.Add(p);
                plain.Select(0,0);
            }else if(code!=null){
                for(int i=0;i<lines.Count;i++){
                    lines[i].Search=null;
                    if(term.Length>0&&lines[i].Value.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0){
                        lines[i].Search=term;matches.Add(i);
                    }
                }
                code.ItemsSource=null;code.ItemsSource=lines;
            }
            move(1);
        };
        Action draw=delegate{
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
                    for(int i=0;i<n;i++)lines.Add(new CodeRow{Number=page.FirstNumber+i,Value=rows[i],Hash=hash});
                    code=CodeList();view.Content=code;
                    message+="    ·    "+n+" 行"+(page.Start>0&&page.FocusLine==0?"，行號從本段起算":"");
                }
            }else if(page.Start!=0)raw=true;
            if(raw){
                plain=ReadOnlyText();plain.Text=value;plain.IsInactiveSelectionHighlightEnabled=true;view.Content=plain;
            }
            if(page.Limited)message+="    ·    尾端僅讀取 2 MiB";
            if(tracking)message+="    ·    追蹤中    "+DateTime.Now.ToString("HH:mm:ss");
            info.Text=message;info.ToolTip=message;
            controls();findText();
            if(atTail&&query.Text==""){
                if(plain!=null)plain.ScrollToEnd();
                else if(code!=null&&lines.Count!=0)code.ScrollIntoView(lines.Last());
            }
        };
        Action<Slice,bool> read=async (mode,poll)=>{
            if(closed||reading||locked)return;
            if(!Live(t,epoch)){track(false);info.Text="連線已變更，請重新開啟預覽。";return;}
            if(t.Files.Busy){if(!poll)info.Text="此分頁忙碌中，請稍後重試。";return;}
            long boundary=mode==Slice.Previous?page.Start:mode==Slice.Next?page.End:0;
            reading=true;controls();t.Files.Busy=true;
            if(!poll)info.Text="讀取中…";
            try{
                var result=await Task.Run(()=>{
                    var file=FindRemote(t,dir,name);
                    if(file.Folder)throw new IOException("路徑已變成資料夾。");
                    return TextSlice.Read(t,path,file.Size,mode,boundary);
                });
                if(closed||!Live(t,epoch)||(poll&&!tracking))return;
                if(poll&&misses==0&&result.Size==page.Size&&result.Text==page.Text)return;
                misses=0;
                page=result;atTail=mode==Slice.Tail;
                draw();
            }catch(Exception ex){
                if(!closed&&Live(t,epoch)){
                    if(poll&&tracking&&++misses<3)info.Text="暫時無法讀取，將重新嘗試。";
                    else if(!poll||tracking){track(false);info.Text="已停止讀取。"+ex.Message;}
                    info.ToolTip=info.Text;
                }
            }finally{t.Files.Busy=reading=false;if(!closed)controls();}
        };
        first.Click+=delegate{track(false);read(Slice.First,false);};
        prev.Click+=delegate{track(false);read(Slice.Previous,false);};
        next.Click+=delegate{track(false);read(Slice.Next,false);};
        tail.Click+=delegate{track(false);read(Slice.Tail,false);};
        follow.Click+=delegate{
            track(!tracking);
            if(tracking)read(Slice.Tail,false);
            else info.Text="已停止追蹤";
        };
        timer.Tick+=delegate{if(tracking&&d.IsVisible)read(Slice.Tail,true);};
        Action showFind=delegate{
            if(tracking){track(false);info.Text="搜尋期間已停止追蹤";}
            if(!raw&&(csv||md)){raw=true;draw();}
            find.Visibility=Visibility.Visible;query.Focus();query.SelectAll();
        };
        search.Click+=delegate{showFind();};
        query.TextChanged+=delegate{findText();};
        find.Children.Add(PeekAction("上一筆",()=>move(-1)));find.Children.Add(PeekAction("下一筆",()=>move(1)));
        find.Children.Add(PeekAction("收起",()=>{query.Clear();find.Visibility=Visibility.Collapsed;}));find.Children.Add(hit);
        toggle.Click+=delegate{
            query.Clear();find.Visibility=Visibility.Collapsed;raw=!raw;
            if(!raw&&(md||csv)&&page.Start>0)read(Slice.First,false);else draw();
        };
        bar.Children.Insert(bar.Children.Count-1,PeekAction("編輯   F2",()=>{if(!reading){track(false);EditRemote(d,t,path);}}));
        d.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.F2&&!reading){e.Handled=true;track(false);EditRemote(d,t,path);}
            else if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;showFind();}
            else if(e.Key==Key.F3||e.Key==Key.Enter&&query.IsKeyboardFocusWithin){
                e.Handled=true;if(find.IsVisible)move(Keyboard.Modifiers==ModifierKeys.Shift?-1:1);else showFind();
            }
        };
        d.Closed+=delegate{closed=true;timer.Stop();view.Content=null;};
        d.ContentRendered+=delegate{
            int index=initial.FocusLine-initial.FirstNumber;
            if(index>=0&&code!=null&&index<lines.Count){
                code.SelectedIndex=index;code.ScrollIntoView(lines[index]);
            }else if(index>=0&&plain!=null&&index<plain.LineCount)plain.ScrollToLine(index);
            else if(code!=null&&atTail&&lines.Count!=0)code.ScrollIntoView(lines.Last());
        };
        draw();d.ShowDialog();
    }
 }
}
