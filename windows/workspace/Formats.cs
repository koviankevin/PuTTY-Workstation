using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {

 internal partial class Workspace {

    static byte[] PeekBytes(Session t,string path,ulong length,int limit){
        byte[] bytes=new byte[(int)Math.Min(length,(ulong)limit)];
        using(var input=new Sftp.Reader(t.Engine,path)){
            if(input.Read(bytes,bytes.Length)!=bytes.Length)throw new IOException("遠端檔案已變更。");
        }
        return bytes;
    }
    static string HexDump(byte[] data){
        var s=new StringBuilder();
        for(int p=0;p<data.Length&&p<65536;p+=16){
            int n=Math.Min(16,data.Length-p);
            s.Append(p.ToString("X8")).Append("   ").Append(BitConverter.ToString(data,p,n).Replace('-',' ').PadRight(50));
            for(int i=p;i<p+n;i++)s.Append(data[i]>=32&&data[i]<127?(char)data[i]:'.');
            s.AppendLine();
        }
        return s.ToString();
    }
    static string ArchiveList(string file,byte[] bytes){
        var rows=new StringBuilder();bool more=false;
        using(var memory=new MemoryStream(bytes)){
            if(file.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)){
                using(var zip=new System.IO.Compression.ZipArchive(memory,System.IO.Compression.ZipArchiveMode.Read)){
                    more=zip.Entries.Count>500;
                    foreach(var e in zip.Entries.Take(500))
                        rows.AppendLine(e.Length.ToString("N0").PadLeft(16)+"   "+CleanText(e.FullName.Substring(0,Math.Min(e.FullName.Length,360))));
                }
            }else{
                bool gzip=Regex.IsMatch(file,@"(?i)\.(tgz|gz)$");
                if(gzip&&!Regex.IsMatch(file,@"(?i)\.(tgz|tar\.gz)$")){
                    if(bytes.Length<18||bytes[0]!=31||bytes[1]!=139||bytes[2]!=8)throw new InvalidDataException();
                    return file.Substring(0,file.Length-3)+"   ·   GZIP 單一資料流    "+BitConverter.ToUInt32(bytes,bytes.Length-4)+" B（模 4 GiB）";
                }
                using(Stream src=gzip?(Stream)new System.IO.Compression.GZipStream(memory,System.IO.Compression.CompressionMode.Decompress):memory)
                using(var reader=new BinaryReader(src)){
                    long budget=32L*1024*1024;
                    for(int i=0;i<500;i++){
                        byte[] head=reader.ReadBytes(512);
                        if(head.Length!=512)throw new InvalidDataException();
                        if(head.All(x=>x==0))break;
                        long size=Convert.ToInt64(Encoding.ASCII.GetString(head,124,12).Trim('\0',' '),8);
                        if(size<0)throw new InvalidDataException();
                        rows.AppendLine(size.ToString("N0").PadLeft(16)+"   "+CleanText(Encoding.UTF8.GetString(head,0,100).TrimEnd('\0')));
                        if(size>budget||i==499){more=true;break;}
                        for(long skip=(size+511)/512*512;skip>0;){
                            int take=(int)Math.Min(65536,skip);if(reader.ReadBytes(take).Length!=take)throw new InvalidDataException();
                            budget-=take;skip-=take;
                        }
                    }
                }
            }
        }
        return rows+(more?"\n已達預覽上限。":"");
    }
    static TreeView DataTree(string name,string text){
        var tree=new TreeView{Background=ColorOf("#111A26"),Foreground=previewBlue,BorderThickness=new Thickness(0)};
        var stack=new Stack<TreeViewItem>();int count=0;
        Action<int,string> add=(depth,value)=>{
            if(depth>40||++count>1600)throw new IOException("結構過大，請查看原文。");
            while(stack.Count>depth)stack.Pop();
            var node=new TreeViewItem{Header=value,IsExpanded=depth<2,Foreground=previewBlue,Padding=new Thickness(3)};
            (stack.Count==0?tree.Items:stack.Peek().Items).Add(node);stack.Push(node);
        };
        if(name.EndsWith(".json",StringComparison.OrdinalIgnoreCase)){
            var quotas=new System.Xml.XmlDictionaryReaderQuotas{MaxDepth=40,MaxStringContentLength=65536,MaxNameTableCharCount=65536};
            using(var r=System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text),quotas)){
                while(r.Read()){
                    if(r.NodeType==System.Xml.XmlNodeType.Element)add(r.Depth,(r.GetAttribute("item")??r.LocalName)+"   "+r.GetAttribute("type"));
                    else if(r.NodeType==System.Xml.XmlNodeType.Text&&stack.Count>0)stack.Peek().Header+="    "+r.Value;
                }
            }
        }else{
            var indents=new Stack<int>();
            foreach(string line in text.Split('\n')){
                string value=line.TrimStart();if(value==""||value.StartsWith("#"))continue;
                int indent=line.Length-value.Length;
                while(indents.Count>0&&indents.Peek()>=indent)indents.Pop();
                add(indents.Count,value);indents.Push(indent);
            }
        }
        return tree;
    }
    static double Numeric(string text,double fallback=0){
        double x;
        return Double.TryParse(text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out x)&&
            !Double.IsNaN(x)&&Math.Abs(x)<=1e12?x:fallback;
    }
    static void DrawLine(Canvas canvas,List<Point> points){
        if(points.Count<2)return;
        var line=new System.Windows.Shapes.Polyline{Stroke=previewMint,StrokeThickness=1.6,Points=new System.Windows.Media.PointCollection(points)};
        canvas.Children.Add(line);
    }
    static FrameworkElement Chart(string name,string text){
        var canvas=new Canvas{Width=900,Height=460,Background=ColorOf("#101927"),ClipToBounds=true};
        if(name.EndsWith(".vcd",StringComparison.OrdinalIgnoreCase)){
            var signals=new Dictionary<string,List<Point>>();double time=0;int events=0;
            foreach(string raw in text.Split('\n')){
                string s=raw.Trim();
                if(s.StartsWith("$var ")&&signals.Count<10){
                    string[] f=Regex.Split(s,@"\s+");if(f.Length<6||f[2]!="1"||signals.ContainsKey(f[3]))continue;
                    var label=Label(f[4],"#B4CBE1",13);Canvas.SetLeft(label,8);Canvas.SetTop(label,signals.Count*41+14);
                    canvas.Children.Add(label);signals.Add(f[3],new List<Point>());
                }else if(s.StartsWith("#"))time=Math.Max(time,Numeric(s.Substring(1)));
                else if(s.Length>=2&&"01xXzZ".Contains(s[0])&&signals.ContainsKey(s.Substring(1))){
                    signals[s.Substring(1)].Add(new Point(time,s[0]=='1'?0:s[0]=='0'?1:0.5));
                    if(++events>=12000)break;
                }
            }
            if(time==0||events==0)throw new IOException("此區段找不到單位元波形。請試開頭區段。");
            int row=0;
            foreach(var changes in signals.Values){
                var line=new List<Point>();double y=0;
                foreach(var pt in changes){
                    double x=150+730*pt.X/time;if(line.Count>0)line.Add(new Point(x,y));
                    y=10+row*41+pt.Y*26;line.Add(new Point(x,y));
                }
                if(line.Count>0)line.Add(new Point(880,y));DrawLine(canvas,line);row++;
            }
            canvas.Height=64+row*41;
            var scale=Info("0  –  "+time+" ticks    ·    X / Z 顯示在中線");Canvas.SetTop(scale,row*41+3);canvas.Children.Add(scale);
        }else{
            var values=TableSample.Parse(text,name.EndsWith(".tsv",StringComparison.OrdinalIgnoreCase)?'\t':',',true);
            var series=Enumerable.Range(0,values.Columns).Select(i=>new{Column=i,Points=values.Rows.Select(r=>r.Length>i?Numeric(r[i],Double.NaN):Double.NaN).ToArray()})
                .LastOrDefault(c=>c.Points.Count(x=>!Double.IsNaN(x))>=2);
            if(series==null)throw new IOException("需要至少兩列數值。");
            double min=series.Points.Where(x=>!Double.IsNaN(x)).Min(),max=series.Points.Where(x=>!Double.IsNaN(x)).Max();
            var points=new List<Point>();
            for(int i=0;i<series.Points.Length;i++)if(!Double.IsNaN(series.Points[i]))
                points.Add(new Point(25+850.0*i/(series.Points.Length-1),410-(max==min?180:340*(series.Points[i]-min)/(max-min))));
            DrawLine(canvas,points);
            canvas.Children.Add(Info("第 "+(series.Column+1)+" 欄    ·    依列順序    ·    "+min+" – "+max+"    ·    "+points.Count+" 筆"));
        }
        return new Viewbox{Child=canvas};
    }
    static FrameworkElement Vector(string text){
        var settings=new System.Xml.XmlReaderSettings{DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=262144};
        var group=new System.Windows.Media.DrawingGroup();int count=0;
        using(var input=System.Xml.XmlReader.Create(new StringReader(text),settings)){
            while(input.Read()){
                if(input.NodeType!=System.Xml.XmlNodeType.Element)continue;
                if(++count>1000||input.Depth>25)throw new InvalidDataException();
                Func<string,double> n=k=>Numeric(input.GetAttribute(k));
                Func<string,System.Windows.Media.Brush> paint=k=>{
                    string s=input.GetAttribute(k)??(k=="fill"?"black":"none");
                    if(s=="none")return null;
                    if(!Regex.IsMatch(s,@"\A(?:#[0-9A-Fa-f]{3,8}|[a-zA-Z]{1,24})\z"))throw new InvalidDataException();
                    return new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(s));
                };
                System.Windows.Media.Geometry shape;
                switch(input.LocalName){
                  case "svg":case "g":case "title":case "desc":continue;
                  case "rect":shape=new System.Windows.Media.RectangleGeometry(new Rect(n("x"),n("y"),n("width"),n("height")));break;
                  case "circle":shape=new System.Windows.Media.EllipseGeometry(new Point(n("cx"),n("cy")),n("r"),n("r"));break;
                  case "ellipse":shape=new System.Windows.Media.EllipseGeometry(new Point(n("cx"),n("cy")),n("rx"),n("ry"));break;
                  case "line":shape=new System.Windows.Media.LineGeometry(new Point(n("x1"),n("y1")),new Point(n("x2"),n("y2")));break;
                  case "path":shape=System.Windows.Media.Geometry.Parse(input.GetAttribute("d"));break;
                  case "polygon":case "polyline":shape=System.Windows.Media.Geometry.Parse("M"+input.GetAttribute("points")+(input.LocalName=="polygon"?"Z":""));break;
                  default:throw new IOException("只接受基本 SVG 幾何，不載入外部內容。");
                }
                var stroke=paint("stroke");
                group.Children.Add(new System.Windows.Media.GeometryDrawing(paint("fill"),stroke==null?null:new System.Windows.Media.Pen(stroke,Math.Max(0,Numeric(input.GetAttribute("stroke-width"),1))),shape));
            }
        }
        if(group.Children.Count==0)throw new InvalidDataException();
        return new Border{Background=System.Windows.Media.Brushes.White,Child=new Image{Source=new System.Windows.Media.DrawingImage(group)}};
    }
    void ShowFormat(Window owner,string name,string text){
        try{
            var d=Sheet("資料預覽   ·   "+name,920,name.EndsWith(".vcd",StringComparison.OrdinalIgnoreCase)?410:580);d.Owner=owner;
            string ext=Path.GetExtension(name).ToLowerInvariant();
            d.Content=ext==".svg"?Vector(text):Regex.IsMatch(ext,@"^\.(json|ya?ml)$")?DataTree(name,text):Chart(name,text);
            d.ShowDialog();
        }catch(Exception ex){MessageBox.Show(owner,"目前區段無法繪製。\n"+ex.Message);}
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    // The focused child belongs to the native terminal's input thread.
    static bool ControlHeld(){
        return GetAsyncKeyState(17)<0&&GetAsyncKeyState(16)>=0&&GetAsyncKeyState(18)>=0&&
            GetAsyncKeyState(System.Windows.Forms.SystemInformation.MouseButtonsSwapped?2:1)>=0;
    }
    async Task HoverFile(Session t,int epoch,FilePick hit){
        int revision=t.HoverRevision;
        if(!t.Target.Hover||hit.Scrolled||!ControlHeld())return;
        string name=FilePick.Suggest(hit.Name);
        if(name.StartsWith(".")||!Regex.IsMatch(name,@"^[^/\\:]{1,150}\.[^/\\:]{1,20}$"))return;
        string dir=hit.Hint;
        if(!FilePick.Absolute(dir)||t.Files.Busy||active!=t)return;
        var mouse=System.Windows.Forms.Cursor.Position;
        string path=Sftp.Join(dir,name);string value=null;System.Windows.Media.Imaging.BitmapSource image=null;
        t.Files.Busy=true;
        try{
            await Task.Run(()=>{
                var entry=FindRemote(t,dir,name);if(entry.Folder||entry.Size>2097152)return;
                if(Viewable(entry))image=FetchPreview(t,entry,path);
                else value=CleanText(Encoding.UTF8.GetString(PeekBytes(t,path,entry.Size,900)));
            });
        }finally{t.Files.Busy=false;}
        if((image==null&&String.IsNullOrEmpty(value))||revision!=t.HoverRevision||t.RemotePriority||
            !Live(t,epoch)||active!=t||!w.IsActive||!w.IsEnabled||
            !ControlHeld()||mouse!=System.Windows.Forms.Cursor.Position)return;
        var panel=new StackPanel{MaxWidth=370,MaxHeight=255,ClipToBounds=true};
        panel.Children.Add(Info(name+"   ·   Ctrl+點擊"));
        if(image!=null)panel.Children.Add(new Image{Source=image,MaxHeight=202});
        else panel.Children.Add(Label(value,"#DDEAF6",13));
        var tip=new System.Windows.Controls.Primitives.Popup{IsHitTestVisible=false,PlacementTarget=w,
            Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint,HorizontalOffset=14,VerticalOffset=16,
            Child=new Border{Background=ColorOf("#162334"),Padding=new Thickness(12),Child=panel}};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(85)};int ticks=0;
        timer.Tick+=delegate{
            if(++ticks>36||revision!=t.HoverRevision||t.RemotePriority||locked||active!=t||!w.IsActive||!Live(t,epoch)||!ControlHeld()||
                mouse!=System.Windows.Forms.Cursor.Position){tip.IsOpen=false;timer.Stop();}
        };
        tip.IsOpen=true;timer.Start();
    }
 }
}
