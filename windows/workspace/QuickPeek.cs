using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Workstation {
 internal sealed class FilePick {
    internal int X,Y,Cols,Rows;
    internal bool Scrolled;
    internal string Name,Hint;
    internal static string Token(string line,int index){
        foreach(Match m in Regex.Matches(line,@"'([^']+)'|""([^""]+)""|[^\s│┃]+")){
            if(index<m.Index||index>=m.Index+m.Length)continue;
            string name=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Success?m.Groups[2].Value:m.Value;
            if(name.Length>4096||Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\\]")||name=="."||name=="..")break;
            return name;
        }
        return "";
    }
    static int Number(byte[] data,int offset){
        return (data[offset]<<24)|(data[offset+1]<<16)|(data[offset+2]<<8)|data[offset+3];
    }
    // Offer an editable path for common code references. Never send tool
    // names, line numbers or the selected text to an interactive shell.
    internal static string Suggest(string value){
        string s=value.Trim('\'','"','`');
        var tool=Regex.Match(s,@"^(?:Read|Edit|Write|Update)\(([^()]+)\)$");
        if(tool.Success)s=tool.Groups[1].Value;
        return Regex.Replace(s,@"(?::[0-9]+){1,2}$|#L[0-9]+(?:-L[0-9]+)?$","");
    }
    internal static FilePick Decode(byte[] bytes){
        if(bytes.Length<28)throw new InvalidDataException();
        int uriLength=Number(bytes,24);
        if(uriLength<0||uriLength>bytes.Length-28)throw new InvalidDataException();
        var hit=new FilePick{X=Number(bytes,4),Y=Number(bytes,8),Cols=Number(bytes,12),
            Rows=Number(bytes,16),Scrolled=Number(bytes,20)!=0};
        string row=Encoding.Unicode.GetString(bytes,28+uriLength,bytes.Length-28-uriLength).TrimEnd('\0');
        hit.Name=Token(row,Number(bytes,0)-1);
        Uri uri;
        var raw=Encoding.UTF8.GetString(bytes,28,uriLength);
        if(!hit.Scrolled&&raw.StartsWith("file://",StringComparison.OrdinalIgnoreCase)&&
           Uri.TryCreate(raw,UriKind.Absolute,out uri)&&uri.IsFile&&uri.Query==""&&uri.Fragment==""){
            var path=Uri.UnescapeDataString(uri.AbsolutePath);
            if(Absolute(path))hit.Hint=path;
        }
        return hit;
    }
    internal static bool Absolute(string s){
        return !String.IsNullOrEmpty(s)&&s.StartsWith("/")&&s.Length<=4096&&!Regex.IsMatch(s,@"[\p{Cc}\p{Cf}\\]");
    }
    // Coordinates refer to the visible window, never to PuTTY scrollback.
    internal string[] Directories(Site site,byte[] panes){
        if(Scrolled)return new string[0];
        string name=site.Launch==1?"workstation":site.Launch==4?"herdr":site.Launch==5?"codex":null;
        var result=new List<string>();
        foreach(var line in Encoding.UTF8.GetString(panes).Split('\n')){
            var f=line.TrimEnd('\r').Split(new[]{'|'},12);
            if(f.Length!=12||f[2]!="1"||!Absolute(f[11])||!Regex.IsMatch(f[0],@"^\$[0-9]+$")||
               !Regex.IsMatch(f[1],@"^[0-9]+$")||!Regex.IsMatch(f[3],@"^%[0-9]+$"))continue;
            if(!String.IsNullOrEmpty(site.Attach)?site.Attach!=f[0].Substring(1)+"."+f[1]:name!=null&&f[10]!=name)continue;
            int x,y,width,height,cols,rows;
            if(!Int32.TryParse(f[4],out x)||!Int32.TryParse(f[5],out y)||!Int32.TryParse(f[6],out width)||
               !Int32.TryParse(f[7],out height)||!Int32.TryParse(f[8],out cols)||!Int32.TryParse(f[9],out rows)||
               x<0||y<0||cols!=Cols||(Rows!=rows&&Rows!=rows+1)||X<x||X-x>=width||Y<y||Y-y>=height)continue;
            result.Add(f[11]);
        }
        return result.Distinct().ToArray();
    }
 }
 internal partial class Workspace {
    static TextBox ReadOnlyText(){
        return new TextBox{IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=14,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            Background=ColorOf("#0F141D"),Foreground=ColorOf("#D8E7F4"),Style=null,
            Padding=new Thickness(10),AcceptsReturn=true,BorderBrush=ColorOf("#304258")};
    }
    static string RemotePath(string dir,string name){
        if(name.StartsWith("/")||name=="")return name;
        if(name.StartsWith("~/"))return "./"+name.Substring(2);
        return dir.TrimEnd('/')+"/"+(name.StartsWith("./")?name.Substring(2):name);
    }
    async void PickedFile(Session t){
        if(locked||t!=active||!tabs.Contains(t))return;
        int epoch=t.Epoch;
        try{
            var hit=FilePick.Decode(await Query(t,epoch,15));
            if(hit.Name==""||!Live(t,epoch)||active!=t)return;
            string[] dirs=new string[0];
            if(!hit.Scrolled&&!hit.Name.StartsWith("/")&&!hit.Name.StartsWith("~/")){
                try{dirs=hit.Directories(t.Target,await Query(t,epoch,16));}
                catch(IOException){ /* tmux is optional */ }
            }
            if(!Live(t,epoch)||active!=t||!w.IsEnabled)return;
            bool attached=t.Target.Attach!=null||t.Target.Launch==1||t.Target.Launch==4||t.Target.Launch==5;
            if(!hit.Scrolled&&FilePick.Suggest(hit.Name)==hit.Name&&
               (hit.Name.StartsWith("/")||(attached&&dirs.Length==1))){
                var path=RemotePath(dirs.FirstOrDefault()??".",hit.Name);
                try{await OpenRemote(w,t,epoch,path);return;}
                catch(IOException){if(!Live(t,epoch)||active!=t)return;}
            }
            FilePrompt(w,t,hit.Name,dirs.Length==1?dirs[0]:hit.Hint,dirs);
        }catch(Exception ex){if(Live(t,epoch)&&active==t)Warn(ex.Message);}
    }
    void FilePrompt(Window owner,Session t,string name,string dir,string[] choices=null){
        int epoch=t.Epoch;
        if(!Live(t,epoch)||!owner.IsVisible)return;
        if(!FilePick.Absolute(dir))dir=null;
        if(name.Length>4096||Regex.IsMatch(name,@"[\p{Cc}\p{Cf}]"))name="";
        name=FilePick.Suggest(name);
        var d=Sheet("預覽遠端檔案",665,350);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page("預覽遠端檔案",t.Target.Endpoint+"    ·    "+(dir==null?"請確認目錄，相對路徑以 SFTP 登入目錄為準。":"請確認路徑，窗格可能已切換目錄。"));
        var path=Input(page,"遠端路徑",RemotePath(dir??t.Files.Directory,name),4096);
        if(choices!=null&&choices.Length>1){
            var choice=Choice(page,"可能的 tmux 目錄",choices,-1);
            choice.SelectionChanged+=delegate{if(choice.SelectedIndex>=0)path.Text=RemotePath((string)choice.SelectedItem,name);};
        }
        var note=Info("只讀取圖片或 64 KiB 以內的 UTF-8 文字。");page.Children.Add(note);root.Children.Add(Scroll(page));
        var open=Link("預覽",delegate{},true);open.IsDefault=true;
        open.Click+=async delegate{
            open.IsEnabled=false;note.Text="讀取中…";
            try{await OpenRemote(d,t,epoch,path.Text);if(d.IsVisible)d.Close();}
            catch(Exception ex){note.Text=ex.Message;open.IsEnabled=true;}
        };
        foot.Children.Add(Link("關閉",()=>d.Close()));foot.Children.Add(open);
        d.ContentRendered+=delegate{path.Focus();path.CaretIndex=path.Text.Length;};d.ShowDialog();
    }
    static string ReadText(Session t,RemoteEntry file,string path){
        const int limit=65536;
        if(file.Size>limit)throw new IOException("文字預覽上限為 64 KiB。");
        using(var reader=new Sftp.Reader(t.Engine,path)){
            byte[] buf=new byte[limit+1];int n=reader.Read(buf,buf.Length);
            if(n>limit||Array.IndexOf(buf,(byte)0,0,n)>=0)throw new IOException("檔案過大或包含二進位資料。");
            try{return CleanText(new UTF8Encoding(false,true).GetString(buf,0,n));}
            catch(DecoderFallbackException){throw new IOException("只支援 UTF-8 文字和 PNG、JPEG、BMP、GIF 圖片。");}
        }
    }
    async Task OpenRemote(Window owner,Session t,int epoch,string path){
        if(!Live(t,epoch)||t.Files.Busy)throw new IOException("請確認連線，待傳輸完成後重試。");
        int slash=path.LastIndexOf('/');
        string dir=slash<0?".":slash==0?"/":path.Substring(0,slash);
        string name=path.Substring(slash+1);
        path=Sftp.Join(dir,name);
        RemoteEntry file=null;BitmapSource image=null;string text=null;
        t.Files.Busy=true;
        var engine=t.Engine;
        try{
            await Task.Run(()=>{
                file=Sftp.Run(engine,Sftp.List,dir,null).FirstOrDefault(e=>e.Name==name);
                if(file==null||file.Folder||file.Special)throw new IOException("找不到可預覽的一般檔案，請確認路徑。");
                if(Viewable(file))image=FetchPreview(t,file,path);
                else text=ReadText(t,file,path);
            });
        }finally{t.Files.Busy=false;}
        if(!Live(t,epoch)||!owner.IsVisible||(owner==w&&t!=active))return;
        if(image!=null){ShowBitmap(owner,t,file,image);return;}
        var d=Sheet("文字預覽   ·   "+name,820,570);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var label=Info(t.Target.Endpoint+"    ·    "+path);DockPanel.SetDock(label,Dock.Top);root.Children.Add(label);
        var output=ReadOnlyText();output.Text=text;root.Children.Add(output);
        foot.Children.Add(Link("關閉",()=>d.Close(),true));d.ShowDialog();output.Clear();
    }
 }
}
