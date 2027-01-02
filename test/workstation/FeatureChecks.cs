// TEST_BUILD only. Shell and SFTP fixtures on isolated loopback sessions.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Workstation {
 internal partial class Workspace {
    static void PanelCheck(Workspace a,string title,Action start,Func<Window,bool> inspect){
        var time=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        var until=DateTime.UtcNow.AddSeconds(12);
        Exception fail=null;bool done=false;
        time.Tick+=delegate{
            var d=a.w.OwnedWindows.Cast<Window>().FirstOrDefault(v=>v.IsVisible&&v.Title==title);
            if(d==null)return;
            time.Stop();
            try{
                if(DateTime.UtcNow>until)throw new Exception("Timed out "+title+" "+String.Join(" ",ChildrenOf<TextBlock>(d).Take(14).Select(x=>x.Text)));
                done=inspect(d);
            }catch(Exception ex){fail=ex;}
            if(fail!=null||done)d.Close();else time.Start();
        };
        time.Start();start();time.Stop();
        if(fail!=null)throw fail;
        Check(done,"open and close "+title);
    }
    static void Checks19(Workspace a,Session first){
        var layout=new WindowLayout{Width=960,Height=620,OffsetX=120,OffsetY=40,Left=-1800,Top=230};
        Check(FitLayout(layout,new Rect(-1600,0,1600,900),true).Left==-1480,"restore negative-coordinate second screen");
        Check(FitLayout(layout,new Rect(0,0,800,600),false)==new Rect(0,0,800,600),"unplugged monitor clamped to primary work area");
        Check(!LocalUpdateSource(@"\\example.invalid\share",new string('a',64)),"refuse network update path before probing");
        var site=first.Target.Copy();site.RemoteKeys="AGJE";site.KeyMap="65=117;74=118;80=120";site.LineGap=6;site.Theme=5;site.Check();
        Check(site.KeyMap=="74=118;80=120"&&site.RemoteKeys=="JE","retired bindings removed, inbox mappings preserved");
        site.LineGap=7;bool rejected=false;
        try{site.Check();}catch(ArgumentException){rejected=true;}
        Check(rejected,"reject out-of-range line spacing");
        muted=true;first.NotifyOnce=true;
        File.WriteAllText("mouse-start","yes");
        Until(()=>File.Exists("mouse-on"),"SSH enables mouse reporting");Pump(200);
        Stroke(first,123,88,true,true);Pump(100);
        Check(!first.NotifyOnce&&Unread==1&&inbox[0].Title=="終端響鈴"&&inbox[0].Tab==first,
              "SSH bell records one notification and consumes one-shot setting");
        inbox.Clear();muted=false;MarkNotices();
        Check(first.RemotePriority&&a.w.Title.Contains("遠端按鍵"),"remote priority from terminal");
        Stroke(first,'V',47,true);Pump(150);
        SendMessage(first.Handle,0x201,new IntPtr(9),new IntPtr(0x00300030));
        SendMessage(first.Handle,0x202,new IntPtr(8),new IntPtr(0x00300030));
        Pump(100);
        Stroke(first,123,88,true,true);Pump(100);
        Check(!first.RemotePriority,"restore shortcuts with F12 chord");
        a.SwitchInput(first,false);Pump(120);
        Check(first.LocalMouse,"local mouse priority on");
        var wheel=new IntPtr(120<<16);
        SendMessage(first.Handle,0x20a,wheel,new IntPtr(0x00b000b0));
        SendMessage(first.Handle,0x201,new IntPtr(1),new IntPtr(0x00300030));
        SendMessage(first.Handle,0x202,IntPtr.Zero,new IntPtr(0x00300030));
        File.WriteAllText("local-done","yes");
        Until(()=>File.Exists("local-ok"),"local clicks and scroll not sent");
        a.SwitchInput(first,false);Pump(120);
        SendMessage(first.Handle,0x20a,wheel,new IntPtr(0x00b000b0));
        Until(()=>File.Exists("mouse-off"),"wheel reporting restored");Pump(150);
        double left=a.w.Left,top=a.w.Top,width=a.w.ActualWidth;
        for(int i=0;i<6;i++){
            SendMessage(first.Handle,0x20a,new IntPtr((120<<16)|8),IntPtr.Zero);
            SendMessage(first.Handle,0x2e0,new IntPtr(144|(144<<16)),IntPtr.Zero);
            SendMessage(first.Handle,0x2e3,IntPtr.Zero,IntPtr.Zero);
            Terminal.Control(first,3,0);
        }
        Pump(240);
        Check(a.w.Left==left&&a.w.Top==top&&a.w.ActualWidth==width,"zoom and simulated 144 DPI do not reposition host");
        var parent=new System.Windows.Interop.WindowInteropHelper(a.w).Handle;
        SendMessage(parent,0x218,new IntPtr(18),IntPtr.Zero);
        Check(a.lastWake!=default(DateTime),"automatic resume routed");
        DateTime wake=a.lastWake;a.Wake();
        Check(a.lastWake==wake,"coalesce wake / network-change notifications");
    }
    static void Checks18(Workspace a,Session first){
        var endpoint=first.Target.Copy();
        var tagged=endpoint.Copy();tagged.RouteId="|fixture@relay:22";
        Check(endpoint.LoginId!=tagged.LoginId,"routes keep endpoint identities separate");endpoint.Name="end";endpoint.Via="near";
        var near=endpoint.Copy();near.Name="near";near.Via="far";
        var far=endpoint.Copy();far.Name="far";far.Via="";
        var sites=new[]{endpoint,near,far};
        Check(Route(endpoint,sites).SequenceEqual(new[]{near,far}),"route order two jump hosts");
        far.Via="end";bool refused=false;
        try{Route(endpoint,sites);}catch(IOException){refused=true;}
        Check(refused,"jump cycle rejected");
        refused=false;
        try{Chords("80=120;69=120");}catch(IOException){refused=true;}
        Check(refused&&!LegalKey(512+'V')&&!LegalKey('A'),"duplicate and reserved key protection");
        Check(Chords("80=120")[80]==120&&KeyText(120)=="F9","remap key");
        Check(DataTree("a.json","{\"key\":[true,2]}").Items.Count==1&&DataTree("a.yml","name:\n  tag: test").Items.Count==1,"JSON and indentation trees");
        Check(Chart("a.csv","x,y\n1,20\n2,30\n3,22\n")!=null&&Chart("t.vcd","$var wire 1 ! clk $end\n#0\n0!\n#10\n1!\n#20\n0!")!=null,"CSV and VCD chart");
        Check(Vector("<svg><circle cx='5' cy='5' r='2' fill='#996677'/></svg>")!=null,"safe SVG geometry");
        refused=false;try{Vector("<!DOCTYPE svg><svg/>");}catch(System.Xml.XmlException){refused=true;}
        Check(refused,"SVG DTD rejected");
        refused=false;try{Vector("<svg><image href='file:///unavailable'/></svg>");}catch(IOException){refused=true;}
        Check(refused,"SVG external resources rejected");
        Check(HexDump(new byte[]{0,10,65,255}).Contains("00 0A 41 FF"),"binary preview");
        using(var ms=new MemoryStream()){
            using(var z=new System.IO.Compression.ZipArchive(ms,System.IO.Compression.ZipArchiveMode.Create,true))z.CreateEntry("../read-only.txt");
            Check(ArchiveList("a.zip",ms.ToArray()).Contains("../read-only.txt")&&!File.Exists("../read-only.txt"),"archive display without extraction");
        }
        byte[] tar=new byte[1024];Encoding.ASCII.GetBytes("report").CopyTo(tar,0);tar[124]=48;
        Check(ArchiveList("a.tar",tar).Contains("report"),"tar bounded metadata");
        Check(!ValidRelease(tar,new byte[384]),"release rejects invalid detached signature");
        PanelCheck(a,"自訂站台快捷鍵",()=>a.Customize(a.w,first.Target,false),d=>{Screen(d,"keymap");return true;});
        PanelCheck(a,"資料預覽   ·   logic.vcd",()=>a.ShowFormat(a.w,"logic.vcd",
            "$var wire 1 ! clk $end\n$var wire 1 & ready $end\n$var wire 1 % valid $end\n#0\n0!\n0&\n0%\n#10\n1!\n1%\n#20\n0!\n1&\n#30\n1!\n#40\n0!\n0%\n#50\n1!\n0&\n#60\n0!\n#70\n1!\n1%\n#80\n0!"),d=>{Screen(d,"vcd");return true;});
        muted=true;first.Target.Notify=true;first.Recording=true;
        Sftp.Operation(first.Engine,37,".","1");
        File.WriteAllText("recording","1");
        Until(()=>File.Exists("recorded"),"native OSC marker stream");
        Pump(260);
        var current=CollectContext(first,Sftp.Operation(first.Engine,35));
        Check(current=="/work/with space","OSC 7 directory "+current);
        Check(first.Blocks.Count==1&&first.Blocks[0].Output.Contains("sample")&&first.Blocks[0].Status==2&&first.Blocks[0].Elapsed==31&&first.Blocks[0].Command=="make test","native command transcript and duration");
        Check(Unread==1&&inbox[0].Title=="長指令完成"&&inbox[0].Text.Contains("31 秒")&&inbox[0].Tab==first,
              "long command marker from SSH records a notice with the source");
        inbox.Clear();muted=false;first.Target.Notify=false;first.LastAlert=DateTime.MinValue;MarkNotices();
        Sftp.Operation(first.Engine,37,".","0");first.Recording=false;
        PanelCheck(a,"Shell 整合",()=>a.Timeline(a.w,first),d=>{
            ChildrenOf<Expander>(d).Single().IsExpanded=true;Screen(d,"timeline");return true;
        });first.Blocks.Clear();
        first.Target.Follow=true;first.NextContext=DateTime.MinValue;a.ContextTick(first);
        Until(()=>first.Cwd=="/work/with space"&&!first.Files.Busy,"follow shell OSC 7 over SSH");
        Check(ProjectRoot(first)==first.Files.Directory&&first.Files.Directory=="/work/with space","SFTP and project root agree");
        first.Target.Follow=false;first.Cwd=null;first.Files.Directory=".";
    }
    static void ContinuityChecks(Workspace a,Session first,Session second){
        var test=first.Target.Copy();test.RemoteKeys="GE#";test.Check();
        Check(Reserved(test,'E')&&Reserved(test,1)&&!Reserved(test,'A')&&!test.RemoteKeys.Contains("G"),"legacy pass-through retains SFTP");
        Check(CurrentMap("71=120;80=121")=="80=121"&&!Chords("").ContainsKey('G'),"drop old shortcut without resetting others");
        Check(NativeKeys(new Site()).Contains("3:74:74")&&NativeKeys(new Site{KeyMap="74=118"}).Contains("0:118:74")&&
              !NativeKeys(new Site{RemoteKeys="J"}).Contains("3:74:74"),"default, remapped and passed-through inbox keys");
        PanelCheck(a,"快捷鍵一覽",()=>a.KeyGuide(a.w,test,false),d=>{
            Check(ChildrenOf<CheckBox>(d).Any(x=>x.Content.ToString().Contains("通知中心")),"shortcut guide retains inbox");
            Screen(d,"shortcuts");var box=ChildrenOf<TextBox>(d).Single();box.Text="SFTP";
            Check(ChildrenOf<CheckBox>(d).Count(x=>x.Visibility==Visibility.Visible)==1,"filter shortcut guide");
            return true;
        });
        Check(TokenKind("abc0123")==""&&TokenKind("pid:351")=="process"&&TokenKind("192.0.2.1:8080")=="port"&&
              TokenKind("127.0.0.1:99999")==""&&TokenKind("core.sv:12")=="","smart token classifier");
        Check(BlockOutput("PW+abcdef123456\r\nhello\r\nPW-abcdef123456 2 7s\r\n").Contains("hello")&&
            BlockOutput("PW+abcdef123456\nabc\nPW-abcdef123457 2 7s\n")=="","command status boundaries");
        Check(WrapCommand("echo 'x'","abcdef123456").Contains("'\\''"),"literal Bash command wrapper");
        Check(MatchingLines("first\nTest A\nTest B\n", "test").Length==2,"history search lines");
        PanelCheck(a,"指令區塊",()=>a.CommandBlocks(first),d=>{Screen(d,"blocks");return true;});
        PanelCheck(a,"已貼圖片",()=>a.ImageShelf(first),d=>true);
        var matches=new List<JumpResult>();
        var scan=a.ScanContents(first,"SSH local",matches);
        Until(()=>scan.IsCompleted,"search local terminal only");
        Check(matches.Any(r=>r.Type=="終端"),"search terminal result");
        byte[] payload=new byte[1048909];new Random(17).NextBytes(payload);
        var file=Path.GetFullPath("queue17.bin");File.WriteAllBytes(file,payload);
        var upload=new FileTask{Source=file,To=first,Dest="./queue17.bin",Pause=true};
        Sftp.Image(first.Engine,"./"+upload.Part,payload.Take(262144).ToArray(),null);
        EnqueueFile(upload);
        Pump(320);Check(!upload.Running&&!upload.Done&&upload.Pause,"paused job never starts");
        var relay=new FileTask{From=first,Source="./queue17.bin",To=second,Dest="./relay17.bin",Pause=true};
        EnqueueFile(relay);
        var path=Path.GetFullPath("queue17-return.bin");
        var download=new FileTask{From=second,Source="./relay17.bin",Dest=path,Pause=true};
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path),download.Part),payload.Take(61532).ToArray());
        EnqueueFile(download);
        foreach(var job in queue.ToArray()){
            job.Pause=false;
            Until(()=>job.Done||job.Failed,"queued SFTP transfer");
            Check(job.Done&&!job.Failed,"verified SFTP "+job.Progress);
        }
        Check(File.ReadAllBytes(path).SequenceEqual(payload),"resumed relay download identical");
        Check(download.ResumedAt==61532&&upload.ResumedAt==262144,"exact bidirectional resume offsets");
        var verify=VerifyFile(download);
        Until(()=>verify.IsCompleted,"verify completed transfer on demand");
        verify.GetAwaiter().GetResult();
        Check(download.Progress.Contains("兩端已驗證"),"digest on both endpoints");
        var mutation=(byte[])payload.Clone();mutation[0]^=1;
        File.WriteAllBytes(path,mutation);
        verify=VerifyFile(download);
        Until(()=>verify.IsCompleted,"check a changed destination");
        Check(verify.IsFaulted&&verify.Exception.GetBaseException().Message.Contains("目的檔")&&
              File.ReadAllBytes(path).SequenceEqual(mutation),"same length mismatch reported without rewriting");
        File.WriteAllBytes(path,payload);
        Sftp.Image(first.Engine,"./retry16.bin",payload,null);
        var retry=new FileTask{From=first,Source="./retry16.bin",Dest=Path.GetFullPath("retry16.bin")};
        EnqueueFile(retry);
        Until(()=>retry.Done||retry.Failed,"scheduled retry after interrupted frame");
        Check(retry.Done&&retry.Retries==1&&retry.ResumedAt>0&&File.ReadAllBytes(retry.Dest).SequenceEqual(payload),
              "one transient failure resumed and verified "+retry.Progress);
        var corrupt=new FileTask{From=first,Source=retry.Source,Dest=Path.GetFullPath("recover16.bin")};
        File.WriteAllBytes(corrupt.Part,mutation.Take(20000).ToArray());EnqueueFile(corrupt);
        Until(()=>corrupt.Failed||corrupt.Done,"altered partial stopped");
        Check(corrupt.Failed&&corrupt.Retries==0&&!File.Exists(corrupt.Dest),"bad prefix never published or retried");
        string receipt=corrupt.Lease.Name;
        corrupt.Release(false);queue.Remove(corrupt);
        var cipher=File.ReadAllBytes(receipt);
        Check(!Encoding.UTF8.GetString(cipher).Contains("recover16.bin"),"encrypted receipt does not reveal local name");
        FileTask recovered;
        using(var f=new FileStream(receipt,FileMode.Open,FileAccess.Read,FileShare.None)){
            var restored=Receipt.Read(f);
            recovered=restored.Bind(first);
            Check(recovered.From==first&&recovered.To==null&&recovered.Digest==retry.Digest&&recovered.Part==corrupt.Part,
                  "recovered exact endpoint, original digest and part");
            restored.From+="wrong";bool denied=false;
            try{restored.Bind(first);}catch(IOException){denied=true;}
            Check(denied,"different endpoint cannot take over pending transfer");
        }
        cipher[cipher.Length/2]^=1;File.WriteAllBytes(receipt,cipher);
        bool tampered=false;
        try{using(var f=File.OpenRead(receipt))Receipt.Read(f);}catch(System.Security.Cryptography.CryptographicException){tampered=true;}
        Check(tampered,"modified receipt rejected");cipher[cipher.Length/2]^=1;File.WriteAllBytes(receipt,cipher);
        File.WriteAllBytes(recovered.Part,payload.Take(20000).ToArray());
        recovered.Lease=new FileStream(receipt,FileMode.Open,FileAccess.Read,FileShare.None);
        EnqueueFile(recovered);
        Until(()=>recovered.Failed||recovered.Done,"recovered queue job finished");
        Check(recovered.Done&&recovered.ResumedAt==20000&&!File.Exists(receipt)&&File.ReadAllBytes(recovered.Dest).SequenceEqual(payload),
              "released receipt only after verified publication");
        var budget=new FileTask{From=first,Source=retry.Source,Dest=path,Pause=true};
        EnqueueFile(budget);budget.RetryLater(new RetryTransfer("pause"));
        Check(budget.Pause&&budget.Retries==0,"explicit pause has no scheduled retry");
        budget.Pause=false;
        for(int j=0;j<4;j++)budget.RetryLater(new RetryTransfer("timeout"));
        Check(budget.Retries==3&&budget.Failed,"three retries then manual intervention");budget.Release(true);queue.Remove(budget);
        PanelCheck(a,"傳輸佇列",()=>a.QueuePanel(first),d=>{Screen(d,"queue");return true;});
        queue.Clear();
        var local=Directory.CreateDirectory("compare17");File.WriteAllBytes(Path.Combine(local.FullName,"sample"),payload);
        var compare=CompareFolder(local.FullName,new List<RemoteEntry>{new RemoteEntry{Name="sample",Size=1},new RemoteEntry{Name="other"}});
        Check(compare.Contains("大小不同")&&compare.Contains("遠端限定"),"folder size and missing files");
    }
    static void Workbench23Checks(Session t){
        var item=new JumpResult{Type="工具",Title="SFTP 檔案總管",Keywords="files",Id=LocalId("test files")};
        Check(JumpScore(item,new[]{"sfp","檔管"})>0&&JumpScore(item,new[]{"檔案","xyz"})<0,"palette fuzzy and multi-term matching");
        Check(WordScore("tmux","tmux")>WordScore("tmux","tx")&&WordScore("X","")>=0,"palette exact over fuzzy");
        var usage=new Usage();usage.Record(item,false);usage.Record(item,false);
        var count=usage.Get(item).Count;usage.Record(item,true);
        Check(new Usage().Get(item).Pin&&count==2&&usage.Rank(item,DateTime.UtcNow.Ticks)>1000,"palette pin, usage and persisted ranking");
        HistoryWrite("JumpUsage",null,new JumpUse[0]);
        var keys=Chords("");
        Check(ChordOwner(keys,'J',keys['P'])=='P',"shortcut conflicts identify owner");
        ApplyChord(keys,'J',keys['P']);
        Check(keys['P']==768+'J'&&keys['J']==768+'P',"shortcut exchange retains distinct bindings");
        ApplyChord(keys,'J',Chords("")['J']);
        Check(keys['P']==768+'P'&&keys['J']==768+'J',"per-command reset restores swapped bindings");
        Check(!EditableItem(new RemoteEntry{Name="image.PNG"})&&!EditableItem(new RemoteEntry{Name="folder",Folder=true})&&
            EditableItem(new RemoteEntry{Name="test.c"})&&!EditableItem(new RemoteEntry{Name="net.tflite"}),"selection menu omits editing non-text entries");
        var trail=new DirectoryTrail();trail.Accept(".",0);trail.Accept("./dir",0);trail.Accept("./sub",0);
        Check(trail.Step(-1)=="./dir"&&trail.Step(1)==null&&trail.Step(0)=="./sub","directory lookup alone leaves history intact");
        trail.Accept("./dir",-1);trail.Accept("./dir",0);
        Check(trail.Step(1)=="./sub"&&trail.Step(-1)==".","history forward survives reload");
        trail.Accept("./other",0);Check(trail.Step(1)==null,"new path clears forward branch");
        for(int i=0;i<123;i++)trail.Accept("./"+i,0);
        Check(trail.Step(-79)=="./43"&&trail.Step(-80)==null,"directory history bound");
        var profile=new FolderProfile{Root="/home/app",Words="panic, BUG",Mappings="/src => /home/app"};
        var child=new FolderProfile{Root="/home/app/sub"};
        var all=new[]{profile,child};
        Check(BestProfile(all,"/home/app/sub/dir")==child&&BestProfile(all,"/home/app")==profile&&
            BestProfile(all,"/home/apple")==null&&BestProfile(all,"/home/app/../other")==null,"profile longest path and component boundary");
        Check(LogTerms(" A， a,b ").SequenceEqual(new[]{"A","b"}),"project log defaults reject duplicate terms");
        try{
            StoreProfile(t,profile,false);StoreProfile(t,child,false);
            var saved=HistoryRead<FolderProfile>("FolderProfiles",t);
            Check(saved.Length==2&&BestProfile(saved,"/home/app/out").Words==profile.Words,"protected project settings");
            StoreProfile(t,child,true);
            Check(HistoryRead<FolderProfile>("FolderProfiles",t).Length==1,"remove one project");
            var rule=new BuildRule{Seconds=60,Contains="make",Condition=1,Keep=true};
            var job=new CommandEntry{Command="make private",Status=2,Elapsed=14,Output="private output\nsrc.c:42: error: missing\n"};
            var a=Summarize(job,rule);
            Check(rule.Matches(job)&&!rule.Accept(job)&&a.Errors==1&&!a.Diagnostics.Contains("private"),"build summary independent of alert threshold, no command or raw output");
            job.Output="src.c:8: warning: fixed";var b=Summarize(job,rule);
            a.Snapshot=b.Snapshot="SHA-256";a.Versions=new[]{new string('a',64)+" /app/out file"};
            b.Versions=new[]{new string('b',64)+" /app/out file"};
            StoreBuild(t,a,false);StoreBuild(t,b,false);
            var records=HistoryRead<BuildStamp>("BuildHistory",t);
            string report=BuildReport(records[0],records[1]);
            Check(report.Contains("已更新    /app/out file")&&report.Contains("新增    1")&&report.Contains("已解決    1"),"historical artifact and diagnostic comparison");
            HistoryWrite("BuildHistory",t,new BuildStamp[0]);StoreBuild(t,b,true);
            Check(HistoryRead<BuildStamp>("BuildHistory",t).Length==0,"late fingerprint cannot re-create cleared history");
        }finally{
            HistoryWrite("FolderProfiles",t,new FolderProfile[0]);HistoryWrite("BuildHistory",t,new BuildStamp[0]);
        }
        var stamp=DateTime.Now;
        var n=new Notice{Title="work",Origin="site",When=stamp,Text="note",Read=true};
        var next=new Notice{Title="work",Origin="site",When=stamp.AddSeconds(30)};
        Check(Groupable(n,next),"notices coalesce within 30 seconds");
        next.Origin="other";Check(!Groupable(n,next),"notices never merge across sites");
        next.Origin=n.Origin;next.When=stamp.AddSeconds(31);Check(!Groupable(n,next),"notification groups expire");
        var roundtrip=Deserialize<SavedNotice[]>(Serialize(new[]{Summary(n)})).Single();
        Check(roundtrip.Text=="note"&&roundtrip.Read,"notification history retains summaries and status");
    }
    static void Workbench22Checks(Session t){
        // Synthetic single-operator FlatBuffers. The second input is reshaped
        // and includes a scale, a signed zero point and a quantized dimension.
        var first=Convert.FromBase64String("GAAAAFRGTDMAAA4AFAAQAAgADAAAAAQADgAAABAAAAAcAAAAOAAAAAMAAAABAAAACAAAAAQABAAEAAAAAQAAABAAAAAMAAwABwAAAAAACAAMAAAAAAAAExMAAAABAAAAFAAAAAAADgAYABQACAAEABAADAAOAAAASAAAAEwAAAAMAAAAHAAAAEgAAAANAAAAUUFfZmxvYXRfcmVsdQAAAAEAAAAQAAAAAAAKAAwAAAAIAAQACgAAAAgAAAAMAAAAAQAAAAEAAAABAAAAAAAAAAIAAAA8AAAABAAAANj///8IAAAAEAAAAAIAAAABAAAABAAAAAoAAABzYW1wbGVfb3V0AAAMAAwABAAAAAAACAAMAAAACAAAABAAAAACAAAAAQAAAAQAAAAJAAAAc2FtcGxlX2luAAAA");
        var second=Convert.FromBase64String("GAAAAFRGTDMAAA4AFAAQAAgADAAAAAQADgAAABAAAAAcAAAAOAAAAAMAAAABAAAACAAAAAQABAAEAAAAAQAAABAAAAAMAAwABwAAAAAACAAMAAAAAAAAExMAAAABAAAAFAAAAAAADgAYABQACAAEABAADAAOAAAASAAAAEwAAAAMAAAAHAAAAEgAAAANAAAAUUFfZmxvYXRfcmVsdQAAAAEAAAAQAAAAAAAKAAwAAAAIAAQACgAAAAgAAAAMAAAAAQAAAAEAAAABAAAAAAAAAAIAAAB0AAAABAAAANj///8IAAAAEAAAAAIAAAABAAAABAAAAAoAAABzYW1wbGVfb3V0AAAMAAwABAAAAAAACAAMAAAACAAAABAAAAACAAAAAQAAAAQAAAAJAAAAc2FtcGxlX2luAAAAAAAOABQABAAIAAAADAAQAA4AAAAQAAAACQAAABQAAAA0AAAAAgAAAAEAAAAGAAAACQAAAHNhbXBsZV9pbgAAABIAEAAAAAAABAAIAAAAAAAMAAAAFAAAAAwAAAAQAAAAAQAAAAEAAAAAAAA+AQAAAP3/////////");
        var token=System.Threading.CancellationToken.None;
        var a=ModelReader.Parse(first,token);var b=ModelReader.Parse(second,token);
        Check(a.Operators==1&&a.Tensors==2&&a.Ports.Count==2&&a.Rows.Values.Any(v=>v.Contains("RELU")),"TFLite reads bundled schema and shared vtables");
        string comparison=ModelSummary.Compare(a,b);
        Check(comparison.Contains("FLOAT32 [1×4]")&&comparison.Contains("INT8 [1×6]")&&comparison.Contains("scale=[0.125]")&&
            comparison.Contains("zero_point=[-3]")&&comparison.Contains("axis=1")&&b.Quantized==1,"TFLite ports, shape and quantization comparison");
        var bad=(byte[])first.Clone();bad[212]=255;bool refused=false;
        try{ModelReader.Parse(bad,token);}catch(InvalidDataException){refused=true;}
        Check(refused,"invalid TFLite tensor offset rejected");
        var stream=new DiagnosticStream();
        var log=Encoding.UTF8.GetBytes(String.Concat(Enumerable.Range(1,720).Select(n=>"檔案.c:"+n+": error: "+n+"\r\n"))+
            "檔案.c:1: error: 1\nother.c:8: warning: tail");
        for(int n=0;n<log.Length;n+=17){
            var piece=log.Skip(n).Take(17).ToArray();stream.Feed(piece,piece.Length);
        }
        stream.Feed(new byte[0],0);
        var delta=BuildDelta.FromIssues(stream.Issues,BuildIssue.Parse("other.c:8: warning: tail\nnew.c:9: error: change"));
        Check(stream.Issues.Count==721&&stream.Issues.Last().Warning&&stream.Issues[719].Line==720,"full log stream beyond 500, CRLF, split Unicode and final unterminated line");
        Check(delta.Resolved.Count==720&&delta.Added.Count==1&&delta.Kept.Count==1,"complete diagnostic sets retain late warnings");
        var colors=new LogColors(new[]{"fatal, No space","WARN","完成"});
        Check(colors.IsError("no SPACE")&&!colors.IsError("nonfatal")&&!colors.IsError("error"),"custom error filter with word boundaries and phrases");
        var block=new TextBlock();
        Check(colors.Paint(block,"fatal WARN 完成")&&block.Inlines.Count==5,"multiple log colors on one row");
        using(var record=LogColors.Store(t))record.Write(colors.Rules);
        try{Check(LogColors.Load(t).Rules.SequenceEqual(colors.Rules),"per-site color rules restored");}
        finally{using(var record=LogColors.Store(t))record.Delete();}
        var monitor=new ArtifactMonitor();
        var file=new RemoteEntry{Name="m.bin",Remote="./build/sub/m.bin",Size=3,ContentHash=new string('a',64)};
        var rows=new List<RemoteEntry>{file};
        monitor.Observe(rows);
        rows[0]=new RemoteEntry{Name=file.Name,Remote=file.Remote,Size=3,ContentHash=new string('b',64)};
        Check(monitor.Observe(rows).Length==0&&monitor.Observe(rows).Single().Replaced&&monitor.Observe(rows).Length==0,
            "same-size overwrite detected once after stabilization");
        var rule=new ArtifactRules{Folder="./build",Patterns="*.bin",Local=Directory.CreateDirectory("collection22").FullName,
            Recursive=true,Versioned=true,Incremental=true,Tree=true,DetectChanges=true}.Validate();
        var job=rule.Jobs(t,rows).Single();
        Check(job.Dest.EndsWith(@"sub\m.bin")&&Path.GetDirectoryName(Path.GetDirectoryName(job.Dest))!=rule.Local,"versioned collection preserves relative structure");
        File.WriteAllText(job.Dest,"abc",new UTF8Encoding(false));
        using(var input=File.OpenRead(job.Dest))rows[0].ContentHash=FileTask.Hash(input);
        using(var record=ArtifactRules.Index(job.CollectionKey))record.Write(job.Dest);
        try{
            Check(rule.Jobs(t,rows).Count==0,"verified incremental collection skips existing copy");
            File.WriteAllText(job.Dest,"xyz",new UTF8Encoding(false));
            Check(rule.Jobs(t,rows).Count==1,"modified local copy is collected again");
            File.Delete(job.Dest);
            Check(rule.Jobs(t,rows).Count==1,"missing local copy is collected again");
        }finally{using(var record=ArtifactRules.Index(job.CollectionKey))record.Delete();}
    }
    static void Workbench21Checks(Session t){
        string details;
        var pane=PaneHit.Decode(Encoding.ASCII.GetBytes("PW-PANES-1 2 0 0\n12 13 $0 @1 %2 15 1 0 YWJj"),out details).Single();
        Check(pane.Text=="abc"&&pane.Token=="12 13 $0 @1 %2 15","pane search validates target, decode snippet separately");
        bool bad=false;
        try{PaneHit.Decode(Encoding.ASCII.GetBytes("PW-PANES-1 1 0 0\n1 2 bad @0 %3 5 0 0 YWJj"),out details);}
        catch(InvalidDataException){bad=true;}
        Check(bad,"reject unexpected pane tokens");
        var rule=new BuildRule{Condition=2,Seconds=12,Contains="Make"};
        var item=new CommandEntry{Command="cmake --build .",Elapsed=12,Status=2};
        Check(rule.Accept(item),"failure threshold at boundary and literal filter");
        item.Elapsed--;Check(!rule.Accept(item),"short jobs ignored");
        item.Elapsed++;item.Status=0;Check(!rule.Accept(item),"success excluded from failures");
        rule.Condition=1;Check(rule.Accept(item),"success notification");
        item.Command="other";Check(!rule.Accept(item),"ignore unrelated commands");
        var diff=BuildDelta.Compare("main.c:1: error: old\nfoo.c:7: warning: same\n","foo.c:7: warning: same\nnew.c:2: error: new\n");
        Check(diff.Kept.Single().Warning&&diff.Resolved.Single().Path=="main.c"&&diff.Added.Single().Line==2,"compare added resolved and persistent diagnostics");
        var old=Encoding.UTF8.GetBytes("old\r\n前一行\r\nER");
        var bulk=Encoding.UTF8.GetBytes("ROR 問題\r\n下一行\r\n"+String.Concat(Enumerable.Repeat("成功\r\n",32000))+"FATAL later\n");
        byte[] raw=old.Concat(bulk).ToArray();
        TextSlice change;
        var page=TextSlice.AdvanceBytes(raw,0,raw.Length,old.Length,out change);
        var watch=new LogWatch{Words=new[]{"ERROR","FATAL"}};watch.Reset(old.Length);
        var hit=watch.Match(change,false,"/a","/","a");
        Check(hit.Count==2&&!page.Text.Contains("問題")&&page.Text.Contains("FATAL")&&page.Text.Count(c=>c=='\n')==500,"32k burst all lines checked, bounded view");
        var context=hit.Context(raw,0,0,raw.Length);
        Check(context.FocusLine==3&&context.Text.Contains("前一行\nERROR 問題\n下一行")&&context.Text.Count(c=>c=='\n')==13,"verified CRLF and UTF-8 alert context capped after hit");
        raw[1]++;bad=false;
        try{hit.Context(raw,0,0,raw.Length);}catch(IOException){bad=true;}
        Check(bad,"refuse stale alert context");
        byte[] split=Encoding.UTF8.GetBytes("ok\n錯誤");
        page=TextSlice.AdvanceBytes(split.Take(split.Length-1).ToArray(),0,split.Length,0,out change);
        Check(page.End==6&&page.Text=="ok\n錯","defer partial code point to next poll");
        var local=Directory.CreateDirectory("models21").FullName;
        var r=new ArtifactRules{Folder="/out",Patterns="*.tflite,*.bin,app*.zip",Local=local,Recursive=true}.Validate();
        Check(r.Match("APP1.zip")&&r.Match("a.bin")&&!r.Match("a.bin.part")&&!r.Match("COM1.bin")&&!r.Match("other.zip"),"artifact masks, partial files and invalid destinations");
        using(var f=ArtifactRules.Record(t))f.Write(new[]{r.Folder,r.Patterns,r.Local,"1"});
        try{Check(ArtifactRules.Load(t).Recursive&&ArtifactRules.Load(t).Local==local,"protected artifact rules round trip");}
        finally{using(var f=ArtifactRules.Record(t))f.Delete();}
        var monitor=new ArtifactMonitor();
        var files=new List<RemoteEntry>{new RemoteEntry{Name="a.bin",Remote="/out/a.bin",Size=2}};
        Check(monitor.Observe(files).Length==0,"artifact baseline is quiet");
        files.Add(new RemoteEntry{Name="a.bin",Remote="/out/b/a.bin",Size=1});
        Check(monitor.Observe(files).Length==0,"new file waits for stable scan");
        files[1].Size=3;
        Check(monitor.Observe(files).Length==0&&monitor.Observe(files).Single()==files[1]&&monitor.Observe(files).Length==0,"growing artifact reported once after settling");
        File.WriteAllText(Path.Combine(local,"A.bin"),"keep");
        var jobs=r.Jobs(t,files);
        Check(jobs[0].Dest.EndsWith("a (2).bin")&&jobs[1].Dest.EndsWith("a (3).bin")&&jobs[1].ExpectedSize==3,"artifact downloads keep both across paths and existing files");
    }
    static void Workbench20Checks(Session t){
        var roots=new SourcePaths{Root="/project",Mappings="/build => /project\nsrc => /checkout/src"};
        using(var f=SourcePaths.Record(t))f.Write(new[]{roots.Root,roots.Mappings});
        try{Check(SourcePaths.Load(t).Root==roots.Root&&SourcePaths.Load(t).Mappings==roots.Mappings,"encrypted per-site mapping round trip");}
        finally{using(var f=SourcePaths.Record(t))f.Delete();}
        Check(roots.Candidates("./src/top.sv").SequenceEqual(new[]{"/project/src/top.sv","/checkout/src/top.sv"}),"project root and explicit mapping candidates");
        Check(roots.Candidates("/build/design.cc").Single()=="/project/design.cc"&&
            !roots.Candidates("/builder/design.cc").Any()&&!roots.Candidates("../secret").Any(),"mapping boundaries and no parent guessing");
        var parsed=BuildIssue.Parse("src/main.cpp:128:4: error: invalid\ncore.sv:44: syntax error\n"+
            "  File \"app/main.py\", line 7, in run\n%Warning-WIDTH: unit.sv:10:2: truncate\n"+
            "src/main.cpp:128:4: error: invalid\nnot.cpp:12: hello\n");
        Check(parsed.Count==4&&parsed[0].Line==128&&parsed[2].Path=="app/main.py"&&parsed[3].Warning,
            "GCC, Verilog, Python and Verilator diagnostics with duplicate suppression");
        string dir,pane;
        string body=DecodeHistory(Encoding.UTF8.GetBytes("PW-HISTORY-1 %27 L3RtcA==\n早期輸出\nok\n"),out dir,out pane);
        Check(dir=="/tmp"&&pane=="%27"&&body.Contains("早期輸出\r\n"),"remote pane history UTF-8 and line positions");
        bool rejected=false;
        try{DecodeHistory(Encoding.UTF8.GetBytes("PW-PANE-1 ambiguous\n"),out dir,out pane);}catch(IOException){rejected=true;}
        Check(rejected,"no history from ambiguous tmux clients");
        var merged=new LogFeed();
        var left=new TextSlice{Text="ok\n",End=3};
        var right=new TextSlice{Text="ok\nERROR test\n",End=14,TailBytes=Encoding.UTF8.GetBytes("ok\nERROR test\n")};
        merged.Add(null,"host1",null,left,true);merged.Add(null,"host2",left,right,false);merged.Add(null,"host2",right,right,false);
        Check(merged.Lines.Count==2&&merged.Lines.Last().Error&&merged.Lines.Last().Title.EndsWith("host2"),"merge appended errors once across two sources");
        var backup=excludes;
        try{
            excludes=ParseExclusions(".git,build, __pycache__,*.tmp");
            Check(Excluded(".git")&&!Excluded(".gitignore")&&Excluded("cache.tmp")&&!Excluded("Build"),"explicit names and suffix exclusions");
            string local=Directory.CreateDirectory("exclude20").FullName;
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(local,"build")).FullName,"hidden"),"skip");
            File.WriteAllText(Path.Combine(local,"drop.tmp"),"skip");File.WriteAllText(Path.Combine(local,"keep"),"ok");
            var plan=UploadPlan(t,new[]{local},new[]{"./excluded20"},new DropProgress(t,t.Epoch));
            Check(plan.Count==2&&plan.Last().Dest.EndsWith("/keep"),"recursive exclusion skips directory and file before upload");
        }finally{excludes=backup;}
        var before=QueueGroup.Paths().ToArray();
        var jobs=Enumerable.Range(0,205).Select(i=>new FileTask{Source="local20-"+i,To=t,Dest="./queue20/"+i,Pause=true}).ToList();
        jobs[0].NewFolder=true;jobs[101].Parent=jobs[0];
        AddBatch(jobs);
        Check(jobs.Select(q=>q.Group).Distinct().Count()==3&&jobs.All(q=>q.Waiting==null&&q.Group!=null),"205 jobs in three protected groups without per-file handles");
        jobs[101].Digest=new string('b',64);jobs[101].Group.Checkpoint(jobs[101],213);
        foreach(var job in jobs){job.Release(job==jobs[1]);queue.Remove(job);}
        var saved=new List<Receipt>();
        foreach(var path in QueueGroup.Paths().Except(before).ToArray()){
            using(var g=new QueueGroup(path)){saved.AddRange(g.Entries);g.Delete();}
        }
        var checkpointed=saved.Single(x=>x.Part==jobs[101].Part);
        Check(saved.Count==204&&checkpointed.Digest==jobs[101].Digest&&checkpointed.Size==213&&
            checkpointed.Parent==jobs[0].Part,"large queue restart retains child and SHA-256 checkpoint, excludes completed job");
    }
    static void SyncChecks(Session t){
        Workbench20Checks(t);Workbench21Checks(t);Workbench22Checks(t);Workbench23Checks(t);
        var root=Directory.CreateDirectory("sync19").FullName;
        var sub=Directory.CreateDirectory(Path.Combine(root,"nested")).FullName;
        Directory.CreateDirectory(Path.Combine(root,"empty"));
        var file=Path.Combine(sub,"測試.txt");
        File.WriteAllText(file,"first");File.WriteAllText(Path.Combine(root,"main"),"content");
        const string target="./demo19";
        Sftp.Operation(t.Engine,Sftp.Mkdir,target);
        Func<string,bool,bool,SyncPlan> plan=(folder,up,retain)=>{
            var p=new SyncPlan{Tab=t,Epoch=t.Epoch,Upload=up,KeepBoth=retain};
            p.Scan(folder,target);
            return p;
        };
        Action<SyncPlan> run=p=>{
            AddBatch(p.Jobs);
            Until(()=>queue.All(q=>q.Done)||queue.Any(q=>q.Failed),"sync batch finished");
            Check(queue.All(q=>q.Done),"sync verified "+String.Join(",",queue.Select(q=>q.Progress)));
            queue.Clear();
        };
        var upload=plan(root,true,false);
        Check(upload.Jobs.Count==4&&Sftp.Run(t.Engine,Sftp.List,target,null).Count==0,"recursive preview has no side effects");
        AddBatch(upload.Jobs);
        var waiting=upload.Jobs.Select(q=>q.Waiting.Name).ToArray();
        foreach(var q in upload.Jobs)q.Release(false);
        queue.Clear();
        var pending=new List<FileTask>();
        foreach(string name in waiting){
            var stream=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.None);
            var data=Receipt.Read(stream);var job=data.Bind(t);job.Waiting=stream;
            if(data.Parent!=null)job.Parent=pending.Single(x=>x.Part==data.Parent);
            pending.Add(job);
        }
        Check(pending.Count(x=>x.NewFolder)==2&&pending.Any(x=>x.Parent!=null&&x.Parent.NewFolder)&&
            pending.All(x=>x.ExpectedSize<0&&x.Digest==null),"restore untouched queue, empty directories and dependency order");
        upload.Jobs=pending;
        run(upload);
        Check(!waiting.Any(File.Exists),"queue recovery cleared completed waiting tickets");
        var unchanged=plan(root,true,false);
        Check(unchanged.Same==2&&unchanged.Jobs.Count==0,"same SHA-256 produces no transfers");
        File.WriteAllText(file,"other");
        var skip=plan(root,true,false);
        Check(skip.Skipped==1&&skip.Same==1&&skip.Jobs.Count==0,"same-size conflict skipped");
        var keep=plan(root,true,true);
        Check(keep.Jobs.Count==1&&keep.Jobs[0].Dest.EndsWith("/測試 (2).txt"),"same-size conflict gets new filename");
        run(keep);
        var copy=Directory.CreateDirectory("copy19").FullName;
        run(plan(copy,false,false));
        Check(File.ReadAllText(Path.Combine(copy,"nested","測試.txt"))=="first"&&
              File.ReadAllText(Path.Combine(copy,"nested","測試 (2).txt"))=="other"&&
              Directory.Exists(Path.Combine(copy,"empty")),"download preserves both versions and empty directory");
        Check(plan(copy,false,false).Jobs.Count==0,"second download is a no-op");
        var cancelled=new SyncPlan{Tab=t,Epoch=t.Epoch,Cancel=true};bool stopped=false;
        try{cancelled.Scan(root,target);}catch(OperationCanceledException){stopped=true;}
        Check(stopped&&cancelled.Jobs.Count==0,"cancelled sync has no effects");
    }
    static void TransferFeatureChecks(Workspace a,Session first,Session second){
        var prior=a.active;
        a.Select(first);Pump(150);
        using(var route=new PaneRoute(first,a.w,null)){
            route.Hide();route.Tabs=new TabHover();
            var content=(FrameworkElement)a.w.Content;
            var point=content.PointToScreen(new Point(80,-10));
            Check(route.CompactTabs(a,point,IntPtr.Zero)&&!a.RailOpen,"drag near title reveals compact targets without sidebar");
            Pump(120);
            var strip=route.TemporaryTabs;
            var target=strip.Children.OfType<Border>().Single(c=>c.Tag==second);
            var spot=target.PointToScreen(new Point(8,9));
            Check(route.CompactTabs(a,spot,IntPtr.Zero),"destination in transient strip");
            Pump(540);
            Check(route.CompactTabs(a,spot,IntPtr.Zero)&&a.active==second,"screen coordinates select second tab after dwell");
            route.Hide();
            Check(route.TemporaryTabs==null&&!a.RailOpen,"drop targets released and rail still collapsed");
        }
        a.Select(first);Pump(120);
        var hover=new TabHover();var now=DateTime.UtcNow;
        hover.Over(a,second,now);hover.Over(a,second,now.AddMilliseconds(450));
        Check(a.active==first,"drag hover never switches on a brief pass");
        hover.Over(null,null,now.AddMilliseconds(480));hover.Over(a,second,now.AddMilliseconds(700));
        Check(a.active==first,"leaving the tab resets dwell");
        hover.Over(a,second,now.AddMilliseconds(1250));Pump(200);
        Check(a.active==second&&hover.Activated==second,"dwell selects the destination SSH tab");
        a.CopyRemoteItems(second,new[]{new RemoteEntry{Name="a",Size=1},new RemoteEntry{Name="dir",Folder=true}},"/home/demo");
        Check(RemoteAvailable()&&remoteClip.Items.Length==2&&remoteClip.Items[1].Remote=="/home/demo/dir","remote clipboard holds detached paths for files and folders");
        a.Select(first);Pump(150);
        Check(remoteClip.From==second&&RemoteAvailable(),"switching tabs preserves remote file references");
        remoteClip.Epoch--;Check(!RemoteAvailable(),"old login cannot paste remote items");
        string hash=new string('a',64),other=new string('b',64);
        var report=new HostReport{
            Left=new StudioRow{text="directory",path="/from",detail="complete",hits=new[]{
                new TreeHit{name="d",kind="dir",value=""},new TreeHit{name="d/nested",kind="file",value=hash},
                new TreeHit{name="change",kind="file",value=other},new TreeHit{name="same",kind="file",value=hash}}},
            Right=new StudioRow{text="directory",path="/to",detail="complete",hits=new[]{
                new TreeHit{name="change",kind="file",value=hash},new TreeHit{name="same",kind="file",value=hash},
                new TreeHit{name="extra",kind="file",value=other}}}};
        var rows=Changes(report,false);
        var jobs=ChangePlan(first,second,rows,rows.Where(r=>!r.Folder));
        Check(jobs.Count==3&&jobs.Single(x=>x.Dest=="/to/d/nested").Parent==jobs.Single(x=>x.NewFolder),
            "selection includes required parents and skips identical and destination-only entries");
        var update=jobs.Single(x=>x.Dest=="/to/change");
        Check(update.ReplaceDigest==hash&&update.Digest==other&&Changes(report,true).Any(r=>r.Source=="/to/extra"),
            "both comparison directions and pinned before/after digests");
        update.FromKey=Receipt.SiteKey(first);update.ToKey=Receipt.SiteKey(second);
        using(var ticket=Receipt.Save(update,-1)){
            var data=Receipt.Read(ticket);
            Check(data.Planned==other&&data.ReplaceDigest==hash,"sync recovery remembers guarded replacement");
            Receipt.Release(ticket,true);
        }
        var log=new LogWatch{Words=new[]{"ERROR","Build failed"}};
        Func<string,TextSlice> tail=value=>{
            var bytes=Encoding.UTF8.GetBytes(value);
            var page=TextSlice.Decode(bytes,0,bytes.Length,0,bytes.Length);page.TailBytes=bytes;return page;
        };
        string start="ERROR before\r\n中文 Build fa";
        log.Reset(Encoding.UTF8.GetByteCount(start));
        var change=tail(start+"iled\r\nError new\n");
        var anchor=log.Match(change,false,"/a","/","a");
        Check(anchor.Count==2&&anchor.Row==2&&log.Match(change,false,"/a","/","a")==null,
            "case-insensitive alerts, CRLF, partial keyword and no duplicate polling");
        Check(log.Match(tail("error rotated\n"),true,"/a","/","a").Row==1,"rotated log starts a new notification range");
        string version=RememberVersion(first,"/a.txt",hash,Encoding.UTF8.GetBytes("private history payload"));
        using(var record=new LocalRecord(VersionsDir,version)){
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(version)).Contains("private history payload")&&
                  LocalText(ReadDraft(record,first).Content)=="private history payload","protected remote edit history");
            bool blocked=false;
            try{ReadDraft(record,second);}catch(InvalidDataException){blocked=true;}
            Check(blocked,"history unavailable to another host");record.Delete();
        }
        var root=Directory.CreateDirectory("queue19");
        Directory.CreateDirectory(Path.Combine(root.FullName,"empty"));File.WriteAllText(Path.Combine(root.FullName,"one.txt"),"content");
        var loose=Path.GetFullPath("loose19.txt");File.WriteAllText(loose,"loose");
        var mixed=UploadPlan(first,new[]{root.FullName,loose},new[]{"/tmp/queue19","/tmp/loose19.txt"},new DropProgress(first,first.Epoch));
        Check(mixed.Count==4&&mixed.Count(x=>x.Parent!=null)==2&&mixed.Count(x=>x.NewFolder)==2,
            "mixed resumable upload plans nested directories and preserves empty folders");
        a.Select(prior);Pump(150);
    }
    static void StudioChecks(Workspace a,Session t){
        Check(Sftp.Operation(t.Engine,Sftp.Ready).Single()==1,"native authenticated-session readiness");
        int stage=0;
        PanelCheck(a,"鍵盤與滑鼠診斷",()=>a.Diagnostics(t),d=>{
            if(!ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("ESC [ 1 ; 2 D")))return false;
            Screen(d,"diagnose");return true;
        });
        var original=Studio(t,t.Epoch,"open","/work/core.sv");
        Until(()=>original.IsCompleted,"read remote editor bytes");
        var data=original.GetAwaiter().GetResult();
        stage=0;
        PanelCheck(a,"遠端編輯",()=>a.EditBuffer(a.w,t,t.Epoch,"/work/core.sv",data),d=>{
            if(stage==0){Click(d,"語法預覽");stage=1;return false;}
            Check(ChildrenOf<ListBox>(d).Any(b=>b.Items.Count>=6),"editor syntax preview with line numbers");
            Screen(d,"editor");return true;
        });
        Check(Encoding.UTF8.GetString(Edited("code\r\n","\uFEFFhi\n"))=="\uFEFFcode\n","UTF-8 BOM and line endings");
        var draft=new Draft("/work/core.sv",data);
        try{
            Check(draft.Poll()==null&&draft.Clean(),"unchanged local draft");
            File.WriteAllText(draft.FileName,"first\r\n");Check(draft.Poll()==null,"wait for complete local save");
            File.WriteAllText(draft.FileName,"second\r\n");Check(draft.Poll()==null,"coalesce saves");
            var bytes=draft.Poll();
            Check(Encoding.UTF8.GetString(bytes)=="second\n"&&!draft.Clean(),"use edited content with original newlines");
            draft.Acknowledge(bytes,"new-token");
            Check(draft.Key=="new-token"&&draft.Clean()&&draft.Poll()==null,"no duplicate sync after acknowledgement");
            File.WriteAllText(draft.FileName,"");draft.Poll();bool refused=false;
            try{draft.Poll();}catch(InvalidDataException){refused=true;}
            Check(refused&&!draft.Clean(),"partial truncate cannot erase original");
        }finally{File.Delete(draft.FileName);}
        var large=Studio(t,t.Epoch,"preview","/work/core.sv",data.key,Convert.ToBase64String(new byte[106000]));
        Until(()=>large.IsCompleted,"large private input frame");
        Check(large.GetAwaiter().GetResult().text.Contains("+new"),"106000 byte draft reaches SSH stdin intact");
        var reject=Studio(t,t.Epoch,"write","/work/core.sv",data.key,"YQ==");
        Until(()=>reject.IsCompleted,"remote write conflict");
        Check(reject.IsFaulted&&reject.Exception.GetBaseException().Message.Contains("已變更"),"editor refuses changed original");
        var project=a.SnapshotProject("RTL",null,true);project.Plans[0].Directory="/work/rtl";
        project.Plans[0].Rules.Add(new ForwardSpec{Source=5173,Dest=5173,Host="127.0.0.1"});
        project.Plans[0].Rules.Add(new ForwardSpec{Source=19091,Dest=8080,Host="127.0.0.1",Reverse=true});
        WriteProjects(new System.Collections.Generic.List<ProjectLayout>{project});
        var saved=ReadProjects().Single();
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(ProjectPath)).Contains("/work/rtl")&&saved.Windows.Count==2&&saved.Plans[0].Rules[1].Rule().Reverse,"encrypted projects with two windows, SFTP and both directions");
        PanelCheck(a,"專案工作區",()=>a.Projects(a.w),d=>{
            var body=ChildrenOf<TextBox>(d).Single(x=>x.IsReadOnly).Text;
            Check(body.Contains("/work/rtl")&&body.Contains("19091"),"project restore preview");
            Screen(d,"projects");return true;
        });
        Check(DetectedLinks("http://localhost:8080/abc https://127.0.0.1:5173\nhttp://localhost:8080/abc http://localhost:1234@evil.com").Count()==2,"only exact loopback services");
        var port=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        try{port.Start();int used=((System.Net.IPEndPoint)port.LocalEndpoint).Port;
            Check(LocalPort(used)!=used,"suggest alternate local port when occupied");}finally{port.Stop();}
    }
    static void FeatureChecks(Workspace a,Session first,Session second){
        bool clicked=false;
        PanelCheck(a,"遠端環境健康檢查",()=>a.Health(first),d=>{
            if(!clicked){clicked=true;Click(d,"開始檢查");return false;}
            if(!ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("python3")&&x.Text.Contains("可用")))return false;
            Check(ChildrenOf<TextBlock>(d).Count(x=>x.Text.Contains("·    可用"))==1,"Python only");
            Screen(d,"health");return true;
        });
        muted=true;inbox.Clear();
        for(int i=0;i<102;i++)RecordNotice("test","",first);
        Check(inbox.Count==100,"limit notice history in memory");
        inbox.Clear();
        Notify("終端響鈴","Build Server",second);
        Notify("長指令完成","資料分析",first);
        Check(muted&&Unread==2&&a.w.Title.StartsWith("● 2")&&inbox[0].Tab==first,"DND retains source and unread count");
        Check(!a.Options(null).Items.OfType<MenuItem>().Any(m=>m.Header.ToString().Contains("通知中心"))&&
              !a.LocalResults(ConnectedTabs()).Any(x=>x.Title=="通知中心"),"no direct inbox entry in More or search");
        var toolbar=new ContextMenu();a.FillTools(toolbar,first,true);
        Check(toolbar.Items.OfType<MenuItem>().Count(m=>m.Header.ToString()=="通知中心")==1,"toolbar Tools includes inbox once");
        a.QuickMenu();
        var tools=a.popup.Items.OfType<MenuItem>().Single(m=>m.Header.ToString()=="工具");
        var notice=tools.Items.OfType<MenuItem>().Single(m=>m.Header.ToString()=="通知中心");
        Check(notice.InputGestureText=="Ctrl+Shift+J","Tools inbox displays default shortcut");
        a.popup.IsOpen=false;
        PanelCheck(a,"通知中心",()=>notice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),d=>{
            Check(Unread==2,"Tools opens inbox without changing read state");return true;
        });
        PanelCheck(a,"通知中心",()=>Stroke(first,'J',36,true,true),d=>{
            Screen(d,"inbox");Click(d,"全部已讀");Check(Unread==0&&!a.w.Title.StartsWith("●"),"clear unread indicators");
            Click(d,"清除已讀");Click(d,"解除勿擾");return inbox.Count==0&&!muted;
        });
        Check(WebAddress("file:///abc")==null&&WebAddress("http://user:password@host")==null&&
            WebAddress("https://example.org/path?q=1").Query=="?q=1"&&WebAddress("(http://localhost:8000/)").IsLoopback,"HTTP only, no credentials, loopback detection");
        Check(FilePick.Line("core.sv:123:2:")==123&&FilePick.Suggest("core.sv:123:2:")=="core.sv"&&FilePick.Line("demo.py#L70-L84")==70,"source file diagnostics");
        var row=new byte[28].Concat(Encoding.Unicode.GetBytes("File \"/work/a b.py\", line 24, in run")).ToArray();row[3]=10;
        Check(FilePick.Decode(row).Name=="/work/a b.py:24","Python traceback preserves spaces and line");
        Check(InsertPaths(new[]{"/a","/x/it's $(here)"})=="/a '/x/it'\\''s $(here)'","shell quoted path insertion");
        first.Target.SelectionMenu=true;
        a.Floating(first,first.Epoch,"src/core.sv:12");
        Check(a.popup!=null&&a.popup.IsOpen&&a.popup.Items.Count==4,"selection menu offers save, copy, find and preview");
        a.popup.IsOpen=false;first.Target.SelectionMenu=false;Pump(100);
        var paths=new[]{Path.GetFullPath("sample.txt")};
        File.WriteAllText(paths[0],"first\n"+String.Concat(Enumerable.Repeat(new string('A',99)+"\n",3200))+"target\n");
        var targets=DropTargets("/tmp",paths);
        var transfer=a.DropTransfer(first,first.Epoch,paths,targets,true);Until(()=>transfer.IsCompleted,"terminal drop via SFTP");transfer.GetAwaiter().GetResult();
        Check(targets.Single()=="/tmp/sample.txt"&&!first.Files.Busy,"SFTP drop and path insertion");
        var page=TextSlice.Locate(first,targets[0],(ulong)new FileInfo(paths[0]).Length,3202);
        Check(page.Start>0&&page.Text.Split('\n')[page.FocusLine-page.FirstNumber]=="target","multi-page line location");
        bool blocked=false;
        try{DropTargets("/tmp",new[]{@"\\host\share\abc"});}catch(IOException){blocked=true;}
        Check(blocked,"reject network drag source");
        StudioChecks(a,first);
        ContinuityChecks(a,first,second);
    }
 }
}
