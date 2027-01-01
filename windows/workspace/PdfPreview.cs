using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Workstation {
 internal partial class Workspace {
    static Button PeekAction(string text,Action action){
        var b=Link(text,action);b.Padding=new Thickness(11,6,11,6);
        return b;
    }
    static DockPanel PreviewBody(Window d,Session t,string path,string mode,out WrapPanel bar){
        var root=Body(d);var top=new DockPanel{Margin=new Thickness(0,0,6,12)};
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var badge=Label(mode,"#73DCC0",13);badge.Margin=new Thickness(14,0,0,0);
        DockPanel.SetDock(badge,Dock.Right);top.Children.Add(badge);
        var caption=Label(t.Target.Endpoint+"    ·    "+path,"#C7D7E9",14);
        caption.ToolTip=caption.Text;top.Children.Add(caption);
        bar=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(bar,Dock.Bottom);root.Children.Add(bar);
        return root;
    }
    // Use the Windows decoder and render only one page at a time. No browser,
    // external viewer, active links or temporary copy of the remote file.
    static async Task<BitmapSource> RenderPage(PdfDocument doc,uint number){
        using(var page=doc.GetPage(number))
        using(var output=new InMemoryRandomAccessStream()){
            var size=page.Size;
            double scale=2000.0/Math.Max(size.Width,size.Height);
            if(size.Width<=0||size.Height<=0||Double.IsNaN(scale)||Double.IsInfinity(scale)||scale<=0)
                throw new InvalidDataException();
            var opts=new PdfPageRenderOptions{
                DestinationHeight=(uint)Math.Max(1,Math.Round(size.Height*scale)),
                DestinationWidth=(uint)Math.Max(1,Math.Round(size.Width*scale))};
            await page.RenderToStreamAsync(output,opts);
            output.Seek(0);
            using(var stream=output.AsStreamForRead()){
                var bitmap=new BitmapImage();
                bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();
                return bitmap;
            }
        }
    }
    Task ShowPdf(Window owner,Session t,int epoch,string path,string name,byte[] bytes,PreviewPlan restore=null){
        var d=Sheet("PDF 預覽   ·   "+name,860,740);d.Owner=owner;
        WrapPanel bar;var root=PreviewBody(d,t,path,"PDF",out bar);
        var image=new Image{Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center};
        var scroll=new ScrollViewer{Content=image,Background=ColorOf("#0C121B"),Padding=new Thickness(10),
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
        root.Children.Add(scroll);
        var previous=PeekAction("上一頁",delegate{});var next=PeekAction("下一頁",delegate{});
        var page=new TextBox{Width=80,Height=32,MaxLength=8,Text="1",Margin=new Thickness(2,0,6,0)};
        var count=Label("讀取中…","#CEDBEC",13);count.Margin=new Thickness(0,0,12,0);
        var zoom=PeekAction("符合寬度",delegate{});
        bar.Children.Add(previous);bar.Children.Add(page);bar.Children.Add(count);bar.Children.Add(next);bar.Children.Add(zoom);
        bar.Children.Add(PeekAction("關閉",()=>d.Close()));
        var source=new MemoryStream(bytes,false).AsRandomAccessStream();
        PdfDocument doc=null;
        uint current=0;bool running=false,closed=false,wide=false;
        Action update=delegate{
            bool ready=!running&&doc!=null;
            page.IsEnabled=zoom.IsEnabled=ready;
            previous.IsEnabled=ready&&current>0;
            next.IsEnabled=ready&&current+1<doc.PageCount;
        };
        Action fit=delegate{
            scroll.VerticalScrollBarVisibility=wide?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
            zoom.Content=wide?"符合頁面":"符合寬度";
            image.Width=wide?Math.Max(1,scroll.ActualWidth-42):Double.NaN;
            image.Height=wide?Double.NaN:Math.Max(1,scroll.ActualHeight-22);
        };
        scroll.SizeChanged+=delegate{fit();};zoom.Click+=delegate{wide=!wide;fit();};
        Action<uint> go=async index=>{
            if(running||closed||!Live(t,epoch))return;
            running=true;update();
            try{
                if(doc==null)doc=await PdfDocument.LoadFromStreamAsync(source);
                if(closed||!Live(t,epoch))return;
                if(index>=doc.PageCount&&image.Source==null)index=0;
                if(index>=doc.PageCount){page.Text=(current+1).ToString();return;}
                var rendered=await RenderPage(doc,index);
                if(closed||!Live(t,epoch))return;
                image.Source=rendered;current=index;page.Text=(index+1).ToString();
                count.Text="/ "+doc.PageCount;scroll.ScrollToTop();
            }catch(Exception){
                if(!closed){count.Text="無法顯示此頁，請檢查檔案或加密設定。";page.Text=(current+1).ToString();}
            }finally{
                running=false;
                if(closed)source.Dispose();else update();
            }
        };
        previous.Click+=delegate{if(current>0)go(current-1);};next.Click+=delegate{go(current+1);};
        page.KeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key!=Key.Enter)return;
            uint n;if(UInt32.TryParse(page.Text,out n)&&n>0)go(n-1);else page.Text=(current+1).ToString();
            e.Handled=true;
        };
        d.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(page.IsKeyboardFocusWithin||doc==null)return;
            if(e.Key==Key.Left&&current>0){go(current-1);e.Handled=true;}
            if(e.Key==Key.Right&&next.IsEnabled){go(current+1);e.Handled=true;}
        };
        d.Closed+=delegate{closed=true;image.Source=null;if(!running)source.Dispose();};
        d.ContentRendered+=delegate{go(restore==null?0u:(uint)restore.Row);};update();return ShowDocument(d,t,path,()=>new PreviewPlan{Row=(int)current});
    }
 }
}
