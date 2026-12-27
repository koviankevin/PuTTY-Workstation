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
        a.Entries.SelectedItem=a.Entries.Items.Cast<ListBoxItem>().Single(x=>((RemoteEntry)x.Tag).Name=="reports");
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
        int step=0;
        ExerciseView(a,t,path+"paging.log",d=>{
            if(t.Files.Busy)return false;
            var rows=ChildrenOf<ListBox>(d).Single().Items.Cast<CodeRow>().ToList();
            if(step==0){
                Check(rows.Count==500&&rows.First().Value.EndsWith("19500")&&rows.Last().Value.EndsWith("19999"),"initial remote tail");
                step++;Click(d,"開頭");return false;
            }
            if(step==1){
                Check(rows.First().Value.EndsWith("00000"),"jump to log start");
                step++;Click(d,"下一段");return false;
            }
            Check(rows.Last().Value.EndsWith("19999"),"next page reaches end of log");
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
