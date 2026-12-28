using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Workstation {
 internal partial class Workspace {
    static Uri WebAddress(string value){
        if(String.IsNullOrEmpty(value)||value.Length>4096||Regex.IsMatch(value,@"[\p{Cc}\p{Cf}\s\\]"))return null;
        string token=value.TrimStart('(','[','<','\'','"').TrimEnd('>',',','.',';','\'','"');
        if(token.EndsWith(")")&&token.Count(c=>c==')')>token.Count(c=>c=='('))token=token.TrimEnd(')');
        if(token.EndsWith("]")&&!token.Contains("://["))token=token.TrimEnd(']');
        Uri uri;
        if(!Regex.IsMatch(token,@"\Ahttps?://",RegexOptions.IgnoreCase)||
           !Uri.TryCreate(token,UriKind.Absolute,out uri)||uri.UserInfo!=""||
           uri.Host==""||uri.Port<1||uri.Port>65535)return null;
        return uri;
    }
    async void Visit(Session t,Uri uri){
        if(uri==null||locked||t!=active||!tabs.Contains(t))return;
        int epoch=t.Epoch;
        try{
            if(uri.IsLoopback){
                if(uri.HostNameType==UriHostNameType.IPv6){
                    Warn("目前自動轉送只支援 IPv4 本機服務。");return;
                }
                var rule=t.Tunnels.FirstOrDefault(x=>!x.Reverse&&!x.Pending&&x.Dest==uri.Port&&x.Host=="127.0.0.1");
                int local=rule==null?LocalPort(uri.Port):rule.Source;
                var dest=new UriBuilder(uri){Host="127.0.0.1",Port=local}.Uri;
                if(!Ask((rule==null?"建立本機 SSH 轉送並開啟瀏覽器？":"使用現有的 SSH 轉送開啟瀏覽器？")+
                    "\n\n"+(local!=uri.Port?"使用替代本機埠 "+local+"\n":"")+t.Target.Endpoint+"    ·    遠端 127.0.0.1:"+uri.Port+"\n"+dest.AbsoluteUri))return;
                if(!Live(t,epoch)||active!=t)return;
                if(rule==null){
                    if(t.Files.Busy)throw new IOException("此分頁忙碌，請稍後重試。");
                    rule=new Tunnel(false,local.ToString(),"127.0.0.1",uri.Port.ToString());
                    t.Files.Busy=true;
                    int result;
                    try{result=await Task.Run(()=>rule.Apply(t,'+'));}
                    finally{t.Files.Busy=false;}
                    if(!Live(t,epoch))return;
                    if(result!=1)throw new IOException("未能建立轉送，請檢查本機連接埠。");
                    t.Tunnels.Add(rule);
                }
                uri=dest;
            }else if(!Ask("用預設瀏覽器開啟下列網址？\n\n"+uri.AbsoluteUri))return;
            if(Live(t,epoch)&&active==t)
                using(var browser=Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true})){}
        }catch(Exception ex){Warn("無法開啟連結。"+ex.Message);}
    }
    static string InsertPaths(string[] targets){
        if(targets.Length==0||targets.Any(x=>!FilePick.Absolute(x)))throw new IOException("請指定絕對路徑。");
        var text=String.Join(" ",targets.Select(p=>Regex.IsMatch(p,@"\A[/a-zA-Z0-9_.-]+\z")?
            p:"'"+p.Replace("'","'\\''")+"'"));
        if(Encoding.UTF8.GetByteCount(text)>8192)throw new IOException("路徑過長，請分批上傳。");
        return text;
    }
    static string[] DropTargets(string dir,string[] paths){
        if(!FilePick.Absolute(dir)||dir.Split('/').Any(x=>x==".."||x=="."))
            throw new IOException("請輸入遠端絕對目錄。");
        if(paths.Length==0||paths.Length>32||paths.Any(p=>!Regex.IsMatch(p,@"\A[A-Za-z]:\\")||Regex.IsMatch(p,@"[\p{Cc}\p{Cf}]")))
            throw new IOException("請拖入 1 至 32 個本機一般檔案。");
        var names=Destinations(dir,paths);
        if(paths.Any(p=>!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))
            throw new IOException("終端只接受一般檔案。資料夾請用 SFTP 檔案總管。");
        return names;
    }
    async Task DropTransfer(Session t,int epoch,string[] paths,string[] targets,bool insert,PaneLocation expected=null){
        if(!Live(t,epoch)||t!=active||t.Files.Busy)throw new IOException("請先確認目前分頁和連線。");
        await VerifyPane(t,epoch,expected);
        if(!Live(t,epoch)||t!=active||t.Files.Busy||t.Files.Cancel||expected!=null&&!expected.Matches(t.Pane.Current))throw new OperationCanceledException();
        string text=insert?InsertPaths(targets):null;
        var f=t.Files;f.Busy=f.Transferring=true;f.Cancel=false;
        try{
            for(int i=0;i<paths.Length;i++){
                if(!Live(t,epoch)||f.Cancel)throw new OperationCanceledException();
                var local=paths[i];var remote=targets[i];
                await Task.Run(()=>Sftp.Run(t.Engine,Sftp.Put,remote,local,delegate(long sent,long total){
                    if(f.Cancel)throw new OperationCanceledException();
                    f.Progress=Path.GetFileName(local)+"    "+(sent/1048576.0).ToString("0.##")+" MiB";
                }));
            }
            if(insert){
                if(expected!=null){
                    try{
                        var current=PaneLocation.Decode(await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Pane)));
                        if(!expected.Matches(current))throw new IOException();
                    }catch(Exception){throw new IOException("已上傳，無法確認原窗格，未填入路徑。");}
                }
                if(!Live(t,epoch)||t!=active||f.Cancel)throw new IOException("已上傳，分頁或連線已變更，未填入路徑。");
                await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.Paste,".",text));
            }
            f.Loaded=false;
            LogTransfer(t,"終端上傳   ·   "+paths.Length+" 個檔案");
        }finally{FinishRequest(t);}
    }
    void DropPrompt(Session t,int epoch,string[] paths){
        var d=Sheet("拖入終端",625,465);var root=Body(d);var foot=Footer(root);
        var page=Page("上傳到終端",Tag(t.Target)+"    ·    "+t.Target.Endpoint);
        var where=Input(page,"遠端目錄",FilePick.Absolute(t.Files.Directory)?t.Files.Directory:t.Target.ImageDir,4096);
        var expected=t.Target.PaneMode==1?t.Pane.Current:null;
        var paste=Flag(page,"傳輸成功後填入此分頁，不按 Enter",expected==null);
        var note=Info("使用 SFTP 建立新檔，不覆寫。請確認目標窗格，傳輸期間請勿切換遠端程式。");
        page.Children.Add(note);
        page.Children.Add(Info(String.Join("\n",paths)));
        root.Children.Add(Scroll(page));
        bool busy=false;
        var start=Link("確認上傳",delegate{},true);var cancel=Link("取消",()=>{if(busy)t.Files.Cancel=true;else d.Close();});
        foot.Children.Add(cancel);foot.Children.Add(start);
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(busy){t.Files.Cancel=true;e.Cancel=!locked;}
        };
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        timer.Tick+=delegate{if(busy)note.Text=t.Files.Cancel?"正在取消…":"上傳中…  "+t.Files.Progress;};
        d.Closed+=delegate{timer.Stop();};
        start.Click+=async delegate{
            if(busy||!Live(t,epoch))return;
            busy=true;where.IsEnabled=start.IsEnabled=paste.IsEnabled=false;timer.Start();
            try{
                var targets=DropTargets(where.Text,paths);
                await DropTransfer(t,epoch,paths,targets,paste.IsChecked==true,expected);
                busy=false;d.Close();
            }catch(Exception ex){
                note.Text="未完成。遠端可能已有部分檔案。"+ex.Message;
            }finally{busy=false;timer.Stop();where.IsEnabled=start.IsEnabled=paste.IsEnabled=true;}
        };
        d.ShowDialog();
    }
    void Floating(Session t,int epoch,string value){
        if(!t.Target.SelectionMenu||String.IsNullOrWhiteSpace(value))return;
        var menu=new ContextMenu();
        Func<bool> valid=()=>active==t&&Live(t,epoch);
        Menu(menu,"複製",delegate{if(valid())try{Clipboard.SetText(value);}catch(Exception){Warn("剪貼簿忙碌中。");}});
        Menu(menu,"另存文字…",()=>{if(valid())SaveText(w,"selection.txt",value);});
        string line=value.Trim();
        if(line.Length<=256&&!line.Contains("\n"))Menu(menu,"搜尋終端",()=>{if(valid())SearchOutput(t,line);});
        var uri=WebAddress(line);
        if(uri!=null)Menu(menu,"開啟網址…",()=>{if(valid())Visit(t,uri);});
        else if(line.Length<=4096&&!Regex.IsMatch(line,@"[\p{Cc}\p{Cf}]"))
            Menu(menu,"預覽檔案…",()=>{if(valid())PromptCurrent(t,line);});
        if(popup!=null)popup.IsOpen=false;
        popup=menu;menu.Placement=PlacementMode.MousePoint;
        menu.Closed+=delegate{if(popup==menu)popup=null;};menu.IsOpen=true;
    }
    async void SmartAction(Session t,int kind){
        int epoch=t.Epoch;
        if(locked||!w.IsEnabled||!Live(t,epoch))return;
        try{
            if(kind==9&&t!=active&&!Select(t))return;
            if(active!=t)return;
            // A timer read must not consume an incoming click or terminal drop.
            if(t.Pane.Pending!=null){
                await t.Pane.Pending;
                if(!Live(t,epoch)||active!=t||!w.IsEnabled)return;
            }
            if(t.Files.Busy){if(kind==9)Warn("正在傳輸或查詢，請稍後再拖入檔案。");return;}
            t.Files.Busy=true;
            byte[] bytes;
            try{bytes=await Task.Run(()=>Sftp.Operation(t.Engine,15,".",((char)kind).ToString()));}
            finally{t.Files.Busy=false;}
            if(!Live(t,epoch)||t!=active||!w.IsEnabled)return;
            if(kind==9){
                string[] paths=Encoding.Unicode.GetString(bytes).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
                DropTargets("/tmp",paths);if(await PreparePane(t))DropPrompt(t,epoch,paths);
            }else if(kind==10)Floating(t,epoch,Encoding.Unicode.GetString(bytes).TrimEnd('\0'));
            else{
                var hit=FilePick.Decode(bytes);
                if(kind==11){
                    if(!t.Target.Hover||hit.Scrolled||!ControlHeld())return;
                    if(!await PreparePane(t,true))return;
                    if(t.Target.PaneMode!=0)hit.Hint=ProjectRoot(t);
                    await HoverFile(t,epoch,hit);return;
                }
                var uri=WebAddress(hit.Name);
                if(uri!=null)Visit(t,uri);
                else if(kind==7&&await PreparePane(t)){
                    if(t.Target.PaneMode!=0)hit.Hint=ProjectRoot(t);
                    if(!SmartToken(t,hit))PickedFile(t,hit);
                }
            }
        }catch(Exception e){if(Live(t,epoch)&&t==active&&kind!=10&&kind!=11)Warn(e.Message);}
    }
 }
}
