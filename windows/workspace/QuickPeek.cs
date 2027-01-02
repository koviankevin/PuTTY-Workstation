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
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Workstation {
 internal sealed class FilePick {
    internal int X,Y,Cols,Rows;
    internal bool Scrolled;
    internal string Name,Hint,PaneDirectory;
    internal static string Token(string line,int index){
        int start,length;
        return Token(line,index,out start,out length);
    }
    internal static string Token(string line,int index,out int start,out int length){
        start=length=0;
        foreach(Match m in Regex.Matches(line,@"'([^']+)'|""([^""]+)""|[^\s│┃║]+")){
            if(index<m.Index||index>=m.Index+m.Length)continue;
            string name=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Success?m.Groups[2].Value:m.Value;
            if(name.Length>4096||Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\\]")||name=="."||name=="..")break;
            start=m.Index;length=m.Length;
            return name;
        }
        return "";
    }
    internal static int Number(byte[] data,int offset){
        return (data[offset]<<24)|(data[offset+1]<<16)|(data[offset+2]<<8)|data[offset+3];
    }
    // Offer an editable path for common code references. Never send tool
    // names, line numbers or the selected text to an interactive shell.
    internal static int Line(string value){
        var m=Regex.Match(value.Trim('\'','"','`'),@"(?::|#L)([0-9]{1,9})(?::[0-9]+|-L[0-9]+)?[:,)]?$");
        return m.Success?Int32.Parse(m.Groups[1].Value):0;
    }
    internal static string Suggest(string value){
        string s=value.Trim('\'','"','`');
        var tool=Regex.Match(s,@"^(?:Read|Edit|Write|Update)\(([^()]+)\)$");
        if(tool.Success)s=tool.Groups[1].Value;
        return Regex.Replace(s,@"(?:(?::[0-9]+){1,2}|#L[0-9]+(?:-L[0-9]+)?)[:,)]?$","");
    }
    internal static FilePick Decode(byte[] bytes){
        if(bytes.Length<28)throw new InvalidDataException();
        int uriLength=Number(bytes,24);
        if(uriLength<0||uriLength>bytes.Length-28)throw new InvalidDataException();
        var hit=new FilePick{X=Number(bytes,4),Y=Number(bytes,8),Cols=Number(bytes,12),
            Rows=Number(bytes,16),Scrolled=Number(bytes,20)!=0};
        string row=Encoding.Unicode.GetString(bytes,28+uriLength,bytes.Length-28-uriLength).TrimEnd('\0');
        int index=Number(bytes,0)-1;
        hit.Name=Reference(row,index);
        Uri uri;
        var raw=Encoding.UTF8.GetString(bytes,28,uriLength);
        if(!hit.Scrolled&&raw.StartsWith("file://",StringComparison.OrdinalIgnoreCase)&&
           Uri.TryCreate(raw,UriKind.Absolute,out uri)&&uri.IsFile&&uri.Query==""&&uri.Fragment==""){
            var path=Uri.UnescapeDataString(uri.AbsolutePath);
            if(Absolute(path))hit.Hint=path;
        }
        return hit;
    }
    internal static string Reference(string row,int index){
        foreach(Match trace in Regex.Matches(row,@"File ""([^""\\\p{Cc}\p{Cf}]{1,4096})"", line ([0-9]{1,9})")){
            if(index>=trace.Index&&index<trace.Index+trace.Length)
                return trace.Groups[1].Value+":"+trace.Groups[2].Value;
        }
        return Token(row,index);
    }
    internal static bool Absolute(string s){
        return !String.IsNullOrEmpty(s)&&s.StartsWith("/")&&s.Length<=4096&&!Regex.IsMatch(s,@"[\p{Cc}\p{Cf}\\]");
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
    // An explicit click may resolve a missing OSC 7 hint once. Never change
    // SFTP, write to the PTY or start a polling loop from a preview.
    static async Task<string> PreviewRoot(Session t,int epoch,string name,string hint,bool automatic=false){
        if(!automatic&&t.Target.PaneMode!=0)return ProjectRoot(t);
        if(name.StartsWith("/")||name.StartsWith("~/"))return null;
        if(t.Target.Follow&&FilePick.Absolute(hint))return hint;
        return await TerminalDirectory(t,epoch);
    }
    async void PickedFile(Session t,FilePick hit,bool automatic=false){
        if(locked||t!=active||!tabs.Contains(t))return;
        int epoch=t.Epoch;
        try{
            if(hit.Name==""||!Live(t,epoch)||active!=t)return;
            if(!w.IsEnabled)return;
            int line=FilePick.Line(hit.Name);string clean=FilePick.Suggest(hit.Name);
            if(automatic&&(hit.Scrolled||clean==""||clean=="~"||clean.Contains("://")||t.RemotePriority))return;
            int revision=t.DirectoryRevision;
            string dir=hit.Scrolled?null:hit.PaneDirectory??await PreviewRoot(t,epoch,clean,hit.Hint,automatic);
            if(!Live(t,epoch)||active!=t||!w.IsEnabled||t.DirectoryRevision!=revision)return;
            if(automatic&&t.RemotePriority)return;
            string tried=null;
            if(!hit.Scrolled&&(clean==hit.Name||line>0)&&(clean.StartsWith("/")||(automatic&&clean.StartsWith("~/"))||
               (FilePick.Absolute(dir)&&!clean.StartsWith("~/")))){
                var path=tried=RemotePath(dir,clean);
                try{await OpenRemote(w,t,epoch,path,line);return;}
                catch(IOException){if(!Live(t,epoch)||active!=t)return;}
            }
            if((line>0||clean==hit.Name)&&await MappedPreview(t,epoch,clean,line,tried,dir))return;
            if(!automatic||line>0)FilePrompt(w,t,hit.Name,dir);
        }catch(Exception ex){if(!automatic&&Live(t,epoch)&&active==t)Warn(ex.Message);}
    }
    void FilePrompt(Window owner,Session t,string name,string dir,bool unresolvedPane=false){
        int epoch=t.Epoch;
        if(!Live(t,epoch)||!owner.IsVisible)return;
        if(!FilePick.Absolute(dir))dir=null;
        if(name.Length>4096||Regex.IsMatch(name,@"[\p{Cc}\p{Cf}]"))name="";
        int line=FilePick.Line(name);name=FilePick.Suggest(name);
        var d=Sheet("預覽遠端檔案",665,306);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        bool unknown=unresolvedPane||(dir==null&&name!=""&&!name.StartsWith("/")&&!name.StartsWith("~/")&&t.Target.PaneMode==0);
        var page=new StackPanel();
        page.Children.Add(Info(t.Target.Endpoint+"    ·    "+(unresolvedPane?
            "無法核對窗格或完整檔名，請確認並輸入絕對路徑。":unknown?
            "無法確認終端目錄，請輸入完整路徑。":"請確認要預覽的路徑。")));
        var path=Input(page,"遠端路徑",unknown?name:name==""&&dir!=null?dir.TrimEnd('/')+"/":RemotePath(dir??t.Files.Directory,name),4096);
        var note=Info(line>0?"定位至第 "+line+" 行，最多掃描檔案開頭 8 MiB。":"支援資料夾、圖片、PDF、TFLite、CSV、Markdown 與 UTF-8 文字。");page.Children.Add(note);root.Children.Add(Scroll(page));
        var open=Link("預覽",delegate{},true);open.IsDefault=true;
        open.Click+=async delegate{
            if(unknown&&!FilePick.Absolute(path.Text)){note.Text="請輸入以 / 開頭的完整遠端路徑，或從 SFTP 選取檔案。";path.Focus();return;}
            open.IsEnabled=false;note.Text="讀取中…";
            try{await OpenRemote(d,t,epoch,path.Text,line);if(d.IsVisible)d.Close();}
            catch(Exception ex){note.Text=ex.Message;open.IsEnabled=true;}
        };
        foot.Children.Add(Link("關閉",()=>d.Close()));foot.Children.Add(open);
        d.ContentRendered+=delegate{path.Focus();path.CaretIndex=path.Text.Length;};d.ShowDialog();
    }
    static bool Previewable(RemoteEntry file){return file!=null&&!file.Special;}
    async void PreviewEntry(Session t,RemoteEntry entry){
        if(!Previewable(entry)||t!=active||locked||t.Files.Busy)return;
        if(Viewable(entry)){PreviewFile(t,entry);return;}
        int epoch=t.Epoch;
        try{await OpenRemote(w,t,epoch,Sftp.Join(t.Files.Directory,entry.Name));}
        catch(Exception ex){if(Live(t,epoch)&&t==active)Warn(ex.Message);}
    }
    async Task OpenRemote(Window owner,Session t,int epoch,string path,int line=0,PreviewPlan restore=null){
        if(!Live(t,epoch)||t.Files.Busy)throw new IOException("請確認連線，待傳輸完成後重試。");
        if(String.IsNullOrWhiteSpace(path)||path.Contains("\\"))throw new IOException("請輸入有效的遠端路徑。");
        path=path.TrimEnd('/');if(path.Length==0)path="/";
        int slash=path.LastIndexOf('/');
        string dir=slash<0?".":slash==0?"/":path.Substring(0,slash);
        string name=path.Substring(slash+1);
        bool root=path=="/"||path==".";
        if(!root)path=Sftp.Join(dir,name);
        string special=null;RemoteEntry file=null;BitmapSource image=null;TextSlice text=null;byte[] pdf=null,model=null;
        List<RemoteEntry> folder=null;
        t.Files.Busy=true;
        try{
            await Task.Run(()=>{
                file=root?new RemoteEntry{Name=path,Folder=true}:FindRemote(t,dir,name);
                if(restore!=null&&(file.Folder||file.Special))throw new IOException("原檔已變更類型。");
                if(file.Folder)folder=Sftp.Run(t.Engine,Sftp.List,path,null);
                else if(Viewable(file))image=FetchPreview(t,file,path);
                else if(name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase))pdf=ReadPdf(t,file,path);
                else if(Regex.IsMatch(name,@"(?i)\.(zip|tar|tgz|gz)$")){
                    if(file.Size>16UL*1024*1024)throw new IOException("壓縮目錄預覽上限為 16 MiB。仍可下載原檔。");
                    special=ArchiveList(name,PeekBytes(t,path,file.Size,16777216));
                }else if(name.EndsWith(".tflite",StringComparison.OrdinalIgnoreCase)){
                    var header=PeekBytes(t,path,file.Size,65536);
                    if(TfliteHeader(header,file.Size))model=header;else special=HexDump(header);
                }else if(Regex.IsMatch(name,@"(?i)\.(bin|dat|o|so|exe|dll|elf|raw)$"))
                    special=HexDump(PeekBytes(t,path,file.Size,65536));
                else try{text=restore!=null?ReadSaved(t,path,file.Size,restore):line>0?TextSlice.Locate(t,path,file.Size,line):TextSlice.Read(t,path,file.Size,StartsAtTail(name,file.Size)?Slice.Tail:Slice.First,0);}
                catch(IOException ex){
                    if(!ex.Message.Contains("UTF-8")&&!ex.Message.Contains("二進位"))throw;
                    special=HexDump(PeekBytes(t,path,file.Size,65536));
                }
            });
        }finally{t.Files.Busy=false;}
        if(!Live(t,epoch)||!owner.IsVisible||(owner==w&&t!=active&&restore==null))return;
        if(folder!=null){ShowFolder(owner,t,epoch,path,folder);return;}
        Task displayed;
        if(model!=null)displayed=ShowModel(owner,t,epoch,path,file,model);
        else if(special!=null)displayed=ShowHex(owner,t,path,name,special);
        else if(image!=null)displayed=ShowBitmap(owner,t,file,image,dir);
        else if(pdf!=null)displayed=ShowPdf(owner,t,epoch,path,name,pdf,restore);
        else displayed=ShowText(owner,t,epoch,path,dir,name,text,restore);
        if(restore==null)await displayed;
    }
    void ShowFolder(Window owner,Session t,int epoch,string path,List<RemoteEntry> files){
        var d=Sheet("資料夾預覽   ·   "+path,740,540);d.Owner=owner;
        WrapPanel bar;var root=PreviewBody(d,t,path,"資料夾",out bar);
        var list=new ListBox{Background=ColorOf("#0F141D"),Foreground=ColorOf("#DFE8F4"),
            BorderBrush=ColorOf("#28394E"),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        list.ItemContainerStyle=PreviewItemStyle();
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        root.Children.Add(list);
        var filter=new TextBox{Width=178,Height=32,MaxLength=256,ToolTip="篩選檔名   Ctrl+F",Margin=new Thickness(0,0,8,0)};
        var status=Label("","#A1B9D1",13);status.Margin=new Thickness(4,0,8,0);
        var open=PeekAction("開啟",delegate{});
        bar.Children.Add(PeekAction("篩選",()=>{filter.Focus();filter.SelectAll();}));bar.Children.Add(filter);
        bar.Children.Add(open);bar.Children.Add(PeekAction("關閉",()=>d.Close()));bar.Children.Add(status);
        Action refresh=delegate{
            list.Items.Clear();
            foreach(var item in files.Where(x=>x.Name.IndexOf(filter.Text,StringComparison.OrdinalIgnoreCase)>=0)){
                var row=new DockPanel{Margin=new Thickness(8,5,10,5)};
                var symbol=Icon(item.Folder?"\uE8B7":"\uE8A5",item.Folder?"#EFC288":"#8AC9E8",15);
                symbol.Margin=new Thickness(0,0,12,0);row.Children.Add(symbol);
                var size=Label(item.Special?"特殊檔案":item.Folder?"資料夾":item.DisplaySize,"#91B0C9",12);
                DockPanel.SetDock(size,Dock.Right);row.Children.Add(size);
                row.Children.Add(Label(item.Name,"#E3EEF8",14));
                list.Items.Add(new ListBoxItem{Tag=item,Content=row,ToolTip=item.Name,IsEnabled=!item.Special});
            }
            status.Text=list.Items.Count+" 項";
            list.SelectedItem=list.Items.Cast<ListBoxItem>().FirstOrDefault(x=>x.IsEnabled);
            open.IsEnabled=list.SelectedItem!=null;
        };
        Action browse=async delegate{
            var item=list.SelectedItem as ListBoxItem;
            if(item==null||!item.IsEnabled||!list.IsEnabled||!Live(t,epoch))return;
            var e=(RemoteEntry)item.Tag;
            status.Text="讀取中…";list.IsEnabled=open.IsEnabled=filter.IsEnabled=false;
            try{await OpenRemote(d,t,epoch,Sftp.Join(path,e.Name));status.Text=list.Items.Count+" 項";}
            catch(Exception ex){status.Text=ex.Message;}
            finally{list.IsEnabled=open.IsEnabled=filter.IsEnabled=true;if(d.IsVisible)list.Focus();}
        };
        open.Click+=delegate{browse();};
        filter.TextChanged+=delegate{refresh();};
        list.MouseDoubleClick+=delegate(object s,MouseButtonEventArgs e){
            var row=ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row!=null&&row.IsSelected)browse();
        };
        d.PreviewKeyDown+=delegate(object s,KeyEventArgs e){
            if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){filter.Focus();filter.SelectAll();e.Handled=true;}
            if(e.Key==Key.Enter||(e.Key==Key.Space&&list.IsKeyboardFocusWithin)){e.Handled=true;browse();}
        };
        refresh();d.ContentRendered+=delegate{list.Focus();};d.ShowDialog();
    }
 }
}
