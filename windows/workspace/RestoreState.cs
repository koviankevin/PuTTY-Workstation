using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    // The separate lock survives atomic replacement of the data. A second
    // instance must never offer a workspace that is still in use.
    internal sealed class LocalRecord : IDisposable {
        readonly FileStream held;
        readonly byte[] purpose;
        internal readonly string FileName;
        internal LocalRecord(string type,string file=null){
            var dir=Path.Combine(HomePath,type);Directory.CreateDirectory(dir);
            FileName=file??Path.Combine(dir,Guid.NewGuid().ToString("N")+".dat");
            purpose=Encoding.UTF8.GetBytes("PuTTY Workstation "+type+" 1 "+Path.GetFileName(FileName));
            held=new FileStream(FileName+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
        }
        internal void Write<T>(T value){
            var input=Serialize(value);
            if(input.Length>4194304)throw new IOException("復原資料過大。");
            Atomic(FileName,ProtectedData.Protect(input,purpose,DataProtectionScope.CurrentUser));
        }
        internal T Read<T>(){
            var f=new FileInfo(FileName);
            if(!f.Exists||f.Length>4300000||(f.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            return Deserialize<T>(ProtectedData.Unprotect(File.ReadAllBytes(FileName),purpose,DataProtectionScope.CurrentUser));
        }
        internal void Delete(){File.Delete(FileName);}
        public void Dispose(){held.Dispose();}
        internal static string[] List(string type){
            try{
                var dir=Path.Combine(HomePath,type);
                if(Directory.Exists(dir))return Directory.EnumerateFiles(dir,"*.dat")
                    .Where(x=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(x),@"\A[a-f0-9]{32}\.dat\z"))
                    .OrderByDescending(File.GetLastWriteTimeUtc).Take(256).ToArray();
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return new string[0];
        }
    }
    const string CrashDir="Snapshots";
    static LocalRecord snapshot;
    static DispatcherTimer checkpoint;
    static bool snapshotWarning;
    static string lastLayout;
    static bool HasSnapshot(){
        return LocalRecord.List(CrashDir).Any(x=>snapshot==null||snapshot.FileName!=x);
    }
    static void SnapshotTick(){
        if(locked||windows.Any(x=>x.saving))return;
        try{
            var live=windows.Where(v=>!v.closing&&v.tabs.Any(t=>!t.Target.NativeConfig)).ToList();
            if(live.Count==0){FinishRecovery();return;}
            var items=live.Select(v=>v.Current(false)).ToList();Validate(items);
            var sessions=live.Select(v=>v.tabs.Where(t=>!t.Target.NativeConfig).ToList()).ToArray();
            string mark;
            using(var bytes=new MemoryStream()){
                var settings=Serialize(items);bytes.Write(settings,0,settings.Length);
                foreach(var group in sessions)foreach(var tab in group){
                    var state=CapturePlan(tab);state.Rules.Clear();var more=Serialize(state);bytes.Write(more,0,more.Length);
                }
                mark=FileTask.Hash(bytes);
            }
            if(mark==lastLayout)return;
            for(int i=0;i<items.Count;i++)items[i].Context=PackContext(sessions[i]);
            Validate(items);
            if(snapshot==null)snapshot=new LocalRecord(CrashDir);
            snapshot.Write(items);lastLayout=mark;snapshotWarning=false;
        }catch(Exception){
            if(!snapshotWarning)RecordNotice("無法更新工作區快照","請檢查儲存位置、站台或工作區大小。",null);
            snapshotWarning=true;
        }
    }
    static void FinishRecovery(){
        if(snapshot==null)return;
        try{snapshot.Delete();}catch(IOException){}catch(UnauthorizedAccessException){}
        snapshot.Dispose();snapshot=null;lastLayout=null;
    }
    bool OfferSnapshot(){
        if(locked||closing)return false;
        foreach(string path in LocalRecord.List(CrashDir)){
            LocalRecord item;
            try{item=new LocalRecord(CrashDir,path);}catch(IOException){continue;}catch(UnauthorizedAccessException){continue;}
            using(item){
                try{
                    var group=item.Read<List<WindowLayout>>();
                    ResolveLayouts(group,false);
                    var message="上次未正常結束   ·   "+File.GetLastWriteTime(path).ToString("g")+
                        "\n還原以下工作區並重新登入？\n「否」刪除此快照，「取消」稍後從快速搜尋找回。\n\n"+DescribeRestore(group);
                    if(group.Any(x=>x.Tabs.Any(s=>s.Linked)))message+=NativeNotice;
                    var result=MessageBox.Show(w,message,"找回工作區",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                    if(locked||result==MessageBoxResult.Cancel)return true;
                    if(result==MessageBoxResult.Yes){
                        ApplyLayouts(group);
                        SnapshotTick();
                        if(snapshotWarning)return true;
                    }
                    item.Delete();return true;
                }catch(Exception){
                    if(Ask("無法讀取異常關閉的工作區，站台可能已刪除或資料損壞。移除此快照？")){
                        try{item.Delete();}catch(Exception){Warn("無法移除這份快照。");}
                    }
                    return true;
                }
            }
        }
        return false;
    }
    void StartRecovery(){
        checkpoint=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        checkpoint.Tick+=delegate{SnapshotTick();checkpoint.Interval=TimeSpan.FromSeconds(10);};
        checkpoint.Start();
        w.Dispatcher.BeginInvoke(new Action(delegate{
            if(locked||closing||tabs.Count!=0||!w.IsVisible)return;
            if(!OfferSnapshot()&&options.Resume&&File.Exists(db.LayoutPath))Restore();
        }),DispatcherPriority.ApplicationIdle);
    }
 }
}
