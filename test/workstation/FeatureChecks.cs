// TEST_BUILD only. Shell, Git and SFTP fixtures on isolated loopback sessions.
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
        var site=first.Target.Copy();site.RemoteKeys="AGE";site.KeyMap="65=117;80=120";site.LineGap=6;site.Theme=5;site.Check();
        Check(site.KeyMap=="80=120"&&site.RemoteKeys=="GE","retired bindings removed, other mappings preserved");
        site.LineGap=7;bool rejected=false;
        try{site.Check();}catch(ArgumentException){rejected=true;}
        Check(rejected,"reject out-of-range line spacing");
        File.WriteAllText("mouse-start","yes");
        Until(()=>File.Exists("mouse-on"),"SSH enables mouse reporting");Pump(200);
        Stroke(first,123,88,true,true);Pump(100);
        Check(first.RemotePriority&&a.w.Title.Contains("遠端按鍵"),"remote priority from terminal");
        Stroke(first,'V',47,true);Pump(150);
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
        try{Chords("80=120;71=120");}catch(IOException){refused=true;}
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
        first.Recording=true;
        Sftp.Operation(first.Engine,37,".","1");
        File.WriteAllText("recording","1");
        Until(()=>File.Exists("recorded"),"native OSC marker stream");
        Pump(260);
        var current=CollectContext(first,Sftp.Operation(first.Engine,35));
        Check(current=="/work/with space","OSC 7 directory "+current);
        Check(first.Blocks.Count==1&&first.Blocks[0].Output.Contains("sample")&&first.Blocks[0].Status==2&&first.Blocks[0].Elapsed==31&&first.Blocks[0].Command=="make test","native command transcript and duration");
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
        var test=first.Target.Copy();test.RemoteKeys="G#";test.Check();
        Check(Reserved(test,'G')&&Reserved(test,1)&&!Reserved(test,'A'),"per-key pass-through");
        PanelCheck(a,"快捷鍵一覽",()=>a.KeyGuide(a.w,test,false),d=>{
            Screen(d,"shortcuts");var box=ChildrenOf<TextBox>(d).Single();box.Text="SFTP";
            Check(ChildrenOf<CheckBox>(d).Count(x=>x.Visibility==Visibility.Visible)==1,"filter shortcut guide");
            return true;
        });
        Check(TokenKind("abc0123")=="commit"&&TokenKind("pid:351")=="process"&&TokenKind("192.0.2.1:8080")=="port"&&
              TokenKind("127.0.0.1:99999")==""&&TokenKind("core.sv:12")=="","smart token classifier");
        Check(BlockOutput("PW+abcdef123456\r\nhello\r\nPW-abcdef123456 2 7s\r\n").Contains("hello")&&
            BlockOutput("PW+abcdef123456\nabc\nPW-abcdef123457 2 7s\n")=="","command status boundaries");
        Check(WrapCommand("echo 'x'","abcdef123456").Contains("'\\''"),"literal Bash command wrapper");
        Check(MatchingLines("first\nTest A\nTest B\n", "test").Length==2,"history search lines");
        PanelCheck(a,"指令區塊",()=>a.CommandBlocks(first),d=>{Screen(d,"blocks");return true;});
        PanelCheck(a,"已貼圖片",()=>a.ImageShelf(first),d=>true);
        var matches=new List<JumpResult>();
        var scan=a.ScanContents(a.w,second,"connection",true,matches);
        Until(()=>scan.IsCompleted,"remote file and commit search");
        Check(scan.Result==0&&matches.Any(r=>r.Type=="Git")&&matches.Any(r=>r.Type=="檔案"),"explicit remote contents returned");
        scan=a.ScanContents(a.w,first,"SSH local",false,matches);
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
        PanelCheck(a,"傳輸佇列",()=>a.QueuePanel(first),d=>{Screen(d,"queue");return true;});
        queue.Clear();
        var local=Directory.CreateDirectory("compare17");File.WriteAllBytes(Path.Combine(local.FullName,"sample"),payload);
        var compare=CompareFolder(local.FullName,new List<RemoteEntry>{new RemoteEntry{Name="sample",Size=1},new RemoteEntry{Name="other"}});
        Check(compare.Contains("大小不同")&&compare.Contains("遠端限定"),"folder size and missing files");
    }
    static void SyncChecks(Session t){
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
        run(upload);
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
    static void StudioChecks(Workspace a,Session t){
        Check(Sftp.Operation(t.Engine,Sftp.Ready).Single()==1,"native authenticated-session readiness");
        int stage=0;
        PanelCheck(a,"Git 工作台",()=>Stroke(t,'G',34,true,true),d=>{
            if(stage==0){
                var inputs=ChildrenOf<TextBox>(d).ToArray();
                inputs[0].Text="/work/rtl";inputs[1].Text="feature/trace";inputs[2].Text="/work/trace";
                Click(d,"列出工作目錄");stage=1;return false;
            }
            var list=ChildrenOf<ListBox>(d).Single();
            if(list.Items.Count!=3)return false;
            list.SelectedIndex=1;Check(((StudioRow)((ListBoxItem)list.SelectedItem).Tag).branch=="feature/timing","worktree selection by branch and path");
            Screen(d,"trees");return true;
        });
        var tree=new StudioRow{key=new string('a',40),path="/work/rtl"};
        stage=0;
        PanelCheck(a,"審查與復原",()=>a.GitReview(a.w,t,tree),d=>{
            if(stage++==0){Click(d,"讀取變更");return false;}
            if(ChildrenOf<ListBox>(d).Single().Items.Count==0)return false;
            Check(ChildrenOf<TextBox>(d).Single().Text==tree.key,"Git review uses the selected worktree commit");return true;
        });
        var comparison=new StudioRow{text="old",detail="new",key=new string('c',64),entries=new StudioRow[0]};
        PanelCheck(a,"左右比對",()=>a.ReviewFile(a.w,t,t.Epoch,tree.path,tree.key,tree.key,"src/core.sv",comparison),d=>{
            Check(ChildrenOf<TextBox>(d).Count(b=>b.IsReadOnly)==2,"side by side read-only versions");
            Screen(d,"review");return true;
        });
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
        var large=Studio(t,t.Epoch,"preview","/work/core.sv",data.key,Convert.ToBase64String(new byte[106000]));
        Until(()=>large.IsCompleted,"large private input frame");
        Check(large.GetAwaiter().GetResult().text.Contains("+new"),"106000 byte draft reaches SSH stdin intact");
        var reject=Studio(t,t.Epoch,"write","/work/core.sv",data.key,"YQ==");
        Until(()=>reject.IsCompleted,"remote write conflict");
        Check(reject.IsFaulted&&reject.Exception.GetBaseException().Message.Contains("已變更"),"editor refuses changed original");
        var project=a.SnapshotProject("RTL",null,true);project.Plans[0].Directory="/work/rtl";project.Plans[0].Root="/work/rtl";project.Plans[0].Branch="feature/timing";
        project.Plans[0].Rules.Add(new ForwardSpec{Source=5173,Dest=5173,Host="127.0.0.1"});
        project.Plans[0].Rules.Add(new ForwardSpec{Source=19091,Dest=8080,Host="127.0.0.1",Reverse=true});
        WriteProjects(new System.Collections.Generic.List<ProjectLayout>{project});
        var saved=ReadProjects().Single();
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(ProjectPath)).Contains("/work/rtl")&&saved.Windows.Count==2&&saved.Plans[0].Rules[1].Rule().Reverse,"encrypted projects with two windows, SFTP and both directions");
        PanelCheck(a,"專案工作區",()=>a.Projects(a.w),d=>{
            var body=ChildrenOf<TextBox>(d).Single(x=>x.IsReadOnly).Text;
            Check(body.Contains("/work/rtl")&&body.Contains("feature/timing")&&body.Contains("19091"),"project restore preview");
            Screen(d,"projects");return true;
        });
        Check(DetectedLinks("http://localhost:8080/abc https://127.0.0.1:5173\nhttp://localhost:8080/abc http://localhost:1234@evil.com").Count()==2,"only exact loopback services");
        var port=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        try{port.Start();int used=((System.Net.IPEndPoint)port.LocalEndpoint).Port;
            Check(LocalPort(used)!=used,"suggest alternate local port when occupied");}finally{port.Stop();}
    }
    static void FeatureChecks(Workspace a,Session first,Session second){
        var git=Query(first,first.Epoch,Sftp.GitDiff,"/work/rtl");Until(()=>git.IsCompleted,"Git change counts");
        Check(ChangeCounts(ReadChanges(git.GetAwaiter().GetResult()))=="3 個檔案    +3   −1","workspace summary counts distinct paths and hunk lines");
        bool clicked=false;
        PanelCheck(a,"遠端環境健康檢查",()=>a.Health(first),d=>{
            if(!clicked){clicked=true;Click(d,"開始檢查");return false;}
            if(!ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("git")&&x.Text.Contains("可用")))return false;
            Check(ChildrenOf<TextBlock>(d).Count(x=>x.Text.Contains("·    可用"))==2,"Python and Git versions only");
            Screen(d,"health");return true;
        });
        muted=true;inbox.Clear();
        for(int i=0;i<102;i++)RecordNotice("test","",first);
        Check(inbox.Count==100,"limit notice history in memory");
        inbox.Clear();
        Notify("終端響鈴","Build Server",second);
        Notify("長指令完成","資料分析",first);
        Check(muted&&Unread==2&&a.w.Title.StartsWith("● 2")&&inbox[0].Tab==first,"DND retains source and unread count");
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
    static void GitChecks(Workspace a,Session first){
        bool rejected=false;
        try{ReadChanges(Encoding.UTF8.GetBytes("{\"root\":\"/work\",\"files\":[{\"kind\":\"A\",\"area\":\"work\",\"name\":\"../secret\"}]}"));}catch(InvalidDataException){rejected=true;}
        Check(rejected,"reject parent paths in change records");
        var tricky=Query(first,first.Epoch,Sftp.GitDiff,"/work/rtl '$(no)");
        Until(()=>tricky.IsCompleted,"read diff with quoted argument");Check(ReadChanges(tricky.GetAwaiter().GetResult()).files.Length==3,"special characters remain path data");
        int phase=0;
        PanelCheck(a,"Git Diff",()=>a.Changes(a.w,first,"/work/rtl"),d=>{
            var list=ChildrenOf<ListBox>(d).Single();
            if(phase++==0){
                Check(list.Items.Count==0,"diff waits for explicit request");
                Click(d,"讀取變更");return false;
            }
            if(list.Items.Count!=3)return false;
            var f=(ChangedPath)((ListBoxItem)list.SelectedItem).Tag;
            Check(f.name=="src/core.sv"&&f.Stats.Contains("+2")&&f.Stats.Contains("−1"),"unified patch counts exclude headers");
            Check(ChildrenOf<RichTextBox>(d).Single().IsReadOnly,"diff is read-only");
            Screen(d,"changes");
            list.SelectedIndex=1;
            Check(((ChangedPath)((ListBoxItem)list.SelectedItem).Tag).Area=="已暫存","staged file");
            list.SelectedIndex=2;
            Check(((ChangedPath)((ListBoxItem)list.SelectedItem).Tag).Area=="未追蹤","untracked file");
            return true;
        });
    }
 }
}
