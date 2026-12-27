using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using System.Windows.Media.Imaging;
namespace Workstation {
 internal partial class Workspace {

    static BitmapSource Decode(byte[] input){
        if(input.Length<33||input.Length>16777216)throw new InvalidDataException("PNG 太大或資料不足。");
        Func<int,long> read=i=>((long)input[i]<<24)+((long)input[i+1]<<16)+(input[i+2]<<8)+input[i+3];
        long width=read(16),height=read(20);
        if(width<1||height<1||width>16777216||height>16777216||width*height>16777216)throw new InvalidDataException("圖片超過 16,777,216 像素。");
        using(var data=new MemoryStream(input,false)){
            var decoder=new PngBitmapDecoder(data,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
            var frame=decoder.Frames[0];
            if(frame.PixelWidth!=width||frame.PixelHeight!=height)throw new InvalidDataException();
            return frame;
        }
    }
    static byte[] Encode(BitmapSource source,Int32Rect crop,double scale){
        BitmapSource img=source;
        if(crop.Width>0&&crop.Height>0)img=new CroppedBitmap(source,crop);
        if(scale<1)img=new TransformedBitmap(img,new ScaleTransform(scale,scale));
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
        using(var result=new MemoryStream()){
            png.Save(result);
            if(result.Length>16777216)throw new IOException("壓縮後仍超過 16 MiB，請裁切或降低比例。");
            return result.ToArray();
        }
    }
    byte[] EditPicture(Session t,byte[] input){
        var source=Decode(input);
        var d=Sheet("確認貼圖   ·   "+t.Target.Name,760,565);var root=Body(d);
        var foot=Footer(root);var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(Info(t.Target.Endpoint+"   →   "+t.Target.ImageDir,Accent(t.Target)));
        var size=Info("拖曳框選要保留的範圍   ·   "+source.PixelWidth+" × "+source.PixelHeight);top.Children.Add(size);
        var art=new Grid{Width=source.PixelWidth,Height=source.PixelHeight,Background=Brushes.Black,Cursor=Cursors.Cross};
        art.Children.Add(new Image{Source=source,Stretch=Stretch.Fill});
        var overlay=new Canvas();
        var outline=new Border{BorderThickness=new Thickness(2),BorderBrush=ColorOf("#68FFD4"),Background=ColorOf("#245CE5C1"),Visibility=Visibility.Hidden};
        overlay.Children.Add(outline);art.Children.Add(overlay);
        root.Children.Add(new Viewbox{Child=art,Stretch=Stretch.Uniform});
        Int32Rect crop=Int32Rect.Empty;Point start=new Point();
        art.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){start=e.GetPosition(art);art.CaptureMouse();};
        art.MouseMove+=delegate(object sender,MouseEventArgs e){
            if(!art.IsMouseCaptured)return;
            var point=e.GetPosition(art);
            int x=(int)Math.Max(0,Math.Min(start.X,point.X)),y=(int)Math.Max(0,Math.Min(start.Y,point.Y));
            int width=(int)Math.Min(art.Width,Math.Max(start.X,point.X))-x;
            int height=(int)Math.Min(art.Height,Math.Max(start.Y,point.Y))-y;
            if(width<1||height<1)return;
            crop=new Int32Rect(x,y,width,height);
            Canvas.SetLeft(outline,x);Canvas.SetTop(outline,y);outline.Width=width;outline.Height=height;
            outline.Visibility=Visibility.Visible;size.Text="裁切範圍   "+width+" × "+height+"   ·   只上傳框選部分";
        };
        art.MouseLeftButtonUp+=delegate{art.ReleaseMouseCapture();};
        var scale=new ComboBox{ItemsSource=new[]{"原尺寸","75%","50%","25%"},SelectedIndex=0,Width=118,Margin=new Thickness(0,0,10,0)};
        foot.Children.Add(scale);foot.Children.Add(Link("取消裁切",delegate{crop=Int32Rect.Empty;outline.Visibility=Visibility.Hidden;size.Text="使用整張圖片";}));
        byte[] result=null;
        foot.Children.Add(Link("取消",()=>d.Close()));
        foot.Children.Add(Link("上傳並貼上路徑",delegate{
            try{result=Encode(source,crop,new[]{1,.75,.5,.25}[scale.SelectedIndex]);d.Close();}
            catch(Exception e){MessageBox.Show(d,e.Message);}
        },true));
        d.ShowDialog();return result;
    }
    static string PicturePath(Site s){return s.ImageDir+"/putty-"+Guid.NewGuid().ToString("N")+".png";}
    async void Picture(Session t){
        if(t.Files.Busy){Text("Status").Text="目前有傳輸或查詢，請稍後再貼圖。";return;}
        var state=t.Files;int session=t.Epoch;
        state.Busy=true;
        try{
            byte[] source=await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Preview));
            if(active!=t||session!=t.Epoch||locked)return;
            var bytes=EditPicture(t,source);
            if(bytes==null||active!=t||session!=t.Epoch||locked)return;
            string path=PicturePath(t.Target);
            state.Transferring=true;state.Note="上傳圖片中…";state.Error=false;ShowFiles();
            await Task.Run(()=>Sftp.Image(t.Engine,path,bytes,(n,total)=>{
                state.Progress="  "+(100.0*n/total).ToString("0")+"%";
                if(state.Cancel)throw new OperationCanceledException();
            }));
            if(session!=t.Epoch)return;
            t.Temporary[path]=t.Target.Expire==0?DateTime.MaxValue:DateTime.UtcNow.AddMinutes(new[]{0,10,60,1440}[t.Target.Expire]);
            state.Note="已上傳   "+path;
            LogTransfer(t,state.Note);
            if(!locked&&active==t&&tabs.Contains(t))await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Paste,".",path));
            else LogTransfer(t,"已切換分頁，未填入圖片路徑。");
        }catch(Exception ex){
            state.Error=true;state.Note=ex is OperationCanceledException?"已取消，遠端可能有未完成的圖片。":ex.Message;
            LogTransfer(t,state.Note);if(!locked&&active==t)Warn(state.Note);
        }finally{FinishRequest(t);}
    }
    async void CleanDue(Session t){
        if(t.Files.Busy||locked||t.Temporary.Count==0)return;
        var path=t.Temporary.Where(x=>x.Value<=DateTime.UtcNow).Select(x=>x.Key).FirstOrDefault();
        if(path==null)return;
        t.Temporary.Remove(path);
        if(!Regex.IsMatch(path,@"\A"+Regex.Escape(t.Target.ImageDir)+@"/putty-[a-f0-9]{32}\.png\z"))return;
        t.Files.Busy=true;
        try{await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Clean,path));LogTransfer(t,"已清理   "+path);}
        catch(Exception){LogTransfer(t,"圖片未清理，請自行確認   "+path);}
        finally{t.Files.Busy=false;}
    }
 }
}
