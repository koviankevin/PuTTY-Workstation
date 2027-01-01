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
namespace Workstation {
 internal partial class Workspace {

    static void LogTransfer(Session t,string message){
        t.Log.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"    "+message);
        if(t.Log.Count>100)t.Log.RemoveAt(t.Log.Count-1);
    }
    void TransferLog(Session t){
        var d=Sheet("傳輸紀錄",570,425);var box=Page("傳輸紀錄",t.Target.Endpoint+"   ·   本次連線最近 100 筆");
        var root=Body(d);
        if(t.Log.Count==0)box.Children.Add(Info("尚無紀錄。"));
        foreach(var item in t.Log)box.Children.Add(Info(item,"#DAE6F5"));
        root.Children.Add(Scroll(box));d.ShowDialog();
    }
    async void CreateRemoteFolder(){
        var t=active;if(t==null||t.Files.Busy)return;
        var d=Sheet("新增遠端資料夾",475,292);
        var page=Page("新增資料夾",t.Target.Endpoint+"   "+t.Files.Directory);
        var input=Input(page,"資料夾名稱","",255);
        var root=Body(d);var footer=Footer(root);
        footer.Children.Add(Link("取消",()=>d.Close()));
        footer.Children.Add(Link("建立",()=>d.DialogResult=true,true));
        root.Children.Add(page);d.ContentRendered+=delegate{input.Focus();};
        if(d.ShowDialog()!=true||t!=active||t.Files.Busy)return;
        string name=input.Text.Trim();
        await TreeOperation(t,true,delegate{
            var remote=Sftp.Join(t.Files.Directory,name);
            Sftp.Operation(t.Engine,Sftp.Mkdir,remote);return "已建立   "+remote;
        });
    }
    static volatile string[] excludes=new string[0];
    static string[] ParseExclusions(string input){
        var rules=(input??"").Split(',', '，','\n',';').Select(x=>x.Trim()).Where(x=>x!="").Distinct().ToArray();
        if(rules.Length>40||rules.Any(r=>r.Length>128||r=="."||r==".."||r=="*"||r.Contains("/")||r.Contains("\\")||
            r.Any(Char.IsControl)||r.Trim('*').Length==0||r.Trim('*').Contains("*")))
            throw new IOException("最多 40 個名稱。萬用字元 * 只能放在開頭或結尾。");
        return rules;
    }
    static bool Excluded(string name){
        foreach(var rule in excludes){
            if(rule==name)return true;
            if(rule.StartsWith("*")&&rule.EndsWith("*")){
                if(name.IndexOf(rule.Trim('*'),StringComparison.Ordinal)>=0)return true;
            }else if(rule.StartsWith("*")&&name.EndsWith(rule.TrimStart('*'),StringComparison.Ordinal)||
                     rule.EndsWith("*")&&name.StartsWith(rule.TrimEnd('*'),StringComparison.Ordinal))return true;
        }
        return false;
    }
    void ExclusionSettings(Window owner){
        var d=Sheet("傳輸排除規則",615,400);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page("傳輸排除規則","適用所有站台的資料夾上傳、下載與同步。直接選取的最外層項目仍會傳送。");
        var input=Input(page,"名稱區分大小寫，用逗號分隔。留空取消排除。",options.Excludes??"",2048);
        var note=Info("例如 .git, __pycache__, build, *.tmp。已排入佇列的項目維持原清單。");
        page.Children.Add(note);root.Children.Add(Scroll(page));
        foot.Children.Add(PeekAction("常用範例",()=>input.Text=".git, __pycache__, build, *.pyc"));
        foot.Children.Add(Link("取消",()=>d.Close()));
        foot.Children.Add(Link("儲存",delegate{
            try{
                if(ConnectedTabs().Any(t=>t.Files.Busy))throw new IOException("請等待目前的檔案操作完成。");
                var rules=ParseExclusions(input.Text);
                var next=Deserialize<DesktopOptions>(Serialize(options));next.Excludes=input.Text;
                Atomic(SettingsPath,Serialize(next));options=next;excludes=rules;d.Close();
            }catch(Exception ex){note.Text=ex.Message;}
        },true));d.ShowDialog();
    }
    static void BoundTree(Session t,int count,int depth){
        if(t.Files.Cancel)throw new OperationCanceledException();
        if(count>=QueueLimit||depth>50)throw new IOException("本次資料夾傳輸上限為 50,000 項、50 層。");
    }
    internal static RemoteEntry[] RemoteTree(Session t,RemoteEntry[] selected,FolderDragProgress progress=null){
        var all=new List<RemoteEntry>();var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in selected){
            // A terminal drag has an independently verified root. The browser
            // may be pinned to an entirely different directory.
            string dir=progress==null?t.Files.Directory:Sftp.Parent(file.Remote);
            RemoteBranch(t,all,unique,dir,"",file,0,progress);
        }
        return all.ToArray();
    }
    // Only change Windows descriptor names. SFTP always reads the exact
    // original path, including children of renamed folders.
    static string DragName(HashSet<string> seen,string relative,string name,bool folder){
        string display=Path.Combine(relative,name);
        if(seen.Add(display))return display;
        int dot=folder?-1:name.LastIndexOf('.');
        string stem=dot>0?name.Substring(0,dot):name,ext=dot>0?name.Substring(dot):"";
        for(int n=2;;n++){
            string leaf=stem+" ("+n+")"+ext;
            if(!RemoteDrag.ValidName(leaf))throw new IOException("同名項目改名後太長，請分批下載。");
            display=Path.Combine(relative,leaf);
            if(seen.Add(display))return display;
        }
    }
    static void RemoteBranch(Session t,List<RemoteEntry> all,HashSet<string> seen,string dir,string relative,RemoteEntry item,int depth,FolderDragProgress progress){
        if(depth>0&&Excluded(item.Name)){if(progress!=null)progress.Skipped++;return;}
        if(progress!=null){
            progress.Check();
            if(depth>0&&item.Special){progress.Skipped++;return;}
        }
        BoundTree(t,all.Count,depth);
        if(item.Special||!RemoteDrag.ValidName(item.Name)||(!item.Folder&&item.Size>Int64.MaxValue))
            throw new IOException("含連結、特殊檔或不適用的 Windows 檔名。");
        string path=Sftp.Join(dir,item.Name);
        string display=Path.Combine(relative,item.Name);
        if(progress!=null){
            string unique=DragName(seen,relative,item.Name,item.Folder);
            if(display!=unique)progress.Renamed++;
            display=unique;
        }else if(!seen.Add(display))throw new IOException("資料夾內有同名項目。");
        if(progress!=null&&display.Length>=260)throw new IOException("拖出路徑過長，請改由 SFTP 使用「下載」。");
        if(display.Length>=32767)throw new IOException("資料夾內有路徑過長的項目。");
        all.Add(new RemoteEntry{Name=Path.GetFileName(display),Remote=path,Relative=display,Folder=item.Folder,Size=item.Folder?0:item.Size});
        if(progress!=null)progress.Scanning(all.Count,display);
        if(item.Folder){
            foreach(var child in Sftp.Run(t.Engine,Sftp.List,path,null,null,-1,true))
                RemoteBranch(t,all,seen,path,display,child,depth+1,progress);
        }
    }
    // A terminal drop owns one tab's bridge and a fixed set of absolute
    // destinations. Never recompute those destinations from the SFTP panel.
    sealed class DropProgress {
        readonly Session tab;
        readonly int epoch;
        internal readonly System.Diagnostics.Process Engine;
        internal volatile int Percent=-1;
        internal int Skipped;
        internal decimal Bytes;
        internal DropProgress(Session t,int version){tab=t;epoch=version;Engine=t.Engine;}
        internal void Check(){
            if(locked||tab.Files.Cancel||tab.Retrying||tab.Epoch!=epoch||tab.Engine!=Engine)
                throw new OperationCanceledException();
        }
        internal void Report(int index,int count,string name,decimal sent,bool done){
            Check();
            Percent=Bytes==0?(index+(done?1:0))*100/count:(int)(sent*100/Bytes);
            if(index<count-1||!done)Percent=Math.Min(99,Percent);
            tab.Files.Progress=Percent+"%   ·   "+(index+1)+" / "+count+" 項   ·   "+
                (sent/1048576).ToString("0.##")+" / "+(Bytes/1048576).ToString("0.##")+" MiB   ·   "+name;
        }
    }
    static void LocalBranch(Session t,string path,string remote,List<RemoteEntry> all,int depth,DropProgress drop=null){
        if(drop!=null)drop.Check();
        if(depth>0&&Excluded(Path.GetFileName(path))){if(drop!=null)drop.Skipped++;return;}
        BoundTree(t,all.Count,depth);
        path=LocalIO(path);
        var attr=File.GetAttributes(path);
        if(drop!=null&&depth>0&&(attr&FileAttributes.ReparsePoint)!=0){drop.Skipped++;return;}
        if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("已停止，資料夾含有連結或重新分析點。");
        bool folder=(attr&FileAttributes.Directory)!=0;
        var item=new RemoteEntry{Name=Path.GetFileName(path),Relative=path,Remote=remote,Folder=folder};
        if(drop!=null){
            if(depth==0)CheckLocalPath(path);
            if(!folder){item.Size=(ulong)new FileInfo(path).Length;drop.Bytes+=item.Size;}
            t.Files.Progress="正在掃描   ·   "+(all.Count+1)+" 項   ·   "+item.Name;
        }
        all.Add(item);
        if(folder)foreach(var child in Directory.EnumerateFileSystemEntries(path))
            LocalBranch(t,child,Sftp.Join(remote,Path.GetFileName(child)),all,depth+1,drop);
    }
    async Task TreeOperation(Session t,bool upload,Func<string> operation){
        var state=t.Files;
        if(state.Busy||closing||!tabs.Contains(t))return;
        state.Busy=state.Transferring=true;state.Cancel=state.Error=false;
        state.Note=upload?"處理遠端目錄…":"下載資料夾…";ShowFiles();
        try{state.Note=await Task.Run(operation);}
        catch(OperationCanceledException){state.Note="已取消，已建立的項目會保留。";}
        catch(Exception e){state.Error=true;state.Note="已停止，已建立的項目會保留。"+e.Message;}
        if(upload){
            try{state.Entries=await Task.Run(()=>Sftp.Run(t.Engine,Sftp.List,state.Directory,null));state.Loaded=true;}
            catch(Exception){state.Note+=" 請重新整理。";}
        }
        LogTransfer(t,state.Note);FinishRequest(t);
    }
    static void TransferTree(Session t,IList<RemoteEntry> all,string destination,DropProgress drop=null,FolderDragProgress meter=null){
        decimal completed=0;
        for(int i=0;i<all.Count;i++){
            var item=all[i];
            if(meter!=null)meter.Check();
            if(t.Files.Cancel)throw new OperationCanceledException();
            string label="  "+(i+1)+" / "+all.Count+"  "+item.Name;
            if(drop==null)t.Files.Progress=label;
            else drop.Report(i,all.Count,item.Name,completed,false);
            Action<long,long> progress=(sent,total)=>{
                if(meter!=null){meter.Check();meter.Update(i,item,sent);}
                if(t.Files.Cancel)throw new OperationCanceledException();
                if(drop!=null){
                    if((ulong)total!=item.Size)throw new IOException("本機檔案大小已變更。");
                    drop.Report(i,all.Count,item.Name,completed+sent,false);
                }else t.Files.Progress=label+"\n"+(sent/1048576.0).ToString("0.##")+" MiB";
            };
            if(destination==null){
                var engine=drop==null?t.Engine:drop.Engine;
                if(drop!=null)CheckLocalPath(item.Relative);
                var attr=File.GetAttributes(item.Relative);
                if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("不跟隨連結。");
                if(item.Folder!=((attr&FileAttributes.Directory)!=0))throw new IOException("本機項目已變更。");
                if(drop!=null){
                    if(!item.Folder&&(ulong)new FileInfo(item.Relative).Length!=item.Size)
                        throw new IOException("本機檔案大小已變更。");
                    drop.Check();
                }
                if(item.Folder)Sftp.Operation(engine,Sftp.Mkdir,item.Remote);
                else Sftp.Run(engine,Sftp.Put,item.Remote,item.Relative,progress);
                if(drop!=null){
                    completed+=item.Size;
                    drop.Report(i,all.Count,item.Name,completed,true);
                }
            }else{
                string local=Path.GetFullPath(Path.Combine(destination,item.Relative));
                if(!local.StartsWith(destination.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)||
                    Directory.Exists(LocalIO(local))||File.Exists(LocalIO(local)))throw new IOException("本機已有同名項目或路徑不適用。");
                if(item.Folder)Directory.CreateDirectory(LocalIO(local));
                else Sftp.Run(t.Engine,Sftp.Get,item.Remote,local,progress,(long)item.Size);
            }
        }
    }
    static int SendTree(Session t,string[] paths,string[] targets,DropProgress drop=null){
        var plan=new List<RemoteEntry>();
        for(int i=0;i<paths.Length;i++)LocalBranch(t,paths[i],targets[i],plan,0,drop);
        TransferTree(t,plan,null,drop);
        return plan.Count;
    }
    async void UploadTree(Session t,string[] paths){
        await TreeOperation(t,true,delegate{
            return "已上傳 "+SendTree(t,paths,Destinations(t.Files.Directory,paths))+" 個項目";
        });
    }
    async void DownloadFolder(Session t,RemoteEntry folder){
        using(var dlg=new System.Windows.Forms.FolderBrowserDialog{Description="選擇存放 "+folder.Name+" 的父目錄"}){
            if(dlg.ShowDialog()!=System.Windows.Forms.DialogResult.OK||t!=active)return;
            string destination=Path.GetFullPath(dlg.SelectedPath);
            await TreeOperation(t,false,delegate{
                var files=RemoteTree(t,new[]{folder});
                TransferTree(t,files,destination);
                return "已下載 "+files.Length+" 個項目";
            });
        }
    }
 }
}
