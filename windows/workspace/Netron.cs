using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 // A short-lived, loopback-only capability URL. There is no file system
 // mapping, arbitrary fetch, upload endpoint or remote model URL.
 internal sealed class NetronViewer : IDisposable {
    readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
    readonly string host,prefix;
    byte[] payload;
    readonly System.Threading.Timer timeout;
    int claimed,disposed;
    static readonly Lazy<Dictionary<string,byte[]>> assets=new Lazy<Dictionary<string,byte[]>>(LoadAssets);
    static Dictionary<string,byte[]> LoadAssets(){
        var result=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        using(var stream=typeof(NetronViewer).Assembly.GetManifestResourceStream("Netron.zip"))
        using(var archive=new ZipArchive(stream,ZipArchiveMode.Read)){
            foreach(var entry in archive.Entries)using(var source=entry.Open())using(var data=new MemoryStream()){
                source.CopyTo(data);result.Add(entry.FullName,data.ToArray());
            }
        }
        return result;
    }
    // Use the bundled schema's enum labels without loading a JS engine.
    static readonly Lazy<Dictionary<string,string>> labels=new Lazy<Dictionary<string,string>>(delegate{
        var map=new Dictionary<string,string>();
        string schema=Encoding.UTF8.GetString(assets.Value["tflite-schema.js"]);
        foreach(var kind in new[]{"BuiltinOperator","TensorType"}){
            int start=schema.IndexOf("tflite."+kind+" = {",StringComparison.Ordinal);
            if(start<0)continue;
            int end=schema.IndexOf('}',start);if(end<0)continue;
            foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(schema.Substring(start,end-start),@"'(\d+)':\s*'(\w+)'"))
                map[kind+m.Groups[1].Value]=m.Groups[2].Value;
        }
        return map;
    });
    internal static string SchemaName(string kind,int id){
        string value;return labels.Value.TryGetValue(kind+id,out value)?value:kind+" #"+id;
    }
    internal string Url {get{return "http://"+host+prefix;}}
    internal NetronViewer(byte[] bytes){
        if(!assets.Value.ContainsKey("index.html"))throw new InvalidDataException();
        var random=new byte[24];
        using(var gen=RandomNumberGenerator.Create())gen.GetBytes(random);
        prefix="/"+BitConverter.ToString(random).Replace("-","")+"/";
        payload=bytes;
        listener.ExclusiveAddressUse=true;listener.Start(16);
        host="127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port;
        timeout=new System.Threading.Timer(_=>Dispose(),null,120000,Timeout.Infinite);
        Task.Run((Func<Task>)Accept);
    }
    async Task Accept(){
        var slots=new SemaphoreSlim(12);
        try{
            for(int i=0;i<128;i++){
                var client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                if(!slots.Wait(0)){client.Close();continue;}
                Dispatch(client,slots);
            }
        }catch(ObjectDisposedException){}catch(SocketException){}catch(InvalidOperationException){}
        finally{Dispose();}
    }
    void Dispatch(TcpClient client,SemaphoreSlim slots){
        Task.Run(()=>{
            try{
                using(client){
                    client.ReceiveTimeout=4000;client.SendTimeout=15000;
                    using(var io=client.GetStream())Serve(io);
                }
            }catch(IOException){}catch(SocketException){}catch(ObjectDisposedException){}
            finally{slots.Release();}
        });
    }
    static string TypeOf(string key){
        switch(Path.GetExtension(key)){
            case ".html":return "text/html; charset=utf-8";
            case ".js":return "text/javascript; charset=utf-8";
            case ".css":return "text/css; charset=utf-8";
            case ".json":return "application/json";
            case ".png":return "image/png";
            case ".ico":return "image/x-icon";
            case ".txt":return "text/plain; charset=utf-8";
            default:return "application/octet-stream";
        }
    }
    void Serve(NetworkStream io){
        byte[] buf=new byte[12288];int count=0;
        var deadline=DateTime.UtcNow.AddSeconds(5);
        while(count<buf.Length&&DateTime.UtcNow<deadline){
            int n=io.Read(buf,count,buf.Length-count);
            if(n==0)return;
            count+=n;
            if(count>=4&&buf[count-4]==13&&buf[count-3]==10&&buf[count-2]==13&&buf[count-1]==10)break;
        }
        var lines=Encoding.ASCII.GetString(buf,0,count).Split(new[]{"\r\n"},StringSplitOptions.None);
        string start="GET "+prefix;
        var request=lines[0].Split(' ');
        if(lines.Length<4||lines[lines.Length-2]!=""||lines[lines.Length-1]!=""||
           !lines[0].StartsWith(start,StringComparison.Ordinal)||request.Length!=3||request[2]!="HTTP/1.1"||
           lines.Count(x=>x.StartsWith("Host:",StringComparison.OrdinalIgnoreCase))!=1||
           !lines.Contains("Host: "+host,StringComparer.OrdinalIgnoreCase)||
           lines.Contains("Sec-Fetch-Site: cross-site",StringComparer.OrdinalIgnoreCase)||
           Volatile.Read(ref disposed)!=0){Reject(io);return;}
        // Netron appends cache-busting timestamps and version parameters.
        string key=request[1].Substring(prefix.Length).Split('?')[0];
        if(key=="")key="index.html";
        byte[] bytes;
        bool model=key=="model.tflite";
        if(model){
            if(!lines.Contains("Sec-Fetch-Site: same-origin",StringComparer.OrdinalIgnoreCase)||
               Interlocked.CompareExchange(ref claimed,1,0)!=0){Reject(io);return;}
            bytes=Interlocked.Exchange(ref payload,null);
        }else if(!assets.Value.TryGetValue(key,out bytes)){Reject(io);return;}
        var header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: "+TypeOf(key)+
            "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"+
            "Cross-Origin-Resource-Policy: same-origin\r\nContent-Security-Policy: default-src 'none'; "+
            "script-src 'self'; worker-src 'self'; connect-src 'self'; style-src 'self' 'unsafe-inline'; "+
            "img-src 'self' data: blob:; frame-ancestors 'none'; form-action 'none'; base-uri 'none'\r\n"+
            "Content-Length: "+bytes.Length+"\r\n\r\n");
        try{io.Write(header,0,header.Length);io.Write(bytes,0,bytes.Length);}
        finally{if(model)Array.Clear(bytes,0,bytes.Length);}
    }
    static void Reject(Stream io){
        var b=Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
        io.Write(b,0,b.Length);
    }
    public void Dispose(){
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        timeout.Dispose();listener.Stop();
        if(Interlocked.CompareExchange(ref claimed,1,0)==0){
            var unclaimed=Interlocked.Exchange(ref payload,null);
            Array.Clear(unclaimed,0,unclaimed.Length);
        }
    }
 }

 internal partial class Workspace {
    static bool TfliteHeader(byte[] head,ulong length){
        if(head.Length<12||Encoding.ASCII.GetString(head,4,4)!="TFL3")return false;
        uint root=BitConverter.ToUInt32(head,0);
        return root>=8&&root%4==0&&(ulong)root+4<=length;
    }
    const ulong ModelLimit=512UL*1024*1024;
    static byte[] ReadModel(Session t,string path,ulong length,byte[] head,CancellationToken cancel,IProgress<int> progress){
        if(length>ModelLimit||!TfliteHeader(head,length))throw new InvalidDataException("無法辨識 TFLite 模型。");
        var data=new byte[(int)length];var block=new byte[262144];
        using(var input=new Sftp.Reader(t.Engine,path)){
            int last=-1;
            for(int offset=0;offset<data.Length;){
                cancel.ThrowIfCancellationRequested();
                int n=input.Read(block,Math.Min(block.Length,data.Length-offset));
                if(n==0)throw new IOException("模型已變更，請重新預覽。");
                Buffer.BlockCopy(block,0,data,offset,n);offset+=n;
                int percent=(int)(100L*offset/data.Length);
                if(percent!=last)progress.Report(last=percent);
            }
            if(input.Read(block,1)!=0||!head.SequenceEqual(data.Take(head.Length)))
                throw new IOException("模型已變更，請重新預覽。");
        }
        return data;
    }
    Task ShowModel(Window owner,Session t,int epoch,string path,RemoteEntry file,byte[] head){
        var d=Sheet("TFLite 模型預覽",640,294);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page("TensorFlow Lite",file.Name+"    ·    "+file.DisplaySize);
        var status=Info(file.Size>ModelLimit?"模型超過 512 MiB，請用 SFTP 下載後開啟。":
            "透過 SFTP 讀取完整模型，在本機瀏覽器顯示 Netron。請只開啟信任的模型，使用後關閉瀏覽器分頁。");
        page.Children.Add(status);root.Children.Add(Scroll(page));
        var open=Link("用 Netron 預覽",delegate{},true);
        var hex=Link("十六進位",async delegate{d.Close();await ShowHex(owner,t,path,file.Name,HexDump(head));});
        open.IsEnabled=file.Size<=ModelLimit;open.IsDefault=true;
        var cancel=new CancellationTokenSource();
        d.Closed+=delegate{cancel.Cancel();};
        open.Click+=async delegate{
            if(!Live(t,epoch)||t.Files.Busy){status.Text="請確認連線並等候檔案操作完成。";return;}
            open.IsEnabled=hex.IsEnabled=false;t.Files.Busy=true;
            var progress=new Progress<int>(n=>{if(d.IsVisible&&t.Files.Busy)status.Text="讀取模型中   "+n+"%";});
            try{
                var bytes=await Task.Run(()=>ReadModel(t,path,file.Size,head,cancel.Token,progress));
                if(!d.IsVisible||!Live(t,epoch)){Array.Clear(bytes,0,bytes.Length);return;}
                var viewer=new NetronViewer(bytes);
                try{
#if TEST_BUILD
                    File.WriteAllText("netron-url",viewer.Url);
#else
                    using(var browser=Process.Start(new ProcessStartInfo(viewer.Url){UseShellExecute=true})){}
#endif
                    d.Close();
                }catch{viewer.Dispose();throw;}
            }catch(Exception ex){if(d.IsVisible)status.Text=ex.Message;}
            finally{t.Files.Busy=false;hex.IsEnabled=open.IsEnabled=true;}
        };
        foot.Children.Add(Link("關閉",d.Close));foot.Children.Add(hex);foot.Children.Add(open);
        return ShowDocument(d,t,path);
    }
    Task ShowHex(Window owner,Session t,string path,string name,string special){
        var pane=Sheet("資料預覽   ·   "+name,940,610);pane.Owner=owner;
        var box=ReadOnlyText();box.Text=special;pane.Content=box;return ShowDocument(pane,t,path);
    }
 }
}
