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
    static void BoundTree(Session t,int count,int depth){
        if(t.Files.Cancel)throw new OperationCanceledException();
        if(count>=10000||depth>50)throw new IOException("本次資料夾傳輸上限為 10,000 項、50 層。");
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
    static void RemoteBranch(Session t,List<RemoteEntry> all,HashSet<string> seen,string dir,string relative,RemoteEntry item,int depth,FolderDragProgress progress){
        if(progress!=null){
            progress.Check();
            if(depth>0&&item.Special){progress.Skipped++;return;}
        }
        BoundTree(t,all.Count,depth);
        if(item.Special||!RemoteDrag.ValidName(item.Name)||(!item.Folder&&item.Size>Int64.MaxValue))
            throw new IOException("含連結、特殊檔或不適用的 Windows 檔名。");
        string path=Sftp.Join(dir,item.Name);
        string display=Path.Combine(relative,item.Name);
        if(progress!=null&&display.Length>=260)throw new IOException("拖出路徑過長，請改由 SFTP 使用「下載」。");
        if(display.Length>=32767||!seen.Add(display))throw new IOException("資料夾內有同名或路徑過長的項目。");
        all.Add(new RemoteEntry{Name=item.Name,Remote=path,Relative=display,Folder=item.Folder,Size=item.Folder?0:item.Size});
        if(item.Folder){
            if(progress!=null)progress.Scanning(all.Count,display);
            foreach(var child in Sftp.Run(t.Engine,Sftp.List,path,null,null,-1,true))
                RemoteBranch(t,all,seen,path,display,child,depth+1,progress);
        }
    }
    static void LocalBranch(Session t,string path,string remote,List<RemoteEntry> all,int depth){
        BoundTree(t,all.Count,depth);
        path=LocalIO(path);
        var attr=File.GetAttributes(path);
        if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("已停止，資料夾含有連結或重新分析點。");
        bool folder=(attr&FileAttributes.Directory)!=0;
        all.Add(new RemoteEntry{Name=Path.GetFileName(path),Relative=path,Remote=remote,Folder=folder});
        if(folder)foreach(var child in Directory.EnumerateFileSystemEntries(path))
            LocalBranch(t,child,Sftp.Join(remote,Path.GetFileName(child)),all,depth+1);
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
    static void TransferTree(Session t,IList<RemoteEntry> all,string destination){
        for(int i=0;i<all.Count;i++){
            var item=all[i];
            if(t.Files.Cancel)throw new OperationCanceledException();
            string label="  "+(i+1)+" / "+all.Count+"  "+item.Name;
            t.Files.Progress=label;
            Action<long,long> progress=(sent,total)=>{
                if(t.Files.Cancel)throw new OperationCanceledException();
                t.Files.Progress=label+"\n"+(sent/1048576.0).ToString("0.##")+" MiB";
            };
            if(destination==null){
                if((File.GetAttributes(item.Relative)&FileAttributes.ReparsePoint)!=0)throw new IOException("不跟隨連結。");
                if(item.Folder)Sftp.Operation(t.Engine,Sftp.Mkdir,item.Remote);
                else Sftp.Run(t.Engine,Sftp.Put,item.Remote,item.Relative,progress);
            }else{
                string local=Path.GetFullPath(Path.Combine(destination,item.Relative));
                if(!local.StartsWith(destination.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)||
                    Directory.Exists(LocalIO(local))||File.Exists(LocalIO(local)))throw new IOException("本機已有同名項目或路徑不適用。");
                if(item.Folder)Directory.CreateDirectory(LocalIO(local));
                else Sftp.Run(t.Engine,Sftp.Get,item.Remote,local,progress,(long)item.Size);
            }
        }
    }
    async void UploadTree(Session t,string[] paths){
        await TreeOperation(t,true,delegate{
            var plan=new List<RemoteEntry>();var targets=Destinations(t.Files.Directory,paths);
            for(int i=0;i<paths.Length;i++)LocalBranch(t,paths[i],targets[i],plan,0);
            TransferTree(t,plan,null);
            return "已上傳 "+plan.Count+" 個項目";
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
