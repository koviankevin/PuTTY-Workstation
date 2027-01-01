using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {
 public sealed class ProjectLayout {
    public string Name;
    public bool RulesOnly;
    public List<WindowLayout> Windows=new List<WindowLayout>();
    public List<SessionPlan> Plans=new List<SessionPlan>();
 }
 public sealed class SessionPlan {
    public string Directory;
    public PreviewPlan[] Views;
    public string Binding="",Point="";
    public bool Browser,RemoteKeys,LocalMouse;
    public List<ForwardSpec> Rules=new List<ForwardSpec>();
 }
 public sealed class ForwardSpec {
    public bool Reverse;
    public string Host;
    public int Source,Dest;
    internal Tunnel Rule(){return new Tunnel(Reverse,Source.ToString(),Host,Dest.ToString());}
 }
 internal partial class Workspace {
    static string ProjectPath{get{return Path.Combine(HomePath,"projects.dat");}}
    static readonly byte[] ProjectPurpose=Encoding.UTF8.GetBytes("PuTTY Workstation projects 1");
    static void CheckPlan(SessionPlan plan){
        if(plan!=null&&(plan.Binding==null||plan.Binding.Length>4096||
            plan.Point==null||plan.Point!=""&&!ValidPoint(plan.Point)))throw new InvalidDataException("工作區的還原位置無效。");
        if(plan==null||plan.Rules==null||plan.Rules.Count>32||String.IsNullOrWhiteSpace(plan.Directory)||
            plan.Directory.Length>4096||Regex.IsMatch(plan.Directory,@"[\p{Cc}\p{Cf}\\]"))throw new InvalidDataException();
        if(plan.Views!=null){
            if(plan.Views.Length>12)throw new InvalidDataException();
            foreach(var view in plan.Views)view.Validate();
        }
        var used=new HashSet<string>();
        foreach(var spec in plan.Rules){
            var value=spec.Rule();
            if(!used.Add(value.Reverse+"."+value.Source))throw new InvalidDataException();
        }
    }
    static void CheckProjects(List<ProjectLayout> projects){
        if(projects==null||projects.Count>64)throw new InvalidDataException("最多保存 64 個專案和轉送組合。");
        foreach(var x in projects){
            if(String.IsNullOrWhiteSpace(x.Name)||x.Name.Length>60||Regex.IsMatch(x.Name,@"[\p{Cc}\p{Cf}]"))throw new InvalidDataException("請檢查專案名稱。");
            if(x.RulesOnly){if(x.Plans.Count!=1||x.Windows.Count!=0)throw new InvalidDataException();}
            else{Validate(x.Windows);if(x.Windows.Sum(l=>l.Tabs.Count)!=x.Plans.Count)throw new InvalidDataException();}
            foreach(var plan in x.Plans)CheckPlan(plan);
        }
    }
    static List<ProjectLayout> ReadProjects(){
        if(!File.Exists(ProjectPath))return new List<ProjectLayout>();
        if(new FileInfo(ProjectPath).Length>4194304)throw new InvalidDataException();
        var saved=Deserialize<List<ProjectLayout>>(ProtectedData.Unprotect(File.ReadAllBytes(ProjectPath),ProjectPurpose,DataProtectionScope.CurrentUser));
        CheckProjects(saved);return saved;
    }
    static void WriteProjects(List<ProjectLayout> projects){
        CheckProjects(projects);
        var bytes=ProtectedData.Protect(Serialize(projects),ProjectPurpose,DataProtectionScope.CurrentUser);
        if(bytes.Length>4194304)throw new InvalidDataException("專案設定過大。");
        Atomic(ProjectPath,bytes);
    }
    static SessionPlan CapturePlan(Session t){
        return new SessionPlan{Views=CaptureViews(t),Directory=t.Files.Directory,Binding=BindSite(t.Target),Point=t.Target.RememberLocation?t.LastPoint:"",
            Browser=t.Files.Open,RemoteKeys=t.RemotePriority,LocalMouse=t.LocalMouse,Rules=t.Tunnels.Where(r=>!r.Pending).Select(r=>
            new ForwardSpec{Reverse=r.Reverse,Source=r.Source,Host=r.Host,Dest=r.Dest}).ToList()};
    }
    ProjectLayout SnapshotProject(string name,Session only,bool all){
        var p=new ProjectLayout{Name=name,RulesOnly=only!=null};
        if(only!=null){
            p.Plans.Add(CapturePlan(only));if(p.Plans[0].Rules.Count==0)throw new IOException("請先建立至少一條已確認的轉送。");
        }else foreach(var v in windows.Where(x=>!x.closing&&x.tabs.Count>0&&(all||x==this))){
            var snapshot=v.Current(false);if(snapshot.Tabs.Count==0)continue;
            p.Windows.Add(snapshot);p.Plans.AddRange(v.tabs.Where(t=>!t.Target.NativeConfig).Select(CapturePlan));
        }
        CheckProjects(new List<ProjectLayout>{p});return p;
    }
    string DescribeProject(ProjectLayout item,Session only){
        var sites=item.Windows.SelectMany(x=>x.Tabs).ToArray();
        var lines=new List<string>();
        for(int i=0;i<item.Plans.Count;i++){
            var plan=item.Plans[i];
            if(only!=null)lines.Add(only.Target.Endpoint);
            else lines.Add((sites[i].Production?"正式機    ":"")+Tag(sites[i])+"    "+sites[i].Endpoint+"\r\n    SFTP   "+plan.Directory+PointLabel(sites[i],plan)+PreviewSummary(plan));
            foreach(var rule in plan.Rules)lines.Add("    "+rule.Rule().Description);
        }
        return String.Join("\r\n",lines);
    }
    static async Task RestoreRules(Session t,int epoch,SessionPlan plan){
        CheckPlan(plan);
        if(!Live(t,epoch)||t.Files.Busy)throw new IOException("連線已變更或忙碌。");
        t.Files.Busy=true;
        try{
            foreach(var v in plan.Rules){
                var rule=v.Rule();
                if(!Live(t,epoch))throw new IOException("連線已中斷。");
                var existing=t.Tunnels.FirstOrDefault(r=>r.Source==rule.Source&&r.Reverse==rule.Reverse);
                if(existing!=null){
                    if(existing.Host==rule.Host&&existing.Dest==rule.Dest&&!existing.Pending)continue;
                    throw new IOException("已使用監聽埠 "+rule.Source);
                }
                int result=await Task.Run(()=>rule.Apply(t,'+'));
                if(!Live(t,epoch)||result==0)throw new IOException("轉送失敗    "+rule.Description);
                rule.Pending=result==2;t.Tunnels.Add(rule);
                for(int i=0;rule.Pending&&i<20;i++){
                    await Task.Delay(250);
                    if(!Live(t,epoch))throw new IOException("連線已中斷。");
                    result=await Task.Run(()=>rule.Apply(t,'?'));
                    if(result==0){t.Tunnels.Remove(rule);throw new IOException("轉送遭拒    "+rule.Description);}
                    rule.Pending=result==2;
                }
                if(rule.Pending)throw new IOException("等待確認中，請開啟轉送面板檢查。");
            }
        }finally{t.Files.Busy=false;}
    }
    // Very fast SSH logins can finish before the native window has been docked.
    static async void CheckPlanReady(Session t){
        if(t.PendingPlan==null||!t.Docked||locked||t.Files.Busy||t.Retrying||DateTime.UtcNow<t.NextReady)return;
        t.NextReady=DateTime.UtcNow.AddSeconds(2);
        int epoch=t.Epoch;
        try{
            var answer=await Query(t,epoch,Sftp.Ready);
            if(answer.Length==1&&answer[0]==1&&Live(t,epoch))ResumePlan(t);
        }catch(Exception){
            if(Live(t,epoch)&&(DateTime.UtcNow-t.Started).TotalMinutes>2){
                t.PendingPlan=null;
                RecordNotice("無法確認轉送狀態",t.Target.Name,t);
            }
        }
    }
    static async void ResumePlan(Session t){
        var plan=t.PendingPlan;t.PendingPlan=null;
        if(plan==null)return;
        if(plan.Rules.Count==0){await ReopenViews(t,t.Epoch,plan);return;}
        int epoch=t.Epoch;
        try{
            await RestoreRules(t,epoch,plan);
            if(Live(t,epoch))RecordNotice("專案轉送已套用",t.Target.Name,t);
        }catch(Exception ex){if(!locked)Notify("請核對專案轉送",t.Target.Name+"   "+ex.Message,t);}
        await ReopenViews(t,epoch,plan);
    }
    void Projects(Window owner,Session only=null){
        bool rules=only!=null;int epoch=rules?only.Epoch:0;
        var d=Sheet(rules?"轉送組合":"專案工作區",810,620);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page(d.Title,rules?"保存目前分頁的雙向規則。套用前請核對目前主機及每個目的埠。":
            "以 Windows 帳戶加密儲存分頁、SFTP 目錄與轉送。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var name=Input(page,rules?"組合名稱":"專案名稱","",60);
        var optionsBar=new WrapPanel();page.Children.Add(optionsBar);
        var all=Flag(optionsBar,"包含所有視窗    ",false);var ports=Flag(optionsBar,"還原時也套用轉送規則",false);
        all.Visibility=ports.Visibility=Vis(!rules);
        var note=Info("");DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(206)});grid.ColumnDefinitions.Add(new ColumnDefinition());root.Children.Add(grid);
        var list=StudioList();grid.Children.Add(list);
        var detail=ReadOnlyText();detail.Margin=new Thickness(10,6,0,0);Grid.SetColumn(detail,1);grid.Children.Add(detail);
        Func<ProjectLayout> selected=()=>list.SelectedItem==null?null:(ProjectLayout)((ListBoxItem)list.SelectedItem).Tag;
        list.SelectionChanged+=delegate{
            var q=selected();detail.Text=q==null?"":DescribeProject(q,only);if(q!=null)name.Text=q.Name;
        };
        Action render=delegate{
            list.Items.Clear();
            foreach(var item in ReadProjects().Where(x=>x.RulesOnly==rules))list.Items.Add(StudioItem(item,item.Name,
                rules?item.Plans[0].Rules.Count+" 條規則":item.Windows.Count+" 個視窗    ·    "+item.Plans.Count+" 個分頁"));
            if(list.Items.Count>0)list.SelectedIndex=0;
            else{detail.Text="尚無儲存項目。輸入名稱後按「儲存目前設定」。";name.Clear();}
        };
        Action<bool> modify=remove=>{
            try{
                if(rules&&!Live(only,epoch))throw new IOException("請重新開啟。");
                var chosen=selected();if(remove&&chosen==null)return;
                string label=remove?chosen.Name:name.Text.Trim();
                var projects=ReadProjects();var prior=projects.FirstOrDefault(p=>p.RulesOnly==rules&&p.Name==label);
                if(prior!=null&&!Confirm(d,d.Title,(remove?"刪除本機設定？":"以目前設定覆寫？")+"\n"+label))return;
                if(prior!=null)projects.Remove(prior);
                if(!remove)projects.Insert(0,SnapshotProject(label,only,all.IsChecked==true));
                WriteProjects(projects);render();note.Text=remove?"已移除本機設定。":"已儲存。";
            }catch(Exception ex){note.Text=ex.Message;}
        };
        foot.Children.Add(PeekAction("刪除",()=>modify(true)));
        foot.Children.Add(PeekAction("儲存目前設定",async delegate{
            if(!rules)await RefreshWorkspace();
            if(d.IsVisible&&!locked)modify(false);
        }));
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        var open=Link(rules?"套用轉送":"開啟專案",delegate{},true);foot.Children.Add(open);
        open.Click+=async delegate{
            var item=selected();if(item==null)return;
            bool forward=rules||ports.IsChecked==true;
            try{if(!rules)ResolveLayouts(item.Windows,true);}
            catch(Exception ex){note.Text=ex.Message;return;}
            string profiles=!rules&&item.Windows.SelectMany(x=>x.Tabs).Any(x=>x.Linked)?NativeNotice:"";
            if(!Confirm(d,d.Title,(rules?"套用至 "+only.Target.Endpoint+"？":"重新登入右側列出的 "+item.Plans.Count+" 個 SSH 分頁？自動貼圖改為首次詢問。")+
                (forward?"\n將啟動清單中的轉送。遠端監聽可能因伺服器設定而對外開放。":"\n不啟動工作台轉送。")+profiles))return;
            try{
                if(rules){
                    root.IsEnabled=false;await RestoreRules(only,epoch,item.Plans[0]);note.Text="已套用，請至轉送面板管理。";
                    d.Close();
                }else{d.Close();ApplyLayouts(item.Windows,new Queue<SessionPlan>(item.Plans),forward);}
            }catch(Exception ex){
                if(d.IsVisible)note.Text="部分操作可能已完成，請核對。"+ex.Message;
                else Warn(ex.Message);
            }finally{root.IsEnabled=true;}
        };
        try{render();d.ShowDialog();}catch(Exception ex){Warn("無法載入專案。"+ex.Message);}
    }
 }
}
