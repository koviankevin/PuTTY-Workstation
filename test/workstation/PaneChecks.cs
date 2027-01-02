using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    static void PaneChecks(Workspace a,Session t,Session sibling){
        foreach(string body in new[]{"ambiguous","1 2 %3 cmVs","1 2 %3 L2EvLi4vYg==","1 2 %3 Lw0=",
            "1 2 %3 L/8=","1 2 %3 Ly4=","1 2 %3 Lw==\nPW-PANE-1 4 5 %6 Lw==","1 2 %3 "+new string('A',5600)}){
            bool bad=false;
            try{PaneLocation.Decode(Encoding.ASCII.GetBytes("PW-PANE-1 "+body+"\n"));}
            catch(Exception){bad=true;}
            Check(bad,"reject invalid or ambiguous pane report");
        }
        Until(()=>Phase(t)==7&&!t.Files.Busy&&Sftp.Operation(t.Engine,Sftp.Ready).Single()==1,"foreground SSH shell ready before file click");
        var f=t.Files;int epoch=t.Epoch;
        Check(t.Target.PaneMode==0&&!f.Busy&&t==a.active,"pane tracking defaults off");
        var model="model_test.tflite";
        var cwd=PreviewRoot(t,epoch,model,null);
        Until(()=>cwd.IsCompleted,"one-shot preview directory over SSH");
        Check(cwd.Result=="/work/with space","one-shot shell path with space");
        Check(RemotePath(cwd.Result,model)=="/work/with space/"+model&&f.Directory=="."&&!f.Loaded,
              "file click resolves shell cwd without moving SFTP from home");
        var tmux=PreviewRoot(t,epoch,model,"/old-prompt");
        Until(()=>tmux.IsCompleted,"one-shot preview in tmux");
        Check(tmux.Result=="/work/測試"&&f.Directory==".","pane lookup independent of SFTP");
        var unknown=PreviewRoot(t,epoch,model,null);
        Until(()=>unknown.IsCompleted,"ambiguous preview reply");
        Check(unknown.Result==null&&f.Directory==".","no guessing on missing CWD");
        bool seen=false;
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=delegate{
            var dialog=a.w.OwnedWindows.Cast<System.Windows.Window>().FirstOrDefault(x=>x.IsVisible);
            if(dialog==null)return;
            var box=ChildrenOf<System.Windows.Controls.TextBox>(dialog).FirstOrDefault();
            seen=dialog.Title.EndsWith(model)&&box!=null&&box.Text.Contains("TFL3");
            timer.Stop();dialog.Close();
        };
        timer.Start();a.PickedFile(t,new FilePick{Name=model});
        Until(()=>!timer.IsEnabled,"preview window for clicked model");
        Check(seen&&f.Directory=="."&&!f.Loaded,"TFLite binary preview from foreground cwd keeps SFTP home");
        var raw=new byte[]{0,0,0,100,0,0,0,30,0,0,0,80,0,0,0,15};
        string point=DropPoint(raw);
        Check(point=="100 30 80 15","drop uses recorded release cell");
        raw[8]=255;Check(DropPoint(raw)==null,"scrollback or outside terminal needs explicit directory");
        raw[8]=0;raw[11]=100;Check(DropPoint(raw)==null,"right margin is outside the grid");
        var shellDrop=DropDirectory(t,epoch,point);
        Until(()=>shellDrop.IsCompleted,"resolve drop at shell prompt");
        Check(shellDrop.Result.Directory=="/work/with space"&&f.Directory=="."&&!f.Loaded,
              "terminal drop defaults to shell cwd and preserves unopened SFTP");
        var dropped=new[]{Path.GetFullPath("pane-second.txt")};
        File.WriteAllText(dropped[0],"drop fixture");
        var send=a.DropTransfer(t,epoch,dropped,DropTargets(shellDrop.Result.Directory,dropped),false);
        Until(()=>send.IsCompleted,"terminal upload to the resolved shell directory");
        send.GetAwaiter().GetResult();
        var missing=DropDirectory(t,epoch,point);
        Until(()=>missing.IsCompleted,"unbound upload lookup");
        Check(missing.Result.Directory==""&&!missing.Result.CanPaste,
              "unbound drop never guesses a target or pastes");
        foreach(int mode in new[]{1,2}){
            var serializer=new System.Xml.Serialization.XmlSerializer(typeof(Site));
            var saved=(Site)serializer.Deserialize(new StringReader("<Site><PaneMode>"+mode+"</PaneMode></Site>"));
            Check(saved.PaneMode==0&&!saved.Follow,"legacy directory preference starts at SFTP home "+mode);
        }
        var menu=new System.Windows.Controls.ContextMenu();
        a.PaneMenu(menu,t);
        var choices=menu.Items.Cast<System.Windows.Controls.MenuItem>().Select(item=>item.Header.ToString()).ToArray();
        var expected=new System.Collections.Generic.List<string>();
        if(t.Trail.Step(-1)!=null)expected.Add("上一個目錄    Alt+←");
        if(t.Trail.Step(1)!=null)expected.Add("下一個目錄    Alt+→");
        if(!String.IsNullOrEmpty(t.Target.User))expected.Add("最近開啟的檔案…");
        expected.Add("SFTP 登入家目錄");expected.Add("固定在目前 SFTP 目錄");
        Check(choices.SequenceEqual(expected),"directory menu shows only applicable history, SFTP home and pin");
        a.ToggleFiles(true);
        Until(()=>f.Loaded&&!f.Busy,"ordinary SFTP home");
        Check(f.Directory=="."&&f.Entries.Any(x=>x.Name=="readme.txt")&&!sibling.Files.Open,"home and other tabs independent");
        a.BrowseTo(t,"/large");
        Until(()=>!f.Busy,"large directory response");
        Check(f.Loaded&&!f.Error&&a.Entries.Items.Count==4500&&f.Entries.Last().Name=="file4499.txt",
              "full SFTP listing beyond 4096 entries");
        a.Entries.ScrollIntoView(a.Entries.Items[4499]);Pump(230);
        Check(a.Entries.ItemContainerGenerator.ContainerFromIndex(4499)!=null&&
              a.Entries.ItemContainerGenerator.ContainerFromIndex(0)==null,"large listing virtualizes rows");
        a.BrowseTo(t,"/work/with space");
        Until(()=>!f.Busy&&f.Directory=="/work/with space","manual SFTP path");
        Check(f.Entries.Any(x=>x.Name=="readme.txt"),"manual path contains files");
        a.HistoryMove(t,-1);
        Until(()=>!f.Busy&&f.Directory=="/large","previous SFTP directory");
        a.BrowseTo(t,"./missing");Until(()=>!f.Busy,"history failed request");
        Check(f.Error&&t.Trail.Step(1)=="/work/with space","missing directory retains forward history");
        a.HistoryMove(t,1);
        Until(()=>!f.Busy&&f.Directory=="/work/with space","next SFTP directory");
        t.Target.PaneMode=3;
        var paneDrop=DropDirectory(t,epoch,point);
        Until(()=>paneDrop.IsCompleted,"resolve inactive drop target");
        Check(paneDrop.Result.Directory=="/work/測試"&&f.Directory=="/work/with space"&&!paneDrop.Result.CanPaste,
              "inactive drop wins over pinned SFTP without sending keystrokes");
        var right=a.DropTransfer(t,epoch,dropped,DropTargets(paneDrop.Result.Directory,dropped),false,paneDrop.Result.Pane);
        Until(()=>right.IsCompleted,"upload to inactive pane");right.GetAwaiter().GetResult();
        string tree=Directory.CreateDirectory("mixed 資料夾").FullName;
        Directory.CreateDirectory(Path.Combine(tree,"nested","empty"));
        File.WriteAllText(Path.Combine(tree,"nested","中文.txt"),"mixed payload");
        File.WriteAllBytes(Path.Combine(tree,".hidden"),new byte[0]);
        string loose=Path.GetFullPath("mixed.txt");
        File.WriteAllText(loose,"loose file");
        var mixed=new[]{tree,loose,Directory.CreateDirectory("mixed-empty").FullName};
        var roots=DropTargets(paneDrop.Result.Directory,mixed);
        Check(roots.Length==3&&roots.All(x=>x.StartsWith("/work/測試/mixed"))&&
              InsertPaths(roots)=="'/work/測試/mixed 資料夾' '/work/測試/mixed.txt' '/work/測試/mixed-empty'",
              "mixed terminal drop quotes only its top-level paths");
        var meter=new DropProgress(t,epoch);
        var batch=a.DropTransfer(t,epoch,mixed,roots,false,paneDrop.Result.Pane,meter);
        Until(()=>batch.IsCompleted,"recursive mixed upload to inactive pane");batch.GetAwaiter().GetResult();
        Check(meter.Percent==100&&meter.Bytes==23&&!f.Busy&&!f.Transferring&&f.Directory=="/work/with space",
              "batch reports aggregate length, releases bridge and preserves pinned browser");
        File.WriteAllText(loose,"do not replace");
        var collision=a.DropTransfer(t,epoch,mixed,roots,false,paneDrop.Result.Pane);
        Until(()=>collision.IsCompleted,"stop on directory collision");
        Check(collision.IsFaulted&&collision.Exception.GetBaseException() is IOException&&!f.Busy&&f.Error,
              "existing root is never merged or overwritten");
        var clash=a.DropTransfer(t,epoch,new[]{loose},new[]{roots[1]},false,paneDrop.Result.Pane);
        Until(()=>clash.IsCompleted,"stop on file collision");
        Check(clash.IsFaulted&&clash.Exception.GetBaseException() is IOException&&!f.Busy,
              "mixed upload files keep exclusive create semantics");
        var plan=new System.Collections.Generic.List<RemoteEntry>();
        LocalBranch(t,tree,roots[0],plan,0,meter);
        bool cancelled=false;f.Cancel=true;
        try{TransferTree(t,plan,null,meter);}catch(OperationCanceledException){cancelled=true;}
        finally{f.Cancel=false;}
        Check(cancelled,"cancel after scanning prevents first write");
        bool stale=false;
        try{LocalBranch(t,tree,roots[0],plan,0,new DropProgress(t,epoch-1));}catch(OperationCanceledException){stale=true;}
        Check(stale,"stale connection cannot resume upload on a new tab engine");
        var focused=DropDirectory(t,epoch,point);
        Until(()=>focused.IsCompleted,"resolve focused pane");
        Check(focused.Result.CanPaste&&focused.Result.Pane.Identity=="230 501 %7","focused pane allows insertion");
        var changed=focused.Result.Pane.StillActive(t);
        Until(()=>changed.IsCompleted,"verify focus after upload");
        Check(!changed.Result,"same directory in another pane cannot receive pasted path");
        var ambiguous=DropDirectory(t,epoch,point);
        Until(()=>ambiguous.IsCompleted,"ambiguous upload lookup");
        Check(ambiguous.Result.Directory==""&&!ambiguous.Result.CanPaste&&ambiguous.Result.Label.Contains("無法確認"),
              "ambiguous lookup requires manual entry even with a pinned directory");
        var pinned=DropDirectory(t,epoch,point);
        Until(()=>pinned.IsCompleted,"plain shell with pin");
        Check(pinned.Result.Directory==f.Directory&&!f.Busy,"ordinary shell still honors fixed SFTP");
        Check(new Site().FollowImage&&!new Site{FixedImageDir=true}.FollowImage&&
            !new Site{ImageDir="/images"}.FollowImage,"image directory preferences preserve fixed and custom paths");
        string filename="putty-"+new string('d',32)+".png";
        Check(PictureName("/"+filename)&&PictureName("/中文 dir/"+filename)&&!PictureName("/a/../"+filename)&&
            !PictureName("/x/unrelated.png"),"only generated image names in valid absolute directories");
        t.Target.PaneMode=0;
        File.WriteAllBytes("pane-upload.txt",Encoding.ASCII.GetBytes("pane test"));
        var paths=new[]{Path.GetFullPath("pane-upload.txt")};
        var upload=a.DropTransfer(t,epoch,paths,DropTargets(f.Directory,paths),false);
        Until(()=>upload.IsCompleted,"upload to selected SFTP directory");upload.GetAwaiter().GetResult();
        var preview=PeekBytes(t,RemotePath(f.Directory,"pane-upload.txt"),9,128);
        Check(Encoding.ASCII.GetString(preview)=="pane test","read uploaded file in selected directory");
        a.ToggleFiles(false);
    }
 }
}
