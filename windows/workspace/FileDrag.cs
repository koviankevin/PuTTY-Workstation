using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using System.Linq;
using System.Threading.Tasks;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ComData=System.Runtime.InteropServices.ComTypes.IDataObject;
using StatInfo=System.Runtime.InteropServices.ComTypes.STATSTG;

namespace Workstation {
 [ComVisible(true),Guid("00000121-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 public interface IOleDragSource {
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)]bool escape,uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
 }

 // Shell can synchronously wait for a directory listing or a network
 // read inside DoDragDrop. Keep the small cancel window on its own STA.
 // It only sees snapshots, never the SSH pipes or the WPF window.
 internal sealed class FolderDragProgress : IDisposable {
    sealed class Panel : Forms.Form {
        protected override bool ShowWithoutActivation {get{return true;}}
    }
    readonly Func<bool> cancelled;
    readonly FileState state;
    volatile bool closed;
    internal volatile bool Stopped;
    internal int Skipped;
    volatile string detail="",caption="";
    volatile int percent=-1;
    long[] offsets;
    decimal total,received;
    int count,completed;
    bool started;
    internal int Renamed,Roots;
    internal string Summary {get{return "   ·   "+count+" 個檔案"+(Renamed==0?"":"，同名改名 "+Renamed+" 項")+
        (Skipped==0?"":"，略過 "+Skipped+" 個連結或特殊項目");}}
    internal FolderDragProgress(FileState files,Func<bool> stop){
        state=files;cancelled=stop;
    }
    internal void Check(){
        if(closed||Stopped||cancelled())throw new OperationCanceledException();
    }
    internal void Scanning(int items,string path){
        Check();
        detail=path;caption=items==0?"核對下載來源":"掃描下載內容   ·   "+items+" 個項目";
        state.Progress=caption+"   "+detail;
        if(!started){
            started=true;
            var thread=new System.Threading.Thread(Show){IsBackground=true};
            thread.SetApartmentState(System.Threading.ApartmentState.STA);thread.Start();
        }
    }
    internal void Ready(RemoteEntry[] files){
        Check();offsets=new long[files.Length];
        foreach(var f in files)if(!f.Folder){
            count++;total+=f.Size;
            if(f.Size==0)completed++; // Explorer need not request a stream for an empty file.
        }
        detail=files[0].Name;caption="準備複製"+Summary;state.Progress=caption;
        percent=0;
    }
    internal void Update(int index,RemoteEntry file,long position){
        Check();
        if(position<=offsets[index])return;
        received+=position-offsets[index];offsets[index]=position;
        if(position==(long)file.Size)completed++;
        percent=total==0?0:(int)(100*received/total);
        detail=file.Relative;
        caption=percent+"%   ·   "+completed+" / "+count+" 個檔案   ·   "+
            (received/1048576).ToString("0.##")+" / "+(total/1048576).ToString("0.##")+" MiB";
        state.Progress=caption+"   "+detail;
    }
    void Show(){
        System.Threading.Thread.Sleep(500);
        if(closed||Stopped)return;
        try{
            using(var window=new Panel())
            using(var timer=new Forms.Timer{Interval=100}){
                window.Text=Roots>1?"下載 "+Roots+" 個項目":"下載資料夾";
                window.FormBorderStyle=Forms.FormBorderStyle.FixedToolWindow;
                window.ShowInTaskbar=false;window.TopMost=true;
                window.BackColor=Drawing.Color.FromArgb(22,35,52);
                window.ForeColor=Drawing.Color.FromArgb(221,234,246);
                window.ClientSize=new Drawing.Size(386,94);
                var line=new Forms.Label{Left=14,Top=13,Width=358,Height=20,AutoEllipsis=true,UseMnemonic=false};
                var name=new Forms.Label{Left=14,Top=42,Width=280,Height=20,AutoEllipsis=true,UseMnemonic=false};
                var bar=new Forms.ProgressBar{Left=14,Top=72,Width=358,Height=7,Style=Forms.ProgressBarStyle.Marquee};
                var stop=new Forms.Button{Text="取消",Left=303,Top=35,Width=69,Height=28,FlatStyle=Forms.FlatStyle.Flat};
                stop.Click+=delegate{window.Close();};
                window.Controls.AddRange(new Forms.Control[]{line,name,bar,stop});
                window.AutoScaleDimensions=new Drawing.SizeF(96,96);
                window.AutoScaleMode=Forms.AutoScaleMode.Dpi;
                window.CancelButton=stop;
                window.StartPosition=Forms.FormStartPosition.Manual;
                window.Load+=delegate{
                    var pos=Forms.Cursor.Position;var area=Forms.Screen.FromPoint(pos).WorkingArea;
                    window.Location=new Drawing.Point(pos.X<area.Left+area.Width/2?area.Right-window.Width-20:area.Left+20,
                        area.Bottom-window.Height-20);
                };
                window.FormClosing+=delegate{if(!closed)Stopped=true;};
                Action refresh=delegate{
                    if(closed||Stopped){window.Close();return;}
                    line.Text=caption;name.Text=detail;
                    if(percent>=0){bar.Style=Forms.ProgressBarStyle.Continuous;bar.Value=percent;}
                };
                timer.Tick+=delegate{refresh();};
                if(closed||Stopped)return;
                refresh();timer.Start();Forms.Application.Run(window);
            }
        }catch(Exception){Stopped=true;}
    }
    public void Dispose(){closed=true;}
 }

 // Explorer requests a Unicode descriptor set, then an indexed IStream
 // for each selected file. Only copy is offered. No local staging folder
 // and no clipboard writes are required.
 [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
 public sealed class RemoteDrag : ComData,IOleDragSource,IDisposable {
    [DllImport("ole32.dll")] static extern int DoDragDrop(ComData data,IOleDragSource source,uint allowed,out uint effect);
    [DllImport("shell32.dll")] static extern int SHCreateStdEnumFmtEtc(int n,[In] FORMATETC[] formats,out IEnumFORMATETC result);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);
    [DllImport("ole32.dll")] internal static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    internal static readonly short Descriptor=(short)RegisterClipboardFormat("FileGroupDescriptorW");
    internal static readonly short Contents=(short)RegisterClipboardFormat("FileContents");
    static readonly short Preferred=(short)RegisterClipboardFormat("Preferred DropEffect");
    internal const int DescriptorBytes=592;
    const int Unsupported=unchecked((int)0x80040064);
    const int CopyCancelled=unchecked((int)0x800704C7);
    const int NotImplemented=unchecked((int)0x80004001);
    readonly object sync=new object();
    RemoteEntry[] files;
    string[] paths;
    readonly Process engine;
    internal Task<RemoteEntry[]> Manifest;
    internal Workspace.PaneRoute Route;
    Func<Task<RemoteEntry[]>> deferred;
    volatile FolderDragProgress progress;
    internal string Summary {get{return progress==null?"":progress.Summary;}}
    readonly Func<bool> valid;
    readonly FileState transfer;
    internal Action ShiftReleased;
    internal bool UserCancelled {get{return stopped||progress!=null&&progress.Stopped;}}
    volatile bool stopped,disposed;
    bool released;
    RemoteRead current;
    Sftp.Reader input;
    internal bool Failed,Requested;
    internal RemoteDrag(Session owner,RemoteEntry[] selection){
        engine=owner.Engine;
        Prepare(owner.Files,selection.Any(f=>f.Folder)?Workspace.RemoteTree(owner,selection):selection);
    }
    void Prepare(FileState state,RemoteEntry[] entries){
        if(entries.Any(e=>(e.Relative??e.Name).Length>=260))
            throw new IOException("檔案總管拖出路徑上限為 259 個字元，請改用「下載」。");
        if(entries.Length==0||entries.Any(e=>e.Special||!ValidName(e.Name)||(!e.Folder&&e.Size>Int64.MaxValue))||
           entries.Select(e=>e.Relative??e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Length)
            throw new IOException("請只選取有大小資訊、名稱符合 Windows 規則且沒有重名的檔案，或用「下載」另存新檔。");
        paths=entries.Select(e=>e.Remote??Sftp.Join(state.Directory,e.Name)).ToArray();
        files=entries;
    }
    // Start the OLE gesture without waiting for a round trip to tmux.
    // Only the descriptor needs the name and size. File data stays on
    // the server until the target requests the stream after release.
    internal RemoteDrag(Session owner,Task<RemoteEntry> source,Func<bool> current){
        engine=owner.Engine;transfer=owner.Files;valid=current;
        Manifest=Task.Run(async delegate{
            var entry=await source.ConfigureAwait(false);
            if(Cancelled)throw new OperationCanceledException();
            if(entry.Special||!ValidName(entry.Name)||String.IsNullOrEmpty(entry.Remote)||entry.Relative!=null)
                throw new IOException("無法確認下載來源。");
            if(!entry.Folder)return new[]{entry};
            var meter=new FolderDragProgress(transfer,()=>Cancelled);
            progress=meter;
            var tree=Workspace.RemoteTree(owner,new[]{entry},meter);
            meter.Ready(tree);
            return tree;
        });
    }
    internal RemoteDrag(Session owner,int count,Func<FolderDragProgress,RemoteEntry[]> resolve,Func<bool> current){
        engine=owner.Engine;transfer=owner.Files;valid=current;
        var meter=new FolderDragProgress(transfer,()=>Cancelled){Roots=count};
        progress=meter;
        Manifest=PrepareBatch(owner,count,resolve,meter);
    }
    // A drop back into the terminal must not build a Windows directory
    // tree. Only an external target asking for descriptors needs one.
    internal RemoteDrag(Session owner,Workspace.PaneRoute route,int count,
                        Func<FolderDragProgress,RemoteEntry[]> resolve,Func<bool> current){
        engine=owner.Engine;transfer=owner.Files;valid=current;Route=route;
        deferred=delegate{
            route.External=true;
            var meter=new FolderDragProgress(transfer,()=>Cancelled){Roots=count};
            progress=meter;
            return PrepareBatch(owner,count,resolve,meter);
        };
    }
    // Propagate OperationCanceledException as a cancelled manifest, including
    // a stop requested on the progress window's independent UI thread.
    static async Task<RemoteEntry[]> PrepareBatch(Session owner,int count,
        Func<FolderDragProgress,RemoteEntry[]> resolve,FolderDragProgress meter){
        return await Task.Run(delegate{
            meter.Scanning(0,"");
            var roots=resolve(meter);
            meter.Check();
            if(roots.Length!=count||roots.Any(e=>e.Special||String.IsNullOrEmpty(e.Remote)||e.Relative!=null))
                throw new IOException("無法確認整批下載來源。");
            var tree=Workspace.RemoteTree(owner,roots,meter);
            meter.Ready(tree);
            return tree;
        }).ConfigureAwait(false);
    }
    bool Cancelled {get{return disposed||UserCancelled||valid!=null&&!valid();}}
    internal void Cancel(){stopped=true;}
    void Resolve(){
        if(deferred!=null){Manifest=deferred();deferred=null;}
        if(Manifest==null||files!=null)return;
        RemoteEntry[] entries;
        try{entries=Manifest.GetAwaiter().GetResult();}
        catch(OperationCanceledException){throw new COMException("已取消下載。",CopyCancelled);}
        if(Cancelled)throw new COMException("已取消下載。",CopyCancelled);
        Prepare(transfer,entries);
    }
    internal static bool ValidName(string name){
        return !String.IsNullOrWhiteSpace(name)&&name.Length<=255&&name.IndexOfAny(Path.GetInvalidFileNameChars())<0&&
            !Regex.IsMatch(name,@"^(CON|PRN|NUL|AUX|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)|[ .]$|[\p{Cc}\p{Cf}]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    internal bool Start(){
        uint effect;
        int result=DoDragDrop(this,this,1,out effect);
        if(result<0)Marshal.ThrowExceptionForHR(result);
        return result==0x40100&&(effect&1)!=0;
    }
    public int QueryContinueDrag(bool escape,uint keys){
        if(escape||(keys&2)!=0){Cancel();return 0x40101;}
        if(Cancelled||Manifest!=null&&(Manifest.IsFaulted||Manifest.IsCanceled))return 0x40101;
        if((keys&4)==0&&ShiftReleased!=null){ShiftReleased();ShiftReleased=null;}
        if((keys&1)!=0)return 0;
        if(Route!=null&&(Route.Release()||Route.Insert))return 0x40101;
        released=true;return 0x40100;
    }
    public int GiveFeedback(uint effect){
        if(Route!=null&&Route.Hover()){
            Forms.Cursor.Current=Forms.Cursors.Hand;
            return 0;
        }
        return 0x40102;
    }
    internal static FORMATETC Format(short id,int index=-1){
        return new FORMATETC{cfFormat=id,dwAspect=DVASPECT.DVASPECT_CONTENT,lindex=index,
            tymed=id==Contents?TYMED.TYMED_ISTREAM:TYMED.TYMED_HGLOBAL};
    }
    public IEnumFORMATETC EnumFormatEtc(DATADIR dir){
        if(dir!=DATADIR.DATADIR_GET)throw new COMException(null,NotImplemented);
        var formats=new[]{Format(Descriptor),Format(Contents,0),Format(Preferred)};
        IEnumFORMATETC result;
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(formats.Length,formats,out result));return result;
    }
    public int QueryGetData(ref FORMATETC f){
        if(Cancelled||Route!=null&&Route.Insert||f.dwAspect!=DVASPECT.DVASPECT_CONTENT)return Unsupported;
        if(f.cfFormat==Contents&&(f.tymed&TYMED.TYMED_ISTREAM)!=0&&f.lindex>=-1&&
           f.lindex<(files==null?1:files.Length))return 0;
        if((f.cfFormat==Descriptor||f.cfFormat==Preferred)&&(f.tymed&TYMED.TYMED_HGLOBAL)!=0)return 0;
        return Unsupported;
    }
    IntPtr Description(bool preferred){
        int bytes=checked(4+(preferred?0:DescriptorBytes*files.Length));
        var h=GlobalAlloc(0x42,(UIntPtr)bytes);
        if(h==IntPtr.Zero)throw new OutOfMemoryException();
        var p=GlobalLock(h);
        if(p==IntPtr.Zero){GlobalFree(h);throw new OutOfMemoryException();}
        try{
            Marshal.WriteInt32(p,preferred?1:files.Length);
            if(!preferred)for(int i=0;i<files.Length;i++){
                var f=files[i];int start=4+i*DescriptorBytes;
                // A terminal folder has its own cancellable progress window.
                Marshal.WriteInt32(p,start,unchecked((int)(progress==null?0x80004044u:0x80000044u)));
                Marshal.WriteInt32(p,start+36,f.Folder?0x10:0x80);
                Marshal.WriteInt32(p,start+64,(int)(f.Size>>32));
                Marshal.WriteInt32(p,start+68,unchecked((int)f.Size));
                var name=Encoding.Unicode.GetBytes(f.Relative??f.Name);
                Marshal.Copy(name,0,IntPtr.Add(p,start+72),name.Length);
            }
        }catch{GlobalUnlock(h);GlobalFree(h);throw;}
        GlobalUnlock(h);return h;
    }
    public void GetData(ref FORMATETC f,out STGMEDIUM medium){
        medium=new STGMEDIUM();
        if(Cancelled)throw new COMException("已取消下載。",CopyCancelled);
        if(QueryGetData(ref f)!=0)throw new COMException(null,Unsupported);
        if(f.cfFormat==Contents&&(!released||f.lindex<0))throw new COMException(null,Unsupported);
        if(f.cfFormat!=Preferred)Resolve();
        if(f.cfFormat==Contents){
            var wrapper=new RemoteRead(this,f.lindex,files[f.lindex],0);
            medium.tymed=TYMED.TYMED_ISTREAM;
            medium.unionmember=Marshal.GetComInterfaceForObject(wrapper,typeof(IStream));
        }else{
            medium.tymed=TYMED.TYMED_HGLOBAL;
            medium.unionmember=Description(f.cfFormat==Preferred);
        }
    }
    internal int Read(RemoteRead stream,int index,byte[] dest,int count,long pos,long size){
        lock(sync){
            if(Cancelled)throw new COMException("已取消下載。",CopyCancelled);
            if(files[index].Folder)return 0;
            try{
                Requested=true;
                if(current!=stream){
                    if(input!=null)input.Dispose();
                    input=new Sftp.Reader(engine,paths[index]);current=stream;
                }
                input.Seek(pos);
                int wanted=(int)Math.Min(count,size-pos);
                int n=input.Read(dest,wanted,()=>Cancelled);
                if(Cancelled)throw new OperationCanceledException();
                if(n!=wanted||(pos+n==size&&input.Read(new byte[1],1)!=0))
                    throw new IOException("檔案長度已變更。");
                if(progress!=null)progress.Update(index,files[index],pos+n);
                else if(transfer!=null)transfer.Progress=files[index].Name+"   "+
                    ((pos+n)/1048576.0).ToString("0.##")+" / "+(size/1048576.0).ToString("0.##")+" MiB";
                return n;
            }catch(OperationCanceledException){throw new COMException("已取消下載。",CopyCancelled);}
            catch{Failed=true;throw;}
        }
    }
    public void Dispose(){
        lock(sync){
            disposed=true;
            if(progress!=null)progress.Dispose();
            if(input!=null)input.Dispose();current=null;input=null;
        }
    }
    public void GetDataHere(ref FORMATETC f,ref STGMEDIUM m){throw new COMException(null,NotImplemented);}
    public int GetCanonicalFormatEtc(ref FORMATETC f,out FORMATETC result){result=f;result.ptd=IntPtr.Zero;return 0x40130;}
    public void SetData(ref FORMATETC f,ref STGMEDIUM m,bool release){
        // Ignore the target's reported move/delete effects. Never remove the source.
        if(release)ReleaseStgMedium(ref m);
    }
    public int DAdvise(ref FORMATETC f,ADVF a,IAdviseSink s,out int n){n=0;return unchecked((int)0x80040003);}
    public void DUnadvise(int n){throw new COMException(null,NotImplemented);}
    public int EnumDAdvise(out IEnumSTATDATA result){result=null;return unchecked((int)0x80040003);}
 }

 [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
 public sealed class RemoteRead : IStream {
    readonly RemoteDrag owner;
    readonly RemoteEntry entry;
    readonly int index;
    long pos;
    internal RemoteRead(RemoteDrag drag,int i,RemoteEntry file,long offset){owner=drag;entry=file;index=i;pos=offset;}
    public void Stat(out StatInfo stat,int flags){
        stat=new StatInfo{type=2,cbSize=(long)entry.Size,pwcsName=(flags&1)==0?entry.Name:null};
    }
    public void Read(byte[] data,int count,IntPtr read){
        if(read!=IntPtr.Zero)Marshal.WriteInt32(read,0);
        if(count<0||count>data.Length)throw new ArgumentException();
        if(count==0)return;
        int n=owner.Read(this,index,data,count,pos,(long)entry.Size);
        pos+=n;if(read!=IntPtr.Zero)Marshal.WriteInt32(read,n);
    }
    public void Seek(long move,int origin,IntPtr position){
        if(origin<0||origin>2)throw new ArgumentOutOfRangeException();
        long next=checked((origin==0?0:origin==1?pos:(long)entry.Size)+move);
        if(next<0||next>(long)entry.Size)throw new IOException("無效的檔案位置。");
        pos=next;if(position!=IntPtr.Zero)Marshal.WriteInt64(position,pos);
    }
    public void CopyTo(IStream output,long count,IntPtr read,IntPtr written){
        byte[] block=new byte[65536];long total=0;
        var p=Marshal.AllocCoTaskMem(4);
        try{
            while(total<count&&pos<(long)entry.Size){
                int n=(int)Math.Min(block.Length,count-total);
                Read(block,n,p);n=Marshal.ReadInt32(p);
                if(n==0)break;
                Marshal.WriteInt32(p,0);output.Write(block,n,p);
                if(Marshal.ReadInt32(p)!=n)throw new IOException("目的地無法完整寫入。");
                total+=n;
            }
        }finally{
            Marshal.FreeCoTaskMem(p);
            if(read!=IntPtr.Zero)Marshal.WriteInt64(read,total);
            if(written!=IntPtr.Zero)Marshal.WriteInt64(written,total);
        }
    }
    public void Clone(out IStream stream){stream=new RemoteRead(owner,index,entry,pos);}
    public void Commit(int flags){}
    public void Revert(){throw new NotSupportedException();}
    public void Write(byte[] data,int count,IntPtr n){throw new NotSupportedException();}
    public void SetSize(long n){throw new NotSupportedException();}
    public void LockRegion(long a,long b,int c){throw new NotSupportedException();}
    public void UnlockRegion(long a,long b,int c){throw new NotSupportedException();}
 }

 internal partial class Workspace {
    Point fileStart;
    bool highlighted;
    RemoteEntry[] pendingDrag;
    void SetupDrop(){
        var area=Get<Border>("Browser");
        area.AllowDrop=true;
        area.PreviewDragOver+=DropOver;area.PreviewDragEnter+=DropOver;
        area.PreviewDragLeave+=delegate{Highlight(false);};
        area.PreviewDrop+=delegate(object o,DragEventArgs e){
            if(HandleRelay(e,true))return;
            e.Handled=true;e.Effects=DragDropEffects.None;Highlight(false);
            var t=active;
            if(!AcceptDrop(e))return;
            try{
                var paths=LocalPaths(e.Data);
                if(paths!=null){e.Effects=DragDropEffects.Copy;UploadHere(t,paths,(e.KeyStates&DragDropKeyStates.ShiftKey)!=0);}
            }catch(Exception ex){Warn(ex.Message);}
        };
        Entries.PreviewMouseLeftButtonDown+=delegate(object o,MouseButtonEventArgs e){
            pendingDrag=null;
            if(e.ClickCount!=1||active==null||active.Files.Busy)return;
            var row=ItemsControl.ContainerFromElement(Entries,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row==null||((RemoteEntry)row.Content).Special||
               (Keyboard.Modifiers!=ModifierKeys.None&&Keyboard.Modifiers!=ModifierKeys.Shift))return;
            fileStart=e.GetPosition(Entries);
            if(row.IsSelected&&Entries.SelectedItems.Count>1){
                pendingDrag=Entries.SelectedItems.Cast<RemoteEntry>().ToArray();
                e.Handled=true;
                Entries.CaptureMouse();
            }else pendingDrag=new[]{(RemoteEntry)row.Content};
        };
        Entries.PreviewMouseLeftButtonUp+=delegate{
            if(pendingDrag!=null&&pendingDrag.Length>1&&Entries.IsMouseCaptured){
                Entries.ReleaseMouseCapture();
                var row=ItemsControl.ContainerFromElement(Entries,Entries.InputHitTest(fileStart) as DependencyObject) as ListBoxItem;
                if(row!=null){Entries.UnselectAll();row.IsSelected=true;}
            }
            pendingDrag=null;
        };
        Entries.PreviewMouseMove+=delegate(object o,MouseEventArgs e){
            if(pendingDrag==null||e.LeftButton!=MouseButtonState.Pressed)return;
            var current=e.GetPosition(Entries);
            if(Math.Abs(current.X-fileStart.X)<SystemParameters.MinimumHorizontalDragDistance&&
               Math.Abs(current.Y-fileStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            var list=pendingDrag;pendingDrag=null;
            if(Entries.IsMouseCaptured)Entries.ReleaseMouseCapture();
            e.Handled=true;
            var t=active;
            if(t==null||t.Files.Busy||list.Any(f=>!t.Files.Entries.Contains(f)))return;
            if(Keyboard.Modifiers==ModifierKeys.Shift){
                RelayDrag(t,list);
                return;
            }
            t.Files.Busy=true;t.Files.Error=false;
            try{
                using(var drag=new RemoteDrag(t,list)){
                    var copied=drag.Start();
                    t.Files.Error=drag.Failed;
                    t.Files.Note=drag.Failed?"下載失敗，請重新整理後再試。":
                        copied?"已將選取的檔案交給檔案總管。":"已取消拖曳。";
                }
            }catch(Exception ex){t.Files.Error=true;t.Files.Note=ex.Message;}
            finally{LogTransfer(t,t.Files.Note);FinishRequest(t);}
        };
    }
    bool AcceptDrop(DragEventArgs e){
        return active!=null&&active.Files.Open&&!active.Files.Busy&&active.Files.Loaded&&
            (e.AllowedEffects&DragDropEffects.Copy)!=0&&e.Data.GetDataPresent(DataFormats.FileDrop,false);
    }
    void DropOver(object sender,DragEventArgs e){
        if(HandleRelay(e,false))return;
        e.Handled=true;bool ok=AcceptDrop(e);
        e.Effects=ok?DragDropEffects.Copy:DragDropEffects.None;Highlight(ok);
    }
    void Highlight(bool on){
        if(highlighted==on)return;
        highlighted=on;
        Get<Border>("DropHint").Background=ColorOf(on?"#23483F":"#17232E");
        Get<Border>("DropHint").BorderBrush=ColorOf(on?"#64E6BF":"#304153");
        Text("DropText").Text=on?"放開以上傳到目前目錄":"拖入檔案或資料夾   ·   拖出下載";
    }
    static string[] LocalPaths(System.Windows.IDataObject data){
        if(!data.GetDataPresent(DataFormats.FileDrop,false))return null;
        return data.GetData(DataFormats.FileDrop,false) as string[];
    }
    static string[] Destinations(string dir,string[] paths){
        if(paths==null||paths.Length==0)throw new IOException("請選取檔案。");
        var result=paths.Select(p=>{
            if(String.IsNullOrEmpty(p)||!Path.IsPathRooted(p)||p.StartsWith(@"\\?\")||p.StartsWith(@"\\.\")||
               p.IndexOf(':',2)>=0||!RemoteDrag.ValidName(Path.GetFileName(p)))
                throw new IOException("請選取一般檔案。");
            return Sftp.Join(dir,Path.GetFileName(p));
        }).ToArray();
        if(result.Distinct(StringComparer.Ordinal).Count()!=paths.Length)
            throw new IOException("選取的檔案有同名項目，請分開上傳。");
        return result;
    }
    async void UploadHere(Session t,string[] paths,bool resume=false){
        try{
            if(active!=t||!Live(t,t.Epoch)||t.Files.Busy)return;
            int epoch=t.Epoch,revision=t.DirectoryRevision;
            string directory=t.Files.Directory;
            var targets=Destinations(t.Files.Directory,paths);
            string items=String.Join("\n",paths.Take(6).Select(p=>"• "+p));
            if(paths.Length>6)items+="\n… 另有 "+(paths.Length-6)+" 個檔案";
            if(!Ask("上傳 "+paths.Length+" 個項目（含子目錄）至 "+t.Target.Endpoint+" ？\n遠端目錄  "+t.Files.Directory+
                "\n\n"+items+(resume?"\n\n使用可續傳佇列，含資料夾，遠端需 Python 3。不覆寫同名檔案。":"\n\n不覆寫同名檔案，遇到錯誤會停止。")))return;
            if(t!=active||t.Files.Busy||closing||!tabs.Contains(t)||!Live(t,epoch)||
               t.DirectoryRevision!=revision||directory!=t.Files.Directory)return;
            if(resume){await QueueLocalTree(t,paths,targets,new DropProgress(t,epoch));if(Live(t,epoch))QueuePanel(t);}
            else if(paths.Any(Directory.Exists))UploadTree(t,paths);
            else{
                if(paths.Any(p=>!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))
                    throw new IOException("請排除連結或不存在的檔案。");
                Request(t,Sftp.Put,targets[0],paths[0],paths);
            }
        }catch(Exception e){if(active==t&&!locked)Warn(e.Message);}
    }
 }
}
