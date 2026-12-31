using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    internal sealed class PaneItem {
        internal byte[] Snapshot;
        internal FilePick Hit;
        internal RemoteEntry Entry;
        internal List<int[]> Marks;
    }
    internal sealed class PaneSelection {
        internal readonly List<PaneItem> Items=new List<PaneItem>();
        internal int Count {get{return Items.Count;}}
        internal bool Multiple;
        internal int Revision,Last;
        internal Task Tail;
    }
    void ClearPicks(Session t){
        var picks=t.Picks;
        picks.Revision++;
        if(picks.Last!=0&&Terminal.Owns(t))Terminal.Control(t,5,picks.Last);
        picks.Last=0;picks.Multiple=false;picks.Items.Clear();
        if(t==active)UpdateTitle();
    }
    void PaintPicks(Session t,int id){
        if(t.Picks.Last!=id)return;
        Terminal.Control(t,6,id);
        foreach(var item in t.Picks.Items)
            foreach(var span in item.Marks){
                Terminal.Control(t,7,(span[0]<<16)|span[1]);
                Terminal.Control(t,8,(span[3]<<16)|span[2]);
            }
        Terminal.Control(t,9,id);
        UpdateTitle();
    }
    static PaneItem ReadPaneItem(Session t,byte[] bytes){
        var pane=new PaneFile(bytes);
        var hit=pane.Confirmed(Sftp.Operation(t.Engine,Sftp.PaneFile,pane.Coordinates));
        if(hit==null||hit.Name==""||hit.Name.Contains("://"))return null;
        return new PaneItem{Snapshot=bytes,Hit=hit,Entry=ResolveHit(t,hit,true),Marks=pane.Marks};
    }
    static bool SameSource(PaneItem original,PaneItem now){
        return now!=null&&original.Hit.PaneDirectory==now.Hit.PaneDirectory&&
            original.Entry.Remote==now.Entry.Remote&&original.Entry.Folder==now.Entry.Folder&&
            (original.Entry.Folder||original.Entry.Size==now.Entry.Size);
    }
    static RemoteDrag RoutedDrag(Session t,PaneRoute route,PaneItem[] items,byte[] start,Func<bool> current){
        return new RemoteDrag(t,route,items==null?1:items.Length,meter=>{
            route.Lookup.Wait();meter.Check();
            if(route.Probe!=null)route.Probe.Wait();
            if(items==null)return new[]{TerminalFile(t,start,true)};
            // A stale rectangle or a changed cwd invalidates the whole drop.
            // Validate before exposing even one descriptor to Explorer.
            var origin=ReadPaneItem(t,start);
            if(!items.Any(i=>SameSource(i,origin)))
                throw new IOException("請從已選取的檔名開始拖曳，並確認窗格內容沒有變更。");
            var result=new List<RemoteEntry>();
            foreach(var item in items){
                meter.Scanning(0,item.Entry.Name);
                var now=ReadPaneItem(t,item.Snapshot);
                if(!SameSource(item,now))
                    throw new IOException("窗格目錄、內容或檔案已變更，請重新選取。");
                result.Add(now.Entry);
            }
            return result.ToArray();
        },current);
    }
    // The tab has a single SSH bridge. Keep rapid Ctrl clicks, Ctrl-up
    // and the drag in input order without blocking either UI thread.
    async void PaneGesture(Session t,int kind,int id){
        var picks=t.Picks;
        if(kind==22){ClearPicks(t);return;}
        if(id<=0)return;
        if(kind==21&&picks.Last!=id)return;
        picks.Last=id;
        int version=picks.Revision,epoch=t.Epoch,dir=t.DirectoryRevision;
        var prior=picks.Tail;
        var done=new TaskCompletionSource<bool>();
        picks.Tail=done.Task;
        Func<bool> current=()=>picks.Revision==version&&Live(t,epoch)&&t==active&&
            w.IsEnabled&&!t.RemotePriority&&dir==t.DirectoryRevision;
        try{
            t.HoverRevision++;
            if(prior!=null)await prior;
            if(t.HoverRead!=null)await t.HoverRead.Task;
            if(!current()||t.Files.Busy){
                if(picks.Revision==version)ClearPicks(t);
                return;
            }
            if(kind==21){
                if(id!=picks.Last||picks.Multiple)return;
                var hit=picks.Count==1?picks.Items[0].Hit:null;
                ClearPicks(t);
                if(hit!=null)PickedFile(t,hit,true);
                return;
            }
            byte[] bytes=null;
            PaneItem item=null;
            t.Files.Busy=true;
            try{
                await Task.Run(delegate{
                    bytes=Sftp.Operation(t.Engine,15,".","#"+id.ToString(CultureInfo.InvariantCulture));
                    if(kind==20)item=ReadPaneItem(t,bytes);
                });
            }finally{t.Files.Busy=false;}
            if(!current()){
                if(picks.Revision==version)ClearPicks(t);
                return;
            }
            if(kind==23||kind==27){
                var batch=picks.Items.ToArray();
                ClearPicks(t);
                if(batch.Length!=0)await DragTerminalFile(t,epoch,bytes,true,false,batch,kind==27);
                return;
            }
            if(item!=null){
                int old=picks.Items.FindIndex(x=>x.Entry.Remote==item.Entry.Remote);
                if(old>=0)picks.Items.RemoveAt(old);
                else if(picks.Count<32)picks.Items.Add(item);
                else {Warn("一次最多選取 32 個項目，請分批下載。");return;}
                if(picks.Count>1)picks.Multiple=true;
            }
            if(picks.Count==0&&id==picks.Last)ClearPicks(t);
            else PaintPicks(t,id);
        }catch(Exception){
            // A non-file is an ordinary miss. Never promote a failed
            // lookup into an unverified download or a manual path prompt.
            if(version==picks.Revision&&id==picks.Last){
                if(picks.Count==0||kind==23||!current())ClearPicks(t);
                else PaintPicks(t,id);
            }
        }finally{
            if(picks.Tail==done.Task)picks.Tail=null;
            done.TrySetResult(true);
        }
    }
 }
}
