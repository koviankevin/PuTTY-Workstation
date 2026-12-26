using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Workstation {
 internal class RemoteEntry {
    public string Name;
    public ulong Size;
    public bool Folder;
    public string DisplaySize {get{
        if(Folder||Size==UInt64.MaxValue)return "";
        if(Size<1024)return Size+" B";
        if(Size<1048576)return (Size/1024.0).ToString("0.#")+" KiB";
        return (Size/1048576.0).ToString("0.#")+" MiB";
    }}
 }
 internal class FileState {
    public string Directory=".", Note="";
    public bool Open, Busy, Error, Loaded;
    public List<RemoteEntry> Entries=new List<RemoteEntry>();
 }
 internal static class Sftp {
    internal const int List=1,Get=2,Put=3,Limit=16777216;
    static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
    static void Number(Stream stream,int value){
        for(int i=24;i>=0;i-=8)stream.WriteByte((byte)(value>>i));
    }
    static uint Next(Stream input){
        uint v=0;
        for(int i=0;i<4;i++){int b=input.ReadByte();if(b<0)throw new EndOfStreamException();v=(v<<8)|(byte)b;}
        return v;
    }
    static byte[] Bytes(Stream input,uint limit){
        uint n=Next(input);
        if(n>limit)throw new InvalidDataException("SFTP 回應超過大小限制。");
        byte[] data=new byte[n];
        int offset=0;
        while(offset<data.Length){
            int got=input.Read(data,offset,data.Length-offset);
            if(got==0)throw new EndOfStreamException();offset+=got;
        }
        return data;
    }
    static void Validate(string path){
        if(String.IsNullOrEmpty(path)||utf8.GetByteCount(path)>4096||Regex.IsMatch(path,@"[\p{Cc}\p{Cf}]"))
            throw new InvalidDataException("遠端路徑無效或太長。");
    }
    public static string Join(string dir,string name){
        if(String.IsNullOrEmpty(name)||name.Contains("/")||name.Contains("\\")||name=="."||name=="..")throw new InvalidDataException();
        string result=dir.TrimEnd('/')+"/"+name;Validate(result);return result;
    }
    public static string Parent(string dir){
        dir=dir.TrimEnd('/');
        if(dir=="")return "/";
        if(dir==".")return "..";
        if(dir==".."||dir.EndsWith("/.."))return dir+"/..";
        int i=dir.LastIndexOf('/');return i<0?".":i==0?"/":dir.Substring(0,i);
    }
    static byte[] Exchange(Process engine,int op,string path,string local){
        Validate(path);
        var name=utf8.GetBytes(path);
        byte[] data=new byte[0];
        if(op==Put){
            using(var file=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(file.Length>Limit)throw new IOException("單檔上限為 16 MiB。");
                data=new byte[(int)file.Length];
                for(int i=0;i<data.Length;){
                    int n=file.Read(data,i,data.Length-i);
                    if(n==0)throw new EndOfStreamException();
                    i+=n;
                }
            }
        }
        Stream writer=engine.StandardInput.BaseStream,reader=engine.StandardOutput.BaseStream;
        writer.WriteByte((byte)op);Number(writer,name.Length);Number(writer,data.Length);
        writer.Write(name,0,name.Length);writer.Write(data,0,data.Length);writer.Flush();
        int status=reader.ReadByte();if(status<0)throw new EndOfStreamException();
        var reply=Bytes(reader,Limit);
        if(status!=0){
            string[] errors={"","請先登入並確認主機支援 SFTP。","無法開啟，請檢查權限、路徑或同名檔案。",
                "超過單檔 16 MiB 或目錄 4096 項限制。","SFTP 操作未完成。","SFTP 逾時。"};
            throw new IOException(status<errors.Length?errors[status]:errors[4]);
        }
        return reply;
    }
    public static List<RemoteEntry> Run(Process engine,int op,string remote,string local){
        byte[] reply=Exchange(engine,op,remote,local);
        if(op==Get){
            // Never map a server-provided path to disk. Save only to the user-selected new file.
            using(var file=new FileStream(local,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                file.Write(reply,0,reply.Length);
        }
        if(op!=List)return null;
        var result=new List<RemoteEntry>();
        using(var stream=new MemoryStream(reply)){
            while(stream.Position<stream.Length){
                var name=Bytes(stream,4096);
                uint mode=Next(stream);
                ulong size=((ulong)Next(stream)<<32)|Next(stream);
                string s;
                try{s=utf8.GetString(name);}catch(DecoderFallbackException){continue;}
                if(s==""||s=="."||s==".."||s.Contains("/")||s.Contains("\\")||Regex.IsMatch(s,@"[\p{Cc}\p{Cf}]"))continue;
                result.Add(new RemoteEntry{Name=s,Size=size,Folder=(mode&0xF000)==0x4000});
            }
        }
        return result.OrderByDescending(e=>e.Folder).ThenBy(e=>e.Name).ToList();
    }
 }
 internal partial class Workspace {
    ListBox Entries {get{return Get<ListBox>("Entries");}}
    RemoteEntry Chosen {get{var row=Entries.SelectedItem as ListBoxItem;return row==null?null:row.Tag as RemoteEntry;}}
    void SetupFiles(){
        ActionOn("Files",delegate{if(active!=null)ToggleFiles(!active.Files.Open);});
        ActionOn("Dismiss",delegate{ToggleFiles(false);});
        ActionOn("Reload",Browse);
        ActionOn("Up",delegate{if(active!=null)Request(active,Sftp.List,Sftp.Parent(active.Files.Directory),null);});
        ActionOn("Send",Upload);
        ActionOn("Receive",Download);
        Field("Remote").KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;Browse();}};
        Entries.SelectionChanged+=delegate{Btn("Receive").IsEnabled=Chosen!=null&&!Chosen.Folder&&active!=null&&!active.Files.Busy;};
        Entries.MouseDoubleClick+=delegate(object o,MouseButtonEventArgs e){
            var row=ItemsControl.ContainerFromElement(Entries,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row!=null&&row.IsSelected)EnterEntry();
        };
        Entries.KeyDown+=delegate(object o,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;EnterEntry();}};
    }
    void EnterEntry(){
        var entry=Chosen;
        if(entry==null||active==null)return;
        if(!entry.Folder){Download();return;}
        try{Request(active,Sftp.List,Sftp.Join(active.Files.Directory,entry.Name),null);}
        catch(Exception e){Warn(e.Message);}
    }
    void Browse(){if(active!=null)Request(active,Sftp.List,Field("Remote").Text,null);}
    void ToggleFiles(bool show){
        if(active==null)return;
        active.Files.Open=show;
        if(show && w.ActualWidth<970 && RailOpen){railChoice=false;SetRail(false);}
        if(show&&!active.Files.Loaded&&!active.Files.Busy)Request(active,Sftp.List,active.Files.Directory,null);
        else ShowFiles();
    }
    void ShowFiles(){
        bool show=active!=null&&active.Files.Open;
        Get<Border>("Browser").Visibility=Vis(show);
        Btn("Files").Background=ColorOf(show?"#23423F":"Transparent");
        if(!show)return;
        var state=active.Files;
        Text("Destination").Text=active.Target.Endpoint;
        Text("Destination").ToolTip=active.Target.Endpoint;
        Field("Remote").Text=state.Directory;
        Text("FileNote").Text=state.Note;
        Text("FileNote").Foreground=ColorOf(state.Error?"#FFAF9B":"#A8CBD0");
        foreach(string name in new[]{"Send","Up","Reload"})Btn(name).IsEnabled=!state.Busy;
        Btn("Receive").IsEnabled=false;
        Field("Remote").IsEnabled=Entries.IsEnabled=!state.Busy;
        Entries.Items.Clear();
        foreach(var entry in state.Entries){
            var line=new DockPanel();
            var glyph=Icon(entry.Folder?"\uE8B7":"\uE8A5",entry.Folder?"#F0C887":"#91B5D4",14);
            glyph.Margin=new Thickness(0,0,11,0);line.Children.Add(glyph);
            var size=Label(entry.DisplaySize,"#9EB3C9",11);
            DockPanel.SetDock(size,Dock.Right);size.Margin=new Thickness(6,0,0,0);line.Children.Add(size);
            line.Children.Add(Label(entry.Name,"#E5EDF7",13));
            Entries.Items.Add(new ListBoxItem{Content=line,Tag=entry,ToolTip=entry.Name});
        }
    }

    void Upload(){
        var t=active;if(t==null||t.Files.Busy)return;
        var dialog=new OpenFileDialog{Title="上傳到 "+t.Target.Endpoint+"   "+t.Files.Directory,CheckFileExists=true};
        if(dialog.ShowDialog(w)!=true||active!=t)return;
        try{
            var remote=Sftp.Join(t.Files.Directory,Path.GetFileName(dialog.FileName));
            if(Ask("上傳到 "+t.Target.Endpoint+" ？\n"+remote))Request(t,Sftp.Put,remote,dialog.FileName);
        }catch(Exception e){Warn(e.Message);}
    }
    void Download(){
        var t=active;var entry=Chosen;
        if(entry==null||entry.Folder||t==null||t.Files.Busy)return;
        if(entry.Size!=UInt64.MaxValue&&entry.Size>Sftp.Limit){Warn("單檔上限為 16 MiB。");return;}
        string file=entry.Name;
        if(file.IndexOfAny(Path.GetInvalidFileNameChars())>=0||file.Length>180||
           Regex.IsMatch(file,@"^(CON|PRN|NUL|AUX|COM\d|LPT\d)(\.|$)|[ .]$",RegexOptions.IgnoreCase))file="download.bin";
        var dialog=new SaveFileDialog{Title="下載新檔案   ·   "+t.Target.Endpoint,FileName=file,OverwritePrompt=false,AddExtension=false};
        if(dialog.ShowDialog(w)!=true||active!=t)return;
        try{
            if(File.Exists(dialog.FileName)||dialog.FileName.IndexOf(':',2)>=0)throw new IOException("請選擇新的檔名。");
            Request(t,Sftp.Get,Sftp.Join(t.Files.Directory,entry.Name),dialog.FileName);
        }catch(Exception e){Warn(e.Message);}
    }
    async void Request(Session t,int op,string remote,string local){
        var state=t.Files;
        if(state.Busy||!tabs.Contains(t)||closing)return;
        state.Busy=true;state.Error=false;
        state.Note=op==Sftp.List?"讀取目錄中…":op==Sftp.Put?"上傳中…":"下載中…";
        if(t==active)ShowFiles();
        try{
            var entries=await Task.Run(()=>Sftp.Run(t.Engine,op,remote,local));
            if(op==Sftp.List){
                state.Loaded=true;state.Directory=remote;state.Entries=entries;
                state.Note=entries.Count==0?"目錄是空的":entries.Count+" 個項目";
            }else{
                state.Note=(op==Sftp.Put?"已上傳   ":"已下載   ")+Path.GetFileName(local);
                if(op==Sftp.Put){
                    try{state.Entries=await Task.Run(()=>Sftp.Run(t.Engine,Sftp.List,state.Directory,null));state.Loaded=true;}
                    catch(Exception){state.Note+="，請重新整理目錄。";}
                }
            }
        }catch(Exception e){
            state.Error=true;state.Note=e is IOException?e.Message:"無法完成傳輸，請檢查連線與檔案權限。";
        }finally{
            state.Busy=false;
            foreach(var v in windows)if(v.active==t&&!v.closing)v.ShowFiles();
        }
    }
 }
}
