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

    internal sealed partial class FileTask {
        internal Session From,To;
        internal string Source,Dest,Part=".pw-"+Guid.NewGuid().ToString("N")+".part",Digest;
        internal string ReplaceDigest,CollectionKey;
        internal volatile bool Pause;
        internal volatile string Progress="等待中";
        internal bool Running,Done,Failed,NewFolder;
        internal FileTask Parent;
        internal int FromEpoch,ToEpoch;
        internal Session[] Hosts{get{return new[]{From,To}.Where(x=>x!=null).Distinct().ToArray();}}
        internal string Route(bool full){
            return (From==null?"本機":Tag(From.Target))+"   "+(From==null&&!full?Path.GetFileName(Source):Source)+
                "   →   "+(To==null?"本機":Tag(To.Target))+"   "+(To==null&&!full?Path.GetFileName(Dest):Dest);
        }
        internal string Caption{get{return Route(false);}}
        internal void Check(){
            if(Pause||locked||Hosts.Any(x=>x.Files.Cancel))throw new OperationCanceledException();
            if(!SameLogin||Hosts.Any(x=>x.Retrying))throw new RetryTransfer("連線已變更，等待重新登入。");
        }
        internal static StudioRow Inspect(Session t,params string[] args){
            var response=ReadReport<StudioRow>(Sftp.Operation(t.Engine,Sftp.Studio,".",EncodeArgs(args)));
            if(response!=null&&(response.error=="exists"||response.error=="conflict"))
                throw new InvalidDataException(response.error=="exists"?"目的檔已存在，不會覆寫。":"檔案已變更，請重新核對。");
            if(response==null||response.version!=1||response.error!=null)throw new InvalidDataException("驗證失敗，請檢查檔案、權限和遠端 Python 3。");
            return response;
        }
        static string Hex(byte[] hash){return BitConverter.ToString(hash).Replace("-","").ToLowerInvariant();}
        internal static string Hash(Stream s){using(var h=SHA256.Create()){s.Position=0;return Hex(h.ComputeHash(s));}}
        internal void Copy(){
            Check();
            if(Parent!=null&&!Parent.Done)throw new IOException("上層資料夾尚未建立。");
            if(From==null)CheckLocalPath(Source);
            if(To==null)CheckLocalPath(Dest);
            if(NewFolder){
                if(To!=null)Sftp.Operation(To.Engine,Sftp.Mkdir,Dest);
                else{
                    if(Directory.Exists(LocalIO(Dest))||File.Exists(LocalIO(Dest)))throw new IOException("資料夾已存在。");
                    Directory.CreateDirectory(LocalIO(Dest));CheckLocalPath(Dest);
                }
                return;
            }
            Progress="核對來源 SHA-256";
            using(var local=From==null?new FileStream(LocalIO(Source),FileMode.Open,FileAccess.Read,FileShare.Read):null){
                var info=From==null?new StudioRow{stamp=local.Length,key=Hash(local)}:Inspect(From,"stage",Source);
                if(!ValidDigest(info.key)||info.stamp<0||(Digest!=null&&info.key!=Digest)||
                   (ExpectedSize>=0&&ExpectedSize!=info.stamp)||(From!=null&&!ValidDigest(info.detail)))
                    throw new InvalidDataException("來源已變更，請重新排程。");
                Digest=info.key;long total=ExpectedSize=info.stamp;
                string tmp=To==null?LocalIO(Path.Combine(Path.GetDirectoryName(Dest),Part)):null;
                if(To==null&&(File.Exists(LocalIO(Dest))||Directory.Exists(LocalIO(Dest))||Dest.IndexOf(':',2)>=0||
                    (File.Exists(tmp)&&(File.GetAttributes(tmp)&FileAttributes.ReparsePoint)!=0)))throw new IOException("目的檔已存在或無效。");
                var stage=To==null?null:ReplaceDigest==null?Inspect(To,"stage",Dest,Part):Inspect(To,"stage",Dest,Part,"","",ReplaceDigest);
                Check();
                if(Queued&&Group!=null)Group.Checkpoint(this,total);
                else if(Queued&&Lease==null){
                    Lease=Receipt.Save(this,total);
                    Receipt.Release(Waiting,true);Waiting=null;
                }
                using(var output=To==null?new FileStream(tmp,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None):null)
                using(var input=From==null?null:new Sftp.Reader(From.Engine,Source)){
                    long offset=output!=null?output.Length:stage.stamp;
                    if(offset<0||offset>total)throw new InvalidDataException("暫存檔長度不符。");
                    if(offset==0&&total>0&&stage!=null&&stage.key!=null){
                        Inspect(To,"discard",Dest,Part,stage.detail);
                    }
                    if(local!=null)local.Position=0;
                    Check();
                    if(offset>0){
                        Progress="核對已傳內容";
                        string prefix=output==null?stage.key:Hash(output);
                        if(input!=null){
                            var remote=Inspect(From,"prefix",Source,"",info.detail,offset.ToString());
                            if(remote.stamp!=offset||!ValidDigest(prefix)||remote.key!=prefix||remote.detail!=info.detail)
                                throw new InvalidDataException("暫存檔與來源不同，已停止續傳。");
                            input.Seek(offset);
                        }else using(var h=SHA256.Create()){
                            var block=new byte[Sftp.Frame];long left=offset;
                            while(left>0){
                                Check();
                                int count=(int)Math.Min(left,block.Length);
                                int n=local.Read(block,0,count);
                                if(n<=0)throw new EndOfStreamException();
                                h.TransformBlock(block,0,n,block,0);left-=n;
                            }
                            h.TransformFinalBlock(block,0,0);
                            if(prefix!=Hex(h.Hash))throw new InvalidDataException("暫存檔與來源不同，已停止續傳。");
                        }
                    }
                    ResumedAt=offset;
                    long sent=offset;var buffer=new byte[Sftp.Frame];
                    Func<byte[],int,int> next=(bytes,skip)=>{
                        Check();
                        int count=(int)Math.Min(bytes.Length-skip,total-sent);
                        if(count==0)return 0;
                        int n=local==null?input.Read(buffer,count):local.Read(buffer,0,count);
                        if(n<=0)throw new EndOfStreamException();
                        Buffer.BlockCopy(buffer,0,bytes,skip,n);
                        sent+=n;Progress=(sent/1048576.0).ToString("0.0")+" MiB   ·   "+(sent*100.0/total).ToString("0")+"%";
                        return n;
                    };
                    if(output!=null){
                        int n;output.Position=offset;
                        while((n=next(buffer,0))>0)output.Write(buffer,0,n);
                        output.Flush(true);
                    }else if(From==To){
                        do{
                            if(sent==total&&stage.key!=null)break;
                            Check();
                            var chunk=Inspect(From,"copychunk",Source,Dest,Part,info.detail,sent.ToString());
                            if(chunk.detail!=info.detail||chunk.stamp!=sent+Math.Min(8388608L,total-sent))
                                throw new InvalidDataException("遠端複製進度不符。");
                            sent=chunk.stamp;Progress="遠端複製   ·   "+(sent*100.0/Math.Max(1,total)).ToString("0")+"%";
                        }while(sent<total);
                    }else if(offset<total||stage.key==null){
                        var remote=Sftp.Join(Sftp.Parent(Dest),Part);
                        Sftp.ResumeWrite(To.Engine,remote,offset,next);
                    }
                    Check();Progress="驗證 SHA-256";
                    if(input!=null){
                        input.Dispose();
                        var current=Inspect(From,"unchanged",Source,"",info.detail,total.ToString());
                        if(current.detail!=info.detail||current.stamp!=total)throw new InvalidDataException("傳輸期間來源已變更。");
                    }
                    if(output!=null){
                        if(output.Length!=total||Hash(output)!=Digest)throw new InvalidDataException("下載校驗失敗。");
                    }else{
                        var final=ReplaceDigest==null?Inspect(To,"stage",Dest,Part):Inspect(To,"stage",Dest,Part,"","",ReplaceDigest);
                        if(final.key!=Digest||final.stamp!=total||!ValidDigest(final.detail))throw new InvalidDataException("上傳校驗失敗。");
                        Check();
                        var published=ReplaceDigest==null?Inspect(To,"publish",Dest,Part,final.detail,total.ToString()):
                            Inspect(To,"publish",Dest,Part,final.detail,total.ToString(),ReplaceDigest);
                        if(published.text!="saved")throw new IOException("未確認檔案已完成。");
                    }
                }
                if(To==null){
                    Check();File.Move(tmp,LocalIO(Dest));
                    // A failed cache write must never undo a verified download.
                    if(CollectionKey!=null)try{using(var index=ArtifactRules.Index(CollectionKey))index.Write(Dest);}
                    catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.Cryptography.CryptographicException){}
                }
            }
        }
    }
    static readonly List<FileTask> queue=new List<FileTask>();
    static bool pumping;
    static DateTime nextQueueSweep;
    static void EnqueueFile(FileTask job){
        if(job.Hosts.Length==0||queue.Count>=QueueLimit||job.From==job.To&&job.Source==job.Dest)
            throw new IOException("請核對來源與目的地，佇列最多 50,000 筆。");
        if(job.ReplaceDigest!=null&&(!ValidDigest(job.ReplaceDigest)||job.To==null||job.From==null||
            job.From==job.To||job.NewFolder||!ValidDigest(job.Digest)))throw new InvalidDataException();
        job.FromKey=Receipt.SiteKey(job.From);job.ToKey=Receipt.SiteKey(job.To);
        if(job.Group==null&&job.Waiting==null&&job.Lease==null)job.Waiting=Receipt.Save(job,-1);
        job.Queued=true;job.Refresh();
        queue.Add(job);
    }
    static async void RunQueue(){
        if(pumping){
            var live=queue.FirstOrDefault(item=>item.Running);
            if(live!=null)foreach(var host in live.Hosts)host.Files.Progress=live.Progress;
            return;
        }
        if(locked||queue.Count==0)return;
        var now=DateTime.UtcNow;
        if(queue.Count<=PageJobs||now>=nextQueueSweep){
            nextQueueSweep=now.AddSeconds(1);
            var open=new HashSet<Session>(windows.SelectMany(v=>v.tabs));
            foreach(var job in queue){
                if(job.Running||job.Done||(job.From==null||open.Contains(job.From))&&(job.To==null||open.Contains(job.To)))continue;
                job.Release(false);job.Failed=true;job.Progress="分頁已關閉。請在原站台找回佇列。";
            }
            queue.RemoveAll(q=>q.Failed&&!q.Running&&q.Group==null&&q.Lease==null&&q.Waiting==null);
        }
        var task=queue.FirstOrDefault(q=>!q.Running&&!q.Done&&!q.Pause&&!q.Failed&&q.Due<=now&&
            (q.Parent==null||q.Parent.Done)&&q.Hosts.All(t=>!t.Files.Busy&&Live(t,t.Epoch)));
        if(task==null)return;
        if(!task.SameRoute||(!task.SameLogin&&task.Hosts.Any(t=>String.IsNullOrEmpty(t.Target.User)))){
            task.Failed=true;task.Progress="登入資訊已變更或帳號未指定，請核對後手動繼續。";return;
        }
        task.Refresh();
        pumping=task.Running=true;
        foreach(var t in task.Hosts){t.Files.Busy=t.Files.Transferring=true;t.Files.Note="背景傳輸　";t.Files.Cancel=false;}
        try{
            await Task.Run(()=>task.Copy());task.Done=true;task.Release(true);
            task.Progress=task.NewFolder?"已建立資料夾":"完成    "+(task.ResumedAt>0?"續傳自 "+task.ResumedAt+" bytes    ":"")+"SHA-256 "+task.Digest;
        }catch(OperationCanceledException){task.Pause=true;task.Progress="已暫停";}
        catch(Exception ex){task.RetryLater(ex);}
        finally{
            task.Running=pumping=false;
            foreach(var t in task.Hosts){
                t.Files.Note=task.Progress;t.Files.Loaded=false;
                LogTransfer(t,task.Caption+"   "+task.Progress);FinishRequest(t);
            }
        }
    }
    static string CompareFolder(string local,List<RemoteEntry> remote){
        var files=new DirectoryInfo(LocalIO(local)).EnumerateFileSystemInfos().Take(4097).ToList();
        if(files.Count>4096)throw new IOException("本機目錄超過 4,096 項。");
        var map=remote.ToDictionary(x=>x.Name,StringComparer.Ordinal);
        var result=new List<string>();
        foreach(var file in files){
            RemoteEntry row;
            if(!map.TryGetValue(file.Name,out row))result.Add("本機限定    "+file.Name);
            else{
                map.Remove(file.Name);
                if(row.Special||(file.Attributes&FileAttributes.ReparsePoint)!=0)result.Add("略過連結    "+file.Name);
                else if(row.Folder!=(file is DirectoryInfo))result.Add("類型不同    "+file.Name);
                else if(!row.Folder&&row.Size!=(ulong)((FileInfo)file).Length)result.Add("大小不同    "+file.Name);
            }
        }
        result.AddRange(map.Keys.Select(k=>"遠端限定    "+k));
        return "第一層名稱、類型及大小比對    ·    "+result.Count+" 項差異或略過，未比較內容\r\n\r\n"+String.Join("\r\n",result);
    }
    void QueuePanel(Session t){
        var d=Sheet("傳輸佇列",896,620);int epoch=t.Epoch;
        var root=Body(d);var foot=Footer(root);var page=Page("傳輸佇列",t.Target.Endpoint+
            "    ·    "+t.Files.Directory+"\n可續傳，暫時性錯誤自動重試 3 次，完成時驗證 SHA-256。遠端需 Python 3。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var bar=new WrapPanel();page.Children.Add(bar);
        bar.Children.Add(PeekAction("排除規則"+(excludes.Length==0?"":"  "+excludes.Length),()=>ExclusionSettings(d)));
        if(paneRuns.Count>0)bar.Children.Add(PeekAction("窗格複製  "+paneRuns.Count,()=>{d.Close();ShowPaneJobs();}));
        var note=Info("重開後請登入原站台，從「找回中斷傳輸」核對待傳檔案、目錄和續傳進度。");page.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        Func<FileTask> pick=()=>list.SelectedItem==null?null:(FileTask)((ListBoxItem)list.SelectedItem).Tag;
        int offset=0;string last=null;
        var nav=new WrapPanel();
        var position=Info("");nav.Children.Add(position);
        DockPanel.SetDock(nav,Dock.Bottom);root.Children.Insert(root.Children.Count-1,nav);
        Action render=delegate{
            offset=Math.Min(offset,Math.Max(0,queue.Count-1)/PageJobs*PageJobs);
            var pageJobs=queue.Skip(offset).Take(PageJobs).ToList();
            nav.Visibility=Vis(queue.Count>PageJobs);
            position.Text="完成 "+queue.Count(q=>q.Done)+" / "+queue.Count+"     第 "+(offset/PageJobs+1)+" / "+((queue.Count+PageJobs-1)/PageJobs)+" 批";
            string state=String.Join("\n",pageJobs.Select(q=>q.Caption+q.Progress+q.Pause+q.Part));
            if(last==state)return;
            last=state;var current=pick();list.Items.Clear();
            foreach(var q in pageJobs){
                var row=StudioItem(q,q.Caption,q.Progress,q.Done);
                row.ToolTip=q.Route(true)+"\n"+q.Progress+"\n"+q.Part;
                list.Items.Add(row);if(q==current)list.SelectedItem=row;
            }
            if(list.SelectedIndex<0&&list.Items.Count>0)list.SelectedIndex=0;
        };
        nav.Children.Add(PeekAction("上一批",()=>{offset=Math.Max(0,offset-PageJobs);render();}));
        nav.Children.Add(PeekAction("下一批",()=>{offset+=PageJobs;render();}));
        nav.Children.Add(PeekAction("進行中",()=>{
            int index=queue.FindIndex(q=>q.Running);
            if(index<0)index=queue.FindIndex(q=>!q.Done);
            if(index>=0){offset=index/PageJobs*PageJobs;render();list.SelectedIndex=index-offset;list.ScrollIntoView(list.SelectedItem);}
        }));
        nav.Children.Add(PeekAction("全部暫停",()=>{
            foreach(var q in queue.Where(x=>!x.Done&&!x.Failed)){q.Pause=true;q.Progress=q.Running?"暫停中…":"已暫停";}render();
        }));
        nav.Children.Add(PeekAction("繼續已暫停",()=>{
            foreach(var q in queue.Where(x=>x.Pause&&!x.Done&&!x.Failed&&!x.Running&&x.SameRoute&&x.SameLogin)){q.Pause=false;q.Progress="等待中";}render();
        }));
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        timer.Tick+=delegate{render();};timer.Start();d.Closed+=delegate{timer.Stop();};
        bar.Children.Add(PeekAction("找回中斷傳輸",()=>{RecoverFiles(d,t);render();}));
        bar.Children.Add(PeekAction("重新驗證",async delegate{
            try{await VerifyFile(pick());note.Text="兩端與最初傳輸的 SHA-256 一致。";}
            catch(Exception ex){note.Text=ex.Message;}render();
        }));
        bar.Children.Add(PeekAction("上傳檔案",async delegate{
            var open=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Title="排入上傳    "+t.Target.Endpoint+"    "+t.Files.Directory};
            if(open.ShowDialog(d)!=true||!Live(t,epoch))return;
            try{
                if(queue.Count+open.FileNames.Length>QueueLimit)throw new IOException("超過佇列上限。");
                await AddBatchAsync(open.FileNames.Select(file=>new FileTask{Source=file,To=t,Dest=Sftp.Join(t.Files.Directory,Path.GetFileName(file))}).ToArray());
                render();
            }catch(Exception ex){note.Text=ex.Message;}
        }));
        var selected=t==active?Entries.SelectedItems.Cast<RemoteEntry>().Where(x=>!x.Folder&&!x.Special).ToArray():new RemoteEntry[0];
        bar.Children.Add(PeekAction("下載選取   "+selected.Length,async delegate{
            if(selected.Length==0)return;
            using(var dir=new System.Windows.Forms.FolderBrowserDialog()){
                if(dir.ShowDialog()!=System.Windows.Forms.DialogResult.OK||!Live(t,epoch))return;
                try{
                    if(queue.Count+selected.Length>QueueLimit||selected.Any(x=>!RemoteDrag.ValidName(x.Name)))throw new IOException("檔名不適用於 Windows 或超過佇列上限。");
                    await AddBatchAsync(selected.Select(entry=>new FileTask{From=t,Source=Sftp.Join(t.Files.Directory,entry.Name),Dest=Path.Combine(dir.SelectedPath,entry.Name)}).ToArray());
                    render();
                }catch(Exception ex){note.Text=ex.Message;}
            }
        }));
        bar.Children.Add(PeekAction("同步資料夾…",delegate{
            if(t.Files.Busy){note.Text="連線忙碌，請稍後再試。";return;}
            SyncFolder(d,t,epoch);render();
        }));
        bar.Children.Add(PeekAction("清除已完成",delegate{queue.RemoveAll(q=>q.Done&&!q.Running);render();}));
        bar.Children.Add(PeekAction("比對本機資料夾",async delegate{
            using(var dir=new System.Windows.Forms.FolderBrowserDialog()){
                if(dir.ShowDialog()!=System.Windows.Forms.DialogResult.OK||!Live(t,epoch)||t.Files.Busy)return;
                var folder=dir.SelectedPath;var remote=t.Files.Directory;t.Files.Busy=true;
                try{
                    string text=await Task.Run(()=>CompareFolder(folder,Sftp.Run(t.Engine,Sftp.List,remote,null,null,-1,true)));
                    if(d.IsVisible&&Live(t,epoch)){d.Close();PlainView("目錄差異    "+remote,text);}
                }catch(Exception ex){note.Text=ex.Message;}finally{t.Files.Busy=false;}
            }
        }));
        foot.Children.Add(PeekAction("傳輸紀錄",delegate{d.Close();if(Live(t,epoch))TransferLog(t);}));
        foot.Children.Add(PeekAction("暫停",delegate{
            var q=pick();if(q==null||q.Done)return;q.Pause=true;q.Progress=q.Running?"暫停中…":"已暫停";render();
        }));
        foot.Children.Add(PeekAction("繼續／重試",delegate{
            var q=pick();if(q==null||q.Running||q.Done)return;
            if(!q.Hosts.All(x=>Live(x,x.Epoch))){note.Text="原始 SSH 分頁已中斷。";return;}
            if(!Confirm(d,"繼續傳輸",q.Route(true)+"\n重新驗證檔案及已傳部分，確認繼續？"))return;
            if(!q.SameRoute){note.Text="原站台已變更，請重新排程。";return;}
            q.Refresh();q.Retries=0;q.Due=DateTime.MinValue;
            q.Pause=q.Failed=false;q.Progress="等待中";render();
        }));
        foot.Children.Add(PeekAction("移除",delegate{
            var q=pick();if(q==null||q.Running)return;
            if(q.Done||Confirm(d,"移除傳輸","移除後將無法從這筆紀錄續傳。暫存檔會保留，請視需要手動清理。\n"+q.Part)){
                if(q.NewFolder&&!q.Done){
                    var pending=new HashSet<FileTask>{q};
                    foreach(var child in queue)if(child.Parent!=null&&pending.Contains(child.Parent))pending.Add(child);
                    if(pending.Count>1&&!Confirm(d,"移除子項目","同時移除尚未執行的 "+(pending.Count-1)+" 個子項目？"))return;
                    foreach(var child in pending)child.Release(true);
                    queue.RemoveAll(pending.Contains);
                }else{q.Release(true);queue.Remove(q);}
                render();
            }
        }));
        foot.Children.Add(Link("背景執行",()=>d.Close(),true));render();d.ShowDialog();
    }
    static FileTask[] dragFiles;
    static string dragToken;
    const string RelayFormat="PuTTY.Workstation.LocalRelay";
    void RelayDrag(Session t,RemoteEntry[] files){
        try{
            if(files.Length>100||files.Any(f=>f.Special))throw new IOException("跨主機拖曳請選取最多 100 個一般檔案或資料夾。");
            dragFiles=files.Select(f=>new FileTask{From=t,Source=Sftp.Join(t.Files.Directory,f.Name),FromEpoch=t.Epoch,NewFolder=f.Folder,ExpectedSize=f.Folder?-1:checked((long)f.Size)}).ToArray();
            dragToken=Guid.NewGuid().ToString("N");
            DragDrop.DoDragDrop(Entries,new DataObject(RelayFormat,dragToken),DragDropEffects.Copy);
        }catch(Exception e){Warn(e.Message);}
        finally{dragFiles=null;dragToken=null;}
    }
    bool HandleRelay(DragEventArgs e,bool drop){
        if(dragFiles==null||!e.Data.GetDataPresent(RelayFormat,false)||(string)e.Data.GetData(RelayFormat,false)!=dragToken)return false;
        var batch=dragFiles;var job=batch[0];var target=active;
        bool ok=target!=null&&target!=job.From&&Live(job.From,job.FromEpoch)&&target.Files.Open&&target.Files.Loaded&&Live(target,target.Epoch);
        e.Handled=true;e.Effects=ok?DragDropEffects.Copy:DragDropEffects.None;Highlight(ok&&!drop);
        if(ok&&drop)RelayHere(target,batch);
        return true;
    }
    async void RelayHere(Session target,FileTask[] batch){
        try{
            if(active!=target||!Live(target,target.Epoch)||target.Files.Busy)return;
            var epoch=target.Epoch;var job=batch[0];
            string directory=target.Files.Directory;
            if(batch.Any(j=>j.NewFolder)){
                var items=batch.Select(j=>new RemoteEntry{Name=j.Source.Substring(j.Source.LastIndexOf('/')+1),
                    Remote=j.Source,Folder=j.NewFolder,Size=j.NewFolder?0:(ulong)j.ExpectedSize}).ToArray();
                await OfferRelay(new RemoteClip{From=job.From,Epoch=job.FromEpoch,Items=items},target,epoch,
                    new DropLocation(directory,"SFTP 目錄"),null);
                return;
            }
            foreach(var file in batch){
                file.To=target;file.Dest=Sftp.Join(target.Files.Directory,file.Source.Substring(file.Source.LastIndexOf('/')+1));
            }
            if(Ask("透過本機記憶體中繼 "+batch.Length+" 個檔案？同名檔不覆寫。\n"+
                String.Join("\n",batch.Take(6).Select(f=>f.Caption))+"\n"+job.From.Target.Endpoint+" → "+target.Target.Endpoint)&&
                Live(target,epoch)&&Live(job.From,job.FromEpoch)){
                if(active==target&&!target.Files.Busy&&directory==target.Files.Directory)await AddBatchAsync(batch);
            }
        }catch(Exception ex){if(!locked)Warn(ex.Message);}
    }

 }
}
