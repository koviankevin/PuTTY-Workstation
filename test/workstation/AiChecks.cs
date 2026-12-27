// TEST_BUILD only. Synthetic CLI output on isolated loopback sessions.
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
    static void Checks18(Workspace a,Session first){
        var endpoint=first.Target.Copy();
        var tagged=endpoint.Copy();tagged.RouteId="|fixture@relay:22";
        Check(endpoint.LoginId!=tagged.LoginId,"different routes keep AI identities separate");endpoint.Name="end";endpoint.Via="near";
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
        Check(TestSummary("passed: 7, 3 failed").Contains("3 failed"),"test output summary");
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
        Check(PaneDirectory(first.Target,"$7|1700000000|A|%2|0|0|80|20|80|20|codex|/work/demo") == "/work/demo","active pane identity and directory");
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
        Until(()=>first.Cwd=="/work/demo"&&!first.Files.Busy,"active tmux cwd follows over actual SSH");
        Check(ProjectRoot(first)==first.Files.Directory&&first.Files.Directory=="/work/demo","SFTP and project root agree");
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
        Until(()=>scan.IsCompleted,"remote tmux, file and commit search");
        Check(scan.Result==0&&matches.Any(r=>r.Type=="tmux")&&matches.Any(r=>r.Type=="Git")&&matches.Any(r=>r.Type=="檔案"),"explicit remote contents returned");
        scan=a.ScanContents(a.w,first,"SSH local",false,matches);
        Until(()=>scan.IsCompleted,"search local terminal only");
        Check(matches.Any(r=>r.Type=="終端"),"search terminal result");
        Check(HandoffContent("source","/repo","TODO write test").EndsWith("執行前請核對實際工作目錄與修改內容。")&&
            HandoffContent("source","/repo","TODO write test").Contains("尚未完成\r\nTODO write test"),"extract handoff to-do lines");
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
    static void StudioChecks(Workspace a,Session t){
        var id="332ce138-d6bb-458c-88e4-8a8ab1fc8011";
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
        stage=0;
        PanelCheck(a,"AI 工作歷史",()=>a.HistoryPanel(a.w,t),d=>{
            if(stage==0){Click(d,"讀取最近工作");stage=1;return false;}
            var list=ChildrenOf<ListBox>(d).Single();
            if(list.Items.Count!=2)return false;
            Click(d,"收藏");links=null;
            Check(Linked(t,"codex."+id).Star&&Linked(t,"claude."+id)==null,"favorite encrypted and provider scoped");
            Screen(d,"history");
            ChildrenOf<TextBox>(d).Single().Text="claude review";
            Check(list.Items.Count==1&&((StudioRow)((ListBoxItem)list.SelectedItem).Tag).tool=="claude","multiword history search");return true;
        });
        var resume=a.ResumeWork(t,t.Epoch,new StudioRow{tool="codex",key=id,path="/work/rtl"},true);
        Until(()=>resume.IsCompleted,"resume exact id");
        Check(resume.GetAwaiter().GetResult().Attach=="7.1700000000.2.2"&&Linked(t,"codex."+id).Star,"resume updates binding and preserves favorite");
        var again=a.ResumeWork(t,t.Epoch,new StudioRow{tool="codex",key=id,path="/work/rtl"},false);
        Until(()=>again.IsCompleted,"reuse known pane");
        Check(again.GetAwaiter().GetResult().Attach=="7.1700000000.2.2","reconnect without new job");
        var link=Linked(t,"codex."+id);link.Base=new string('a',40);link.Root="/work/rtl";
        PanelCheck(a,"工作完成報告",()=>a.DisplayReport(a.w,t,t.Epoch,"codex",id,"/work/rtl"),d=>{
            string body=ChildrenOf<TextBox>(d).Single().Text;
            if(!body.Contains("All 12 tests passed"))return false;
            Check(body.Contains("src/core.sv")&&body.Contains("obsolete.txt")&&body.Contains("make test"),"report includes baseline, command, status and message");
            Screen(d,"report");return true;
        });
        var related=new JobLink{Name="Timing review",Root="/work/review",Base=new string('b',40)};
        SaveLink(t,"claude.review18",related);int sections=0;
        PanelCheck(a,"成果與比對",()=>a.Results(a.w,t,t.Epoch,link,"/work/rtl"),d=>{
            if(ChildrenOf<ListBox>(d).Single().Items.Count!=3)return false;
            Check(ChildrenOf<TextBlock>(d).Any(x=>x.Text=="figures/plot.png"),"report and Git results in one view");
            if(sections==0){sections++;ChildrenOf<ComboBox>(d).First().SelectedIndex=1;return false;}
            if(!ChildrenOf<ComboBox>(d).First().IsEnabled)return false;
            Check(ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("3 個重疊")),"overlap across worktrees");
            Screen(d,"results");return true;
        });
        SaveLink(t,"claude.review18",null);
        PanelCheck(a,"工作交接",()=>a.Handoff(a.w,t,"/work/rtl","codex."+id,"Timing checks completed. All 12 tests passed."),d=>{
            Check(ChildrenOf<TextBox>(d).Single().Text.Contains("尚未完成")&&ActionButton(d,"加入 Git Diff").IsEnabled,"handoff is editable and bound to checkpoint");
            Screen(d,"handoff");return true;
        });
        stage=0;
        PanelCheck(a,"審查與復原",()=>a.Checkpoints(a.w,t,link),d=>{
            if(stage==0){Click(d,"讀取變更");stage=1;return false;}
            if(ChildrenOf<ListBox>(d).Single().Items.Count!=1)return false;
            Screen(d,"checkpoints");return true;
        });
        var comparison=new StudioRow{text="module core;\n  wire enable = 0;\nendmodule\n",detail="module core;\n  wire enable = 1;\nendmodule\n",
            key=new string('c',64),entries=new[]{new StudioRow{stamp=1,tokens=1,remaining=1,title="2-2  ->  2-2",path="/work/rtl/src/core.sv"}}};
        PanelCheck(a,"左右比對",()=>a.ReviewFile(a.w,t,t.Epoch,link,new string('b',40),"src/core.sv",comparison),d=>{
            Check(ChildrenOf<TextBox>(d).Count(b=>b.IsReadOnly)==2,"side by side read-only versions");
            Screen(d,"review");return true;
        });
        SaveLink(t,"codex."+id,null);
        stage=0;
        PanelCheck(a,"鍵盤與滑鼠診斷",()=>a.Diagnostics(t),d=>{
            if(!ActionButton(d,"測試遠端與 tmux").IsEnabled)return false;
            if(stage==0){stage=1;Click(d,"測試遠端與 tmux");return false;}
            if(!ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("一致")&&x.Text.Contains("ESC [ 1 ; 2 D")))return false;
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
        var record=first.RecentAgents.First(x=>x.key=="2d86ec19");
        var job=new AiJob{Tab=first,Epoch=first.Epoch,Record=record,Frame=new PaneSnapshot{Directory=record.cwd},Agent=record.Name};
        SaveLink(first,job.Key,new JobLink{Name="RTL review",Group="FPGA",Accent=1,Pane="7.1700000000.2.2"});
        links=null;
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(LinkPath)).Contains("RTL review")&&JobTitle(job)=="RTL review","encrypted binding round trip");
        Check(Linked(second,job.Key)==null&&a.AgentResult(first,record,true).Matches("FPGA review"),"bindings scoped by host, searchable by group");
        var found=BoundJob(job);Until(()=>found.IsCompleted,"resolve link");
        Check(found.GetAwaiter().GetResult().Row.PaneId=="2","exact binding resolves to inactive pane");
        PanelCheck(a,"工作綁定",()=>a.EditLink(a.w,job),d=>ChildrenOf<ComboBox>(d).Any(x=>x.Items.Count>=4)&&!first.Files.Busy);
        PanelCheck(a,"啟動並綁定",()=>a.LaunchJob(a.w,new[]{first,second}),d=>ChildrenOf<ComboBox>(d).Count()==2);
        PanelCheck(a,"工作摘要",()=>a.Summary(a.w,job),d=>{
            if(!ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("修改檔案")&&x.Text.Contains("2 分 4 秒")))return false;
            Screen(d,"summary");return true;
        });
        var git=Query(first,first.Epoch,Sftp.GitDiff,record.cwd);Until(()=>git.IsCompleted,"summary counts");
        Check(ChangeCounts(ReadChanges(git.GetAwaiter().GetResult()))=="3 個檔案    +3   −1","workspace summary counts distinct paths and hunk lines");
        SaveLink(first,job.Key,new JobLink{Pane="7.1699999999.2.2"});
        var stale=BoundJob(job);Until(()=>stale.IsCompleted,"stale binding");
        Check(stale.IsFaulted&&stale.Exception.GetBaseException() is IOException,"do not reuse a dead session ID");
        SaveLink(first,job.Key,new JobLink{Direct=first});
        Check(BoundJob(job).GetAwaiter().GetResult().Tab==first,"transient direct binding");
        Linked(first,job.Key).Epoch--;
        var expired=BoundJob(job);
        Check(expired.IsFaulted&&expired.Exception.GetBaseException() is IOException,"refuse a replaced SSH connection");
        SaveLink(first,job.Key,null);
        foreach(bool claude in new[]{true,false}){
            var launch=StartLinked(first,first.Epoch,claude,"/work/rtl '$(no)","test");
            Until(()=>launch.IsCompleted,"launch explicit work");
            var site=launch.GetAwaiter().GetResult();
            string id=(claude?"claude.":"codex.")+"332ce138-d6bb-458c-88e4-8a8ab1fc8011";
            Check(site.Attach=="7.1700000000.2.2"&&Linked(first,id).Pane==site.Attach,"launch and persist "+id.Split('.')[0]+" fixture");
            SaveLink(first,id,null);
        }
        bool clicked=false;
        PanelCheck(a,"遠端環境健康檢查",()=>a.Health(first),d=>{
            if(!clicked){clicked=true;Click(d,"開始檢查");return false;}
            if(!ChildrenOf<TextBlock>(d).Any(x=>x.Text.Contains("claude")&&x.Text.Contains("找不到程式")))return false;
            Check(ChildrenOf<TextBlock>(d).Count(x=>x.Text.Contains("·    可用"))==4,"four available tools, one missing");
            Screen(d,"health");return true;
        });
        muted=true;inbox.Clear();
        for(int i=0;i<102;i++)RecordNotice("test","",first,null);
        Check(inbox.Count==100,"limit notice history in memory");
        inbox.Clear();
        Notify("工作已完成","Build Server    ·    Codex",second,"codex.bc6bd57c");
        Notify("等待確認","資料分析    ·    Claude Code",first,"claude.4e21ef16");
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
        Check(a.popup!=null&&a.popup.IsOpen&&a.popup.Items.Count==5&&a.popup.Items.OfType<MenuItem>().Any(m=>m.Header.ToString().Contains("AI")),"selection menu offers save and handoff alongside copy, find and preview");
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
    static void OfficialChecks(Workspace a,Workspace b,Session first,Session second){
        bool rejected=false;
        try{ReadChanges(Encoding.UTF8.GetBytes("{\"root\":\"/work\",\"files\":[{\"kind\":\"A\",\"area\":\"work\",\"name\":\"../secret\"}]}"));}catch(InvalidDataException){rejected=true;}
        Check(rejected,"reject parent paths in change records");
        var watch=new TmuxWatch{State=WorkState.Running};
        Check(AgentTransition(watch,WorkState.Input)!=null&&AgentTransition(watch,WorkState.Input)==null,"notify only on changed input state");
        Check(AgentTransition(watch,WorkState.Approval)!=null&&AgentTransition(watch,WorkState.Stopped)!=null,"approval and interruption distinct");
        PanelCheck(b,"AI 工作台",()=>b.ShowAi(ConnectedTabs(),true),d=>{
            if(!ActionButton(d,"重新整理").IsEnabled)return false;
            var list=ChildrenOf<ListBox>(d).Single();
            Func<AiJob[]> jobs=()=>list.Items.Cast<ListBoxItem>().Select(x=>x.Tag as AiJob).Where(x=>x!=null).ToArray();
            if(jobs().Length!=5)return false;
            Check(jobs().All(j=>j.Record!=null&&j.Row==null)&&jobs().Select(j=>j.State).Distinct().Count()==5,"five official session reports across hosts");
            Check(jobs().Count(j=>j.Key=="codex.2d86ec19")==2,"official id scoped to SSH identity");
            Check(ChildrenOf<TextBox>(d).Single(x=>x.IsReadOnly).Text.Contains("Claude Code CLI"),"show exact status origin");
            var job=(AiJob)((ListBoxItem)list.SelectedItem).Tag;
            Check(job.State==WorkState.Approval&&job.Frame.Directory=="/work/timing","official approval and cwd");
            Check(ExistingTab(job)==null,"no unsafe mapping from project directory to pane");
            Monitor(job);Check(JobWatch(job)!=null&&Watching(job.Tab,null)==null,"official watch isolated from tab watch");
            Monitor(job);Check(JobWatch(job)==null,"clear official watch");
            Screen(d,"agents");
            Click(d,"下一項  F8");
            Check(jobs().Length==3&&jobs().All(x=>NeedsAction(x.State))&&((ListBoxItem)list.SelectedItem).Tag!=job,"pending queue cycles");
            ChildrenOf<ComboBox>(d).First().SelectedIndex=6;
            Check(jobs().Length==1&&jobs()[0].State==WorkState.Input,"distinguish user input from approvals");
            return true;
        });
        Check(first.RecentAgents.Length==3&&second.RecentAgents.Length==2,"per-connection recent report");
        PanelCheck(a,"快速搜尋",()=>Stroke(first,32,57,true,true),d=>{
            var search=ChildrenOf<TextBox>(d).Single();
            var list=ChildrenOf<ListBox>(d).Single();
            Func<string,string,bool> found=(text,type)=>{
                search.Text=text;
                return list.Items.Cast<ListBoxItem>().Any(x=>((JumpResult)x.Tag).Type==type);
            };
            Check(found("pwd","指令")&&found("rtl","書籤")&&found("build","站台")&&found("build","分頁"),"native palette covers commands, bookmarks, sites and tabs");
            Check(found("codeX rtl","AI")&&list.Items.Count==1,"case independent multi-token query");
            Check(found("待處理","AI")&&list.Items.Count>=3,"pending agent search");
            search.Text="";Screen(d,"jump");return true;
        });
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
    static void AiChecks(Workspace a,Workspace b,Session first,Session second){
        var watch=new TmuxWatch();
        var frame=new PaneSnapshot{Pane="%4",Command="claude",Text="❯ "};
        Check(watch.Observe(frame)==null&&watch.State==WorkState.Idle,"AI idle baseline");
        frame.Text="Working (esc to interrupt)";watch.Observe(frame);
        Check(watch.State==WorkState.Running,"AI busy spinner");
        frame.Text="API Error: timeout";
        Check(watch.Observe(frame)!=null&&watch.State==WorkState.Error&&watch.Observe(frame)==null,"AI error reported once");
        frame.Text="是否允許執行這個操作？";
        Check(watch.Observe(frame)!=null&&watch.State==WorkState.Approval,"AI approval in Chinese");
        frame.Pane="%5";frame.Text="❯ ";
        Check(watch.Observe(frame)==null&&watch.State==WorkState.Idle,"pane switch resets previous state");
        Check(!Site.ValidTarget("1.2.3")&&!Site.ValidTarget("1.2.3.4;")&&Site.ValidTarget("1.2.3.4"),"pane key grammar");
        Check(!AiPanes(first,first.Epoch,Encoding.ASCII.GetBytes("$7|10|@5|%1a|1|0|0|1|codex|x|x|x\n")).Any(),"invalid tmux identifier ignored");
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(160)};
        var limit=DateTime.UtcNow.AddSeconds(20);
        Exception fail=null;int stage=0;AiJob approval=null;
        timer.Tick+=delegate{
            var d=b.w.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.Title=="AI 工作台"&&x.IsVisible);
            if(d==null)return;
            timer.Stop();
            try{
                var list=ChildrenOf<ListBox>(d).Single();
                Func<ListBoxItem[]> items=()=>list.Items.Cast<ListBoxItem>().Where(x=>x.Tag is AiJob).ToArray();
                var jobs=items().Select(x=>(AiJob)x.Tag).ToList();
                if(DateTime.UtcNow>limit)throw new Exception("Timed out AI stage "+stage+" "+String.Join(",",jobs.Select(j=>j.Key+" "+j.Agent+" "+j.State+" "+j.Issue)));
                if(!ActionButton(d,"重新整理").IsEnabled||jobs.Count!=5){timer.Start();return;}
                var combo=ChildrenOf<ComboBox>(d).First();
                if(stage==0){
                    Check(jobs.Count(j=>j.Agent=="Codex")==3&&jobs.Count(j=>j.Agent=="Claude Code")==2,"classify Codex, Claude, node banner and direct tab");
                    Check(jobs.Any(j=>j.Tab==second&&j.Row==null&&j.State==WorkState.Idle),"local visible terminal capture without scrollback");
                    Check(jobs.Count(j=>j.Key=="7.1700000000.2.1")==2,"same pane ids remain independent across hosts");
                    approval=jobs.Single(j=>j.State==WorkState.Approval);
                    Check(approval.Row.PaneId=="2"&&!approval.Row.Current&&approval.Frame.Directory=="/work/demo","inactive Claude approval paired with pane directory");
                    Check(ChildrenOf<TextBox>(d).Single(x=>x.IsReadOnly).Text.Contains("core.sv"),"AI preview selects pending approval");
                    Check(ExistingTab(approval)==first&&ExistingTab(jobs.Single(j=>j.Row==null))==second,"resolve active sessions across windows");
                    Check(ExistingTab(jobs.Single(j=>j.Key=="8.1700000001.4.3"))==null,"unattached job requires new tab");
                    combo.SelectedIndex=1;Check(items().Length==1,"filter approvals");
                    combo.SelectedIndex=2;Check(items().Length==1,"filter errors");
                    combo.SelectedIndex=3;Check(items().Length==3,"filter Codex");
                    combo.SelectedIndex=4;Check(items().Length==2,"filter Claude Code");
                    combo.SelectedIndex=0;
                    list.SelectedItem=items().Single(x=>x.Tag==approval);
                    Click(d,"還原時接回");
                    Check(Saved().SelectMany(x=>x.Tabs).Any(x=>x.Attach==approval.Key),"save precise AI workspace pane");
                    Click(d,"取消指定");
                    Check(!Saved().SelectMany(x=>x.Tabs).Any(x=>x.Attach==approval.Key),"remove AI pane restore target");
                    var text=ChildrenOf<TextBox>(d).Single(x=>x.IsReadOnly);
                    text.Select(text.Text.IndexOf("Read(core.sv)",StringComparison.Ordinal),"Read(core.sv)".Length);
                    bool correct=false;
                    var closer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
                    closer.Tick+=delegate{
                        var p=d.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.IsVisible);
                        if(p==null)return;
                        closer.Stop();correct=ChildrenOf<TextBox>(p).Any(x=>x.Text=="/work/demo/core.sv");
                        p.Close();
                    };
                    closer.Start();Click(d,"預覽檔案");closer.Stop();text.Select(0,0);
                    Check(correct,"AI file selection carries pane directory without terminal input");
                    stage=1;timer.Start();return;
                }
                if(stage==1){
                    if(!jobs.Any(j=>j.State==WorkState.Complete)){timer.Start();return;}
                    Check(jobs.Select(j=>j.State).Distinct().Count()==5,"all five status lights after automatic refresh");
                    Check(((ListBoxItem)list.SelectedItem).Tag==approval,"AI refresh preserves selected task");
                    Screen(d,"ai");Click(d,"暫停更新");
                    Check(ActionButton(d,"繼續更新").IsEnabled,"pause live updates");
                    list.SelectedItem=items().Single(x=>((AiJob)x.Tag).Tab==first&&((AiJob)x.Tag).Row.Current);
                    stage=2;Click(d,"切到工作");timer.Start();return;
                }
                timer.Start();
            }catch(Exception ex){fail=ex;d.Close();}
        };
        timer.Start();b.ShowAi(ConnectedTabs());timer.Stop();
        if(fail!=null)throw fail;
        Check(stage==2&&a.active==first&&b.active==second&&!first.Files.Busy,"jump without a new connection");
        var focus=FocusPane(approval.Row);Until(()=>focus.IsCompleted,"switch exact pane by SSH channel");focus.GetAwaiter().GetResult();
        ToggleWatch(first,approval.Row,approval.Frame);
        var subscribed=Watching(first,approval.Row);subscribed.Due=DateTime.UtcNow;
        a.WatchTick(first);Until(()=>!first.Files.Busy,"poll subscribed AI pane");
        Check(subscribed.Failures==0&&subscribed.State==WorkState.Approval,"watch stays on the selected inactive pane");
        ToggleWatch(first,approval.Row,null);
        Check(Watching(first,approval.Row)==null,"clear AI notification");
        var stale=new TmuxRow{Source=first,Epoch=first.Epoch,Id="7",Created="1699999999",WindowId="2",PaneId="2",Name="codex"};
        var query=ResolvePane(stale);Until(()=>query.IsCompleted,"verify stale target");
        bool rejected=false;try{query.GetAwaiter().GetResult();}catch(IOException){rejected=true;}
        Check(rejected,"reject reused tmux session before switching");
        stale.Created="1700000000";stale.Detached=true;
        Check(ExistingTab(new AiJob{Tab=first,Epoch=first.Epoch,Row=stale})==null,"detached tmux cannot use previous tab");
        Check(ExistingTab(new AiJob{Tab=first,Epoch=first.Epoch-1})==null,"reconnected tab cannot use stale target");
    }
 }
}
