// Local loopback test build only. All sample contents are synthetic.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Documents;
namespace Workstation {
 internal partial class Workspace {
    static void Screen(Window d,string name){
        d.UpdateLayout();
        var view=new RenderTargetBitmap((int)d.ActualWidth,(int)d.ActualHeight,96,96,PixelFormats.Pbgra32);
        view.Render(d);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(view));
        using(var f=File.Create(name+".png"))png.Save(f);
    }
    static Button ActionButton(Window window,string text){
        return ChildrenOf<Button>(window).First(x=>x.Content as string==text);
    }
    static void Click(Window window,string text){
        var button=ActionButton(window,text);
        if(!button.IsEnabled)throw new Exception("Disabled "+text);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void ExerciseView(Workspace a,Session t,string name,Func<Window,bool> inspect){
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(140)};
        Exception error=null;var deadline=DateTime.UtcNow.AddSeconds(17);bool done=false;
        timer.Tick+=delegate{
            var d=Application.Current.Windows.Cast<Window>().FirstOrDefault(v=>v.Owner==a.w&&v.IsVisible);
            if(d==null)return;
            timer.Stop();
            try{
                if(DateTime.UtcNow>deadline)throw new Exception("Timed out "+name+" "+String.Join(" ",ChildrenOf<TextBlock>(d).Take(12).Select(x=>x.Text)));
                if(!inspect(d)){timer.Start();return;}
                done=true;
            }catch(Exception ex){error=ex;}
            d.Close();
        };
        timer.Start();
        var opened=a.OpenRemote(a.w,t,t.Epoch,name);
        Until(()=>opened.IsCompleted,"preview completed "+name);timer.Stop();opened.GetAwaiter().GetResult();
        if(error!=null)throw error;
        Check(done&&!t.Files.Busy,"preview releases SFTP "+name);
    }
    static void BrowserPreview(Workspace a,Session t){
        string dir=t.Files.Directory;
        a.Entries.SelectedItem=a.Entries.Items.Cast<RemoteEntry>().Single(x=>x.Name=="reports");
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(140)};
        int step=0;var deadline=DateTime.UtcNow.AddSeconds(12);
        timer.Tick+=delegate{
            var folder=a.w.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.Title.StartsWith("資料夾預覽"));
            if(folder==null)return;
            if(step==0){
                var filter=ChildrenOf<TextBox>(folder).FirstOrDefault();if(filter==null)return;
                filter.Text="core.sv";step=1;Click(folder,"開啟");return;
            }
            var child=folder.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.Title.Contains("core.sv"));
            if(child!=null&&child.IsVisible&&ChildrenOf<CodeLine>(child).Any()){step=2;child.Close();return;}
            if(step==2||DateTime.UtcNow>deadline){timer.Stop();folder.Close();}
        };
        timer.Start();
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(a.Entries),Environment.TickCount,Key.Space);
        key.RoutedEvent=Keyboard.PreviewKeyDownEvent;a.Entries.RaiseEvent(key);
        Until(()=>step==2&&!t.Files.Busy,"SFTP Space, folder filter, nested source preview, close both");
        Check(key.Handled&&dir==t.Files.Directory&&a.active==t,"folder preview preserves active browser and terminal");
    }
    static void ScrollChecks(Workspace a,Session t,string path){
        int step=0;
        ExerciseView(a,t,path+"late.log",d=>{
            if(t.Files.Busy&&step!=2&&step!=3)return false;
            var list=ChildrenOf<ListBox>(d).Single();
            var viewer=ChildrenOf<ScrollViewer>(list).Single();
            switch(step){
            case 0:Click(d,"即時追蹤");break;
            case 1:File.WriteAllText("slow.now","1");break;
            case 2:
                if(!File.Exists("poll.started"))return false;
                Check(t.Files.Busy,"test delayed SFTP response during live poll");
                viewer.ScrollToTop();break;
            case 3:
                Check(ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("已暫停")),"pause takes precedence over in-flight poll");
                File.WriteAllText("poll.finish","1");break;
            case 4:
                Check(list.Items.Count==1000&&((CodeRow)list.Items[999]).Value=="line 00999",
                    "ignore stale poll and service queued history read");
                viewer.ScrollToBottom();break;
            case 5:
                Check(((CodeRow)list.Items[499]).Value=="newest","deferred update visible after resume");
                return true;
            }
            step++;
            return false;
        });
        step=0;
        DateTime resume=DateTime.MinValue;
        ExerciseView(a,t,path+"history.log",d=>{
            if(t.Files.Busy)return false;
            var list=ChildrenOf<ListBox>(d).Single();
            var viewer=ChildrenOf<ScrollViewer>(list).Single();
            var rows=list.Items.Cast<CodeRow>().Select(x=>x.Value).ToArray();
            Func<string,bool> status=value=>ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains(value));
            switch(step){
            case 0:
                Check(!ActionButton(d,"上一段").IsVisible&&!ActionButton(d,"下一段").IsVisible,"hide paging during continuous preview");
                Check(rows.Length==500&&viewer.ScrollableHeight>0&&viewer.VerticalOffset==viewer.ScrollableHeight,"open history at end");
                Click(d,"即時追蹤");break;
            case 1:
                Check(status("追蹤中"),"follow starts explicitly");
                viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,120){RoutedEvent=Mouse.MouseWheelEvent});
                break;
            case 2:
                Check(status("已暫停")&&viewer.VerticalOffset<viewer.ScrollableHeight,"wheel up pauses follow");
                viewer.ScrollToVerticalOffset(3);break;
            case 3:
                Check(rows.Length==1500&&rows[0]=="記錄 18500"&&rows.Last()=="記錄 19999"&&
                    rows[(int)viewer.VerticalOffset]=="記錄 19503","preserve visible row after UTF-8 CRLF prepend");
                Check(status("已暫停"),"prepend keeps follow paused");
                File.WriteAllText("burst.now","1");resume=DateTime.UtcNow.AddMilliseconds(2350);break;
            case 4:
                if(DateTime.UtcNow<resume)return false;
                Check(rows.Last()=="記錄 19999"&&status("已暫停"),"stay in history across a poll interval");
                File.WriteAllText("resume.now","1");viewer.ScrollToBottom();break;
            case 5:
                Check(rows.Last()=="記錄 20799"&&rows.Length==500&&status("追蹤中"),"resume on bottom after 800 new lines");
                viewer.ScrollToTop();break;
            case 6:
                Check(rows.Length==1500&&rows.Select((s,i)=>s=="記錄 "+(19300+i)).All(v=>v),"scroll back through entire burst without gaps or duplicates");
                Screen(d,"history");
                Click(d,"停止追蹤");viewer.ScrollToBottom();break;
            case 7:
                Check(ActionButton(d,"即時追蹤").IsVisible&&rows.Length==1500,"manual stop survives scroll to bottom");
                break;
            default:throw new Exception("unexpected history step");
            }
            return ++step==8;
        });
        step=0;
        ExerciseView(a,t,path+"history.log",d=>{
            if(t.Files.Busy)return false;
            if(step==0){Click(d,"原文");step++;return false;}
            var plain=ChildrenOf<TextBox>(d).Single(x=>x.IsReadOnly);
            var viewer=ChildrenOf<ScrollViewer>(plain).Single();
            if(step==1){Click(d,"即時追蹤");step++;return false;}
            if(step==2){viewer.ScrollToTop();step++;return false;}
            if(step==3){
                Check(plain.Text.StartsWith("記錄 19300")&&Math.Abs(plain.GetFirstVisibleLineIndex()-1000)<=1,
                    "raw text history keeps its top line");
                viewer.ScrollToBottom();step++;return false;
            }
            if(step==4){
                Check(plain.Text.StartsWith("記錄 20300")&&ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("追蹤中")),"raw text resumes");
                File.WriteAllText("replace.now","1");viewer.ScrollToTop();step++;return false;
            }
            Check(ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("檔案已變更"))&&plain.Text.StartsWith("記錄 20300"),
                "prevent mixed pages on replacement");
            return true;
        });
    }
    static void PreviewKey(Window d,Key key,bool ctrl=false,bool shift=false){
        var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(d),Environment.TickCount,key);
        var state=new byte[256];
        if(ctrl)state[17]=state[162]=128;
        if(shift)state[16]=state[160]=128;
        try{
            if(!SetKeyboardState(state))throw new Exception("test modifiers");
            e.RoutedEvent=Keyboard.PreviewKeyDownEvent;d.RaiseEvent(e);
        }finally{SetKeyboardState(new byte[256]);}
        Check(e.Handled,"preview handles "+key);
    }
    static bool HasStatus(Window d,string text){
        return ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains(text));
    }
    static void FullSearchChecks(Workspace a,Session t,string path){
        var token=System.Threading.CancellationToken.None;
        var wide=FindRemote(t,"./reports","wide.log");
        var scan=new TextSearch("中文BOUNDARY",(long)wide.Size);
        scan.Scan(t,path+"wide.log",token,delegate{});
        Check(scan.Count==1&&scan.First.Page.Start>0,"long line spanning a frame and split UTF-8 character");
        var frequent=new TextSearch("xx",(long)wide.Size);
        frequent.Scan(t,path+"wide.log",token,delegate{});
        Check(frequent.Count==131071,"dense matches counted without overlap");
        int step=0;
        ExerciseView(a,t,path+"large-search.log",d=>{
            if(t.Files.Busy)return false;
            if(step==0){
                PreviewKey(d,Key.F,true);
                var box=ChildrenOf<TextBox>(d).First();
                Check(box.IsVisible,"Ctrl+F opens full search");
                box.Text="match here";step++;return false;
            }
            var list=ChildrenOf<ListBox>(d).Single();
            if(step==1){
                if(!HasStatus(d,"1 / 2 筆"))return false;
                Check(((CodeRow)list.SelectedItem).Number==1,"search starts at byte zero");
                PreviewKey(d,Key.F3,false,true);step++;return false;
            }
            if(step==2){
                Check(((CodeRow)list.SelectedItem).Number==73730&&HasStatus(d,"2 / 2 筆"),
                    "Shift+F3 reaches match past 9 MiB");
                Check(ChildrenOf<TextBlock>(d).Any(x=>Equals(x.ToolTip,"遠端 grep 搜尋")),"remote grep index accepted");
                ChildrenOf<TextBox>(d).First().Text="nothing here";step++;return false;
            }
            if(!HasStatus(d,"找不到相符文字"))return false;
            Check(ChildrenOf<TextBlock>(d).Any(x=>Equals(x.ToolTip,"遠端 grep 搜尋")),"grep miss completes without fallback");
            return true;
        });
        step=0;
        ExerciseView(a,t,path+"horizontal.txt",d=>{
            if(step==0){
                Click(d,"搜尋   Ctrl+F");ChildrenOf<TextBox>(d).First().Text="word";
                Click(d,"上一筆");step++;return false;
            }
            var list=ChildrenOf<ListBox>(d).Single();
            var line=ChildrenOf<CodeLine>(list).First();
            Check(HasStatus(d,"300 / 300")&&line.Inlines.OfType<Run>().Any(r=>r.Background==previewMint)&&
                ChildrenOf<ScrollViewer>(list).Single().HorizontalOffset>0,"highlight and reveal dense match beyond right edge");
            return true;
        });
        step=0;
        ExerciseView(a,t,path+"search.log",d=>{
            if(t.Files.Busy)return false;
            var list=ChildrenOf<ListBox>(d).Single();
            var row=list.SelectedItem as CodeRow;
            switch(step){
            case 0:
                Check(list.Items.Count==500,"start full search in log tail");
                File.WriteAllText("refuse.search","1");
                Click(d,"搜尋   Ctrl+F");ChildrenOf<TextBox>(d).First().Text="完成ok";break;
            case 1:
                if(!HasStatus(d,"1 / 4 筆"))return false;
                Check(row.Number==8&&row.Value.Contains("00007"),"first result outside preview, case insensitive");
                Check(ChildrenOf<TextBlock>(d).Any(x=>Equals(x.ToolTip,"SFTP 分段搜尋")),"SSH exec refusal falls back to SFTP");
                PreviewKey(d,Key.F3);break;
            case 2:
                Check(HasStatus(d,"2 / 4 筆")&&row.Number==24001,"next across blocks with absolute CRLF line numbers");
                Screen(d,"full-search");
                int first=row.ActiveMatch;
                Click(d,"下一筆");
                Check(HasStatus(d,"3 / 4 筆")&&row.ActiveMatch>first,"distinct hits on one line");
                Click(d,"下一筆");break;
            case 3:
                Check(HasStatus(d,"4 / 4 筆")&&row.Number==48000,"last line without newline");
                Click(d,"下一筆");break;
            case 4:
                Check(row.Number==8,"wrap to first result");Click(d,"上一筆");break;
            case 5:
                Check(row.Number==48000,"wrap backwards to last result");
                Click(d,"收起");break;
            }
            return ++step==6;
        });
        step=0;
        ExerciseView(a,t,path+"search.log",d=>{
            if(t.Files.Busy)return false;
            if(step==0){Click(d,"原文");step++;return false;}
            var query=ChildrenOf<TextBox>(d).First(x=>!x.IsReadOnly);
            var plain=ChildrenOf<TextBox>(d).First(x=>x.IsReadOnly);
            switch(step){
            case 1:Click(d,"搜尋   Ctrl+F");query.Text="完成ok";break;
            case 2:
                if(!HasStatus(d,"1 / 4 筆"))return false;
                Check(plain.SelectedText=="完成OK","raw text selects UTF-8 search result");
                Check(ChildrenOf<TextBlock>(d).Any(x=>Equals(x.ToolTip,"SFTP 分段搜尋")),"malformed grep reply falls back to SFTP");
                Click(d,"下一筆");break;
            case 3:
                Check(plain.SelectedText=="完成ok"&&HasStatus(d,"24001"),"raw cross-page navigation");
                query.Text="not-in-the-log";break;
            case 4:
                if(!HasStatus(d,"找不到相符文字"))return false;
                Check(plain.SelectionLength==0&&!ActionButton(d,"下一筆").IsEnabled,"no hit after full scan");
                query.Text="完成ok";break;
            case 5:
                if(!HasStatus(d,"1 / 4 筆"))return false;
                File.WriteAllText("replace.search","1");Click(d,"下一筆");break;
            case 6:
                Check(HasStatus(d,"檔案已變更")&&!ActionButton(d,"上一筆").IsEnabled,"replaced file invalidates result offsets");
                return true;
            }
            step++;return false;
        });
        step=0;
        ExerciseView(a,t,path+"cancel.log",d=>{
            switch(step){
            case 0:
                Click(d,"搜尋   Ctrl+F");ChildrenOf<TextBox>(d).First().Text="line";break;
            case 1:
                if(!File.Exists("search1.started"))return false;
                Check(t.Files.Busy,"search runs off UI thread");PreviewKey(d,Key.Escape);
                File.WriteAllText("search1.finish","1");break;
            case 2:
                if(t.Files.Busy)return false;
                Check(!ActionButton(d,"收起").IsVisible,"escape cancels search and leaves preview open");
                Click(d,"搜尋   Ctrl+F");ChildrenOf<TextBox>(d).First().Text="content";break;
            case 3:
                if(!File.Exists("search2.started"))return false;
                ChildrenOf<TextBox>(d).First().Text="last one";
                File.WriteAllText("search2.finish","1");break;
            case 4:
                if(t.Files.Busy||!HasStatus(d,"1 / 1 筆"))return false;
                var row=(CodeRow)ChildrenOf<ListBox>(d).Single().SelectedItem;
                Check(row.Number==54001&&row.Value=="last one","new query supersedes a delayed search");
                return true;
            }
            step++;return false;
        });
        step=0;
        ExerciseView(a,t,path+"broken.log",d=>{
            if(step++==0){Click(d,"搜尋   Ctrl+F");ChildrenOf<TextBox>(d).First().Text="fail";return false;}
            if(!HasStatus(d,"無法辨識"))return false;
            Check(!t.Files.Busy,"invalid UTF-8 outside tail reported, SFTP released");return true;
        });
    }
    static void AllPreviews(Workspace a,Session t){
        var path="./reports/";
        int gallery=0;
        ExerciseView(a,t,path+"alpha.png",d=>{
            if(gallery==0){
                var scroll=ChildrenOf<ScrollViewer>(d).First(x=>x.Content is Image);
                var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,120){RoutedEvent=Mouse.PreviewMouseWheelEvent};
                scroll.RaiseEvent(wheel);
                Check(wheel.Handled&&((Image)scroll.Content).Width>0,"gallery wheel zoom");
                gallery++;Click(d,"→");return false;
            }
            if(t.Files.Busy||!d.Title.Contains("beta.png"))return false;
            Check(true,"gallery SFTP next image");return true;
        });
        ExerciseView(a,t,path+"bad.txt",d=>{
            Check(ChildrenOf<TextBox>(d).Any(x=>x.Text.Contains("FF FE")),"binary fallback over SFTP");
            return true;
        });
        var one=a.OpenRemote(a.w,t,t.Epoch,path+"core.sv");
        Until(()=>a.documents.Count==1&&!t.Files.Busy,"modeless source preview");
        var sourceDoc=a.currentDocument;
        Check(sourceDoc.Header.Visibility==Visibility.Collapsed&&a.w.IsEnabled,"one preview keeps terminal interactive without tab strip");
        var two=a.OpenRemote(a.w,t,t.Epoch,path+"follow.log");
        Until(()=>a.documents.Count==2&&!t.Files.Busy,"second preview reveals tabs");
        var logDoc=a.currentDocument;
        Check(!sourceDoc.View.IsVisible&&logDoc.Header.Visibility==Visibility.Visible,"only active preview visible");
        Click(logDoc.View,"篩選");
        ChildrenOf<TextBox>(logDoc.View).First(x=>x.IsVisible&&!x.IsReadOnly).Text="absent";
        Pump(300);
        Check(ChildrenOf<ListBox>(logDoc.View).Single().Items.Count==0,"filter hides nonmatching lines");
        Click(logDoc.View,"清除篩選");
        logDoc.View.UpdateLayout();Pump(200);
        Check(ChildrenOf<ListBox>(logDoc.View).Single().Items.Count==1&&LogError.IsMatch("fatal: demo")&&
            !LogError.IsMatch("errorless"),"reset filter and error classification");
        a.SelectDocument(sourceDoc);Pump(150);
        Check(sourceDoc.View.IsVisible&&!logDoc.View.IsVisible,"switch back to source document");
        sourceDoc.View.Close();Pump(160);
        Check(logDoc.View.IsVisible&&logDoc.Header.Visibility==Visibility.Collapsed,"close active document returns to log");
        logDoc.View.Close();
        Until(()=>one.IsCompleted&&two.IsCompleted&&a.documents.Count==0,"all preview resources released");
        var sample=TextSlice.Read(t,path+"build.log",5UL*1024*1024*1024,Slice.Tail,0);
        Check(sample.Text.Count(c=>c=='\n')==500&&sample.Start>4294967296L&&sample.End==sample.Size,"last 500 lines above 4 GiB");
        var part=TextSlice.Read(t,path+"unicode.txt",270000,Slice.First,0);
        var rest=TextSlice.Read(t,path+"unicode.txt",270000,Slice.Next,part.End);
        var prior=TextSlice.Read(t,path+"unicode.txt",270000,Slice.Previous,rest.Start);
        Check(part.End==rest.Start&&rest.End==270000&&part.Text+rest.Text==new string('漢',90000)&&prior.Text==part.Text,"UTF-8 page boundary, previous and next");
        bool bad=false;try{TextSlice.Read(t,path+"bad.txt",2,Slice.First,0);}catch(IOException){bad=true;}
        Check(bad,"reject malformed UTF-8");
        bad=false;try{FindRemote(t,"./reports","link.py");}catch(IOException){bad=true;}
        Check(bad,"reject link before preview read");
        bad=false;try{ReadPdf(t,new RemoteEntry{Size=33554433},path+"timing.pdf");}catch(IOException){bad=true;}
        Check(bad,"limit remote PDF bytes before transfer");
        bad=false;try{ReadPdf(t,new RemoteEntry{Size=9},path+"broken.pdf");}catch(IOException){bad=true;}
        Check(bad,"reject invalid PDF header");
        var data=TableSample.Parse("a,b,c\n\"a,b\",\"x\"\"y\",\"1\n2\"\n=1+1,,",',',false);
        Check(data.Rows.Count==3&&data.Rows[1].SequenceEqual(new[]{"a,b","x\"y","1\n2"})&&data.Rows[2][0]=="=1+1"&&data.Rows[2][2]=="","CSV quoted commas, escapes, multiline, inert formula and empty field");
        Check(TableSample.Parse("A\tB\nx\t",'\t',true).Rows.Count==1,"skip incomplete TSV row");
        bad=false;try{TableSample.Parse("\"no end",',',false);}catch(InvalidDataException){bad=true;}
        Check(bad,"reject unterminated CSV field");
        ExerciseView(a,t,path+"core.sv",d=>{
            var list=ChildrenOf<ListBox>(d).Single();
            var lines=ChildrenOf<CodeLine>(list).ToArray();
            if(lines.Length<4)return false;
            Check(lines[1].Inlines.OfType<Run>().Any(r=>r.Text=="module"&&r.Foreground==previewLilac)&&lines[1].Inlines.OfType<Run>().First().Text.Trim()=="2","syntax color and line numbers");
            Screen(d,"code");
            Click(d,"搜尋   Ctrl+F");var box=ChildrenOf<TextBox>(d).First();box.Text="data_out";
            Check(list.SelectedIndex==5,"code search selects first matching line");
            Click(d,"下一筆");Check(list.SelectedIndex==9,"next match");
            Click(d,"上一筆");Check(list.SelectedIndex==5,"previous match");
            Click(d,"原文");d.UpdateLayout();
            Check(ChildrenOf<TextBox>(d).Any(x=>x.IsReadOnly&&x.Text.Contains("endmodule")),"selectable source view");
            return true;
        });
        ExerciseView(a,t,path+"stats.csv",d=>{
            var grid=ChildrenOf<DataGrid>(d).Single();
            var row=(string[])grid.Items[3];
            Check(grid.Columns.Count==4&&grid.Items.Count==4&&row[0]=="測試"&&row[3]=="two\nlines","remote CSV grid and multiline value");
            Screen(d,"csv");return true;
        });
        ExerciseView(a,t,path+"notes.md",d=>{
            var doc=ChildrenOf<FlowDocumentScrollViewer>(d).Single().Document;
            var paragraphs=doc.Blocks.OfType<Paragraph>().ToList();
            Check(paragraphs.First().FontSize==26&&paragraphs.Any(x=>x.Inlines.OfType<Bold>().Any())&&
                  paragraphs.All(x=>!x.Inlines.OfType<Hyperlink>().Any()),"Markdown heading, bold, code and inert links");
            Screen(d,"markdown");return true;
        });
        ExerciseView(a,t,"./reports/",d=>{
            var list=ChildrenOf<ListBox>(d).Single();Check(list.Items.Count>=9,"folder listing");
            Screen(d,"folder");ChildrenOf<TextBox>(d).First().Text="core";
            Check(list.Items.Count==1&&((RemoteEntry)((ListBoxItem)list.Items[0]).Tag).Name=="core.sv","filter directory without changing browser");
            return true;
        });
        BrowserPreview(a,t);
        ExerciseView(a,t,path+"report.html",d=>{
            var source=ChildrenOf<ListBox>(d).Single().Items.Cast<CodeRow>().Select(x=>x.Value);
            Check(source.SequenceEqual(new[]{"<h1>測試</h1>","<script>void 0</script>"}),"HTML shown as literal UTF-8 source");
            return true;
        });
        ScrollChecks(a,t,path);
        FullSearchChecks(a,t,path);
        int step=0;
        ExerciseView(a,t,path+"paging.log",d=>{
            if(t.Files.Busy)return false;
            var list=ChildrenOf<ListBox>(d).Single();
            var viewer=ChildrenOf<ScrollViewer>(list).Single();
            var rows=list.Items.Cast<CodeRow>().ToList();
            if(step==0){
                Check(rows.Count==500&&rows.First().Value.EndsWith("19500")&&rows.Last().Value.EndsWith("19999"),"initial remote tail");
                step++;viewer.ScrollToTop();return false;
            }
            if(step<=7){
                Check(rows.Count<=6000&&rows.First().Value.EndsWith((19500-step*1000).ToString())&&viewer.VerticalOffset==1000,
                    "bounded backward scroll "+step);
                step++;if(step<=7)viewer.ScrollToTop();else viewer.ScrollToBottom();return false;
            }
            if(step==8){
                Check(rows.Count==6000&&rows.First().Value.EndsWith("13500")&&rows.Last().Value.EndsWith("19499"),"restore evicted forward page");
                step++;Click(d,"開頭");return false;
            }
            if(step==9){
                Check(rows.First().Value.EndsWith("00000"),"jump to log start");
                step++;viewer.ScrollToBottom();return false;
            }
            if(step==10){
                Check(rows.Count==17384&&rows.Last().Value.EndsWith("17383"),"auto-load next page from start");
                step++;Click(d,"檔尾");return false;
            }
            Check(rows.Last().Value.EndsWith("19999")&&ActionButton(d,"即時追蹤").IsVisible,"jump to end without enabling polling");
            return true;
        });
        step=0;
        ExerciseView(a,t,path+"timing.pdf",d=>{
            var img=ChildrenOf<Image>(d).FirstOrDefault();
            if(img==null||img.Source==null||!ChildrenOf<TextBlock>(d).Any(x=>x.Text=="/ 2"))return false;
            var b=new FormatConvertedBitmap((BitmapSource)img.Source,PixelFormats.Bgra32,null,0);
            var rgba=new byte[4];b.CopyPixels(new Int32Rect(b.PixelWidth/2,b.PixelHeight/2,1,1),rgba,4,0);
            if(step==0){
                Check(rgba[0]>rgba[1]&&b.PixelWidth==2000,"Windows PDF page 1 blue pixels");
                Screen(d,"pdf");Click(d,"符合寬度");Click(d,"下一頁");step++;return false;
            }
            if(!ActionButton(d,"上一頁").IsEnabled)return false;
            Check(rgba[1]>rgba[0]&&ChildrenOf<TextBox>(d).First().Text=="2","Windows PDF page 2 green pixels");
            return true;
        });
        step=0;
        ExerciseView(a,t,path+"follow.log",d=>{
            var list=ChildrenOf<ListBox>(d).Single();
            var lines=list.Items.Cast<CodeRow>().Select(x=>x.Value).ToArray();
            if(step==0){
                Check(lines.Single()=="INFO started","initial log sample");
                Click(d,"即時追蹤");step++;return false;
            }
            if(t.Files.Busy)return false;
            if(step==1){File.WriteAllText("append.now","1");step++;return false;}
            if(step==2){
                if(!lines.Contains("PASS appended"))return false;
                Check(lines.Length==2,"follow appended lines over SFTP");File.WriteAllText("rotate.now","1");step++;return false;
            }
            if(!lines.Contains("INFO rotated"))return false;
            Check(lines.Length==1,"follow log rotation");Click(d,"停止追蹤");return true;
        });
        Check(Sftp.Run(t.Engine,Sftp.List,".",null).Any(e=>e.Name=="reports"),"SFTP still usable after preview suite");
    }
 }
}
