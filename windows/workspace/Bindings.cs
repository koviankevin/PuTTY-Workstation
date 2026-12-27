using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Serialization;

namespace Workstation {
 public class JobLink {
    public string Endpoint,Identity,Name="",Group="",Pane="";
    public int Accent;
    public bool Star;
    public long Started;
    public string Root="",Base="";
    internal JobLink Clone(){return (JobLink)MemberwiseClone();}
    [XmlIgnore] internal Session Direct;
    [XmlIgnore] internal int Epoch;
    [XmlIgnore] internal Session Scope;
    internal bool Legal(){
        return !String.IsNullOrEmpty(Identity)&&!String.IsNullOrEmpty(Endpoint)&&Name!=null&&Group!=null&&
            Name.Length<=55&&Group.Length<=32&&Accent>=0&&Accent<6&&
            !Regex.IsMatch(Name+Group+Endpoint+Identity,@"[\p{Cc}\p{Cf}]")&&
            (Pane==""||(Pane!=null&&Site.ValidTarget(Pane)&&Pane.Split('.').Length==4));
    }
 }
 [DataContract] internal class StartResult {
    [DataMember] public string key {get;set;}
    [DataMember] public string pane {get;set;}
    [DataMember] public string name {get;set;}
 }
 internal partial class Workspace {
    static List<JobLink> links;
    static string LinkPath {get{return Path.Combine(HomePath,"jobs.dat");}}
    static List<JobLink> Links(){
        if(links!=null)return links;
        var result=new List<JobLink>();
        if(File.Exists(LinkPath)){
            if(new FileInfo(LinkPath).Length>2097152)throw new InvalidDataException();
            result=Deserialize<List<JobLink>>(ProtectedData.Unprotect(File.ReadAllBytes(LinkPath),null,DataProtectionScope.CurrentUser));
            if(result==null||result.Count>500||result.Any(x=>x==null||!x.Legal()))throw new InvalidDataException();
        }
        return links=result;
    }
    static JobLink Linked(Session t,string key){
        try{return Links().FirstOrDefault(v=>v.Identity==key&&v.Endpoint==t.Target.LoginId&&
            (v.Scope!=null?v.Scope==t&&v.Epoch==t.Epoch:!String.IsNullOrEmpty(t.Target.User)));}
        catch(Exception){return null;}
    }
    static void SaveLink(Session t,string key,JobLink value){
        var old=Linked(t,key);
        var list=Links().Where(v=>v!=old).ToList();
        if(value!=null){
            value.Identity=key;value.Endpoint=t.Target.LoginId;
            if(!value.Legal())throw new InvalidDataException("請檢查工作名稱、分類與目標。");
            if(String.IsNullOrEmpty(t.Target.User))value.Scope=t;
            value.Epoch=value.Direct==null?t.Epoch:value.Direct.Epoch;
            list.Insert(0,value);
        }
        list=list.Take(500).ToList();
        var saved=list.Where(v=>v.Scope==null).ToList();
        if(value==null||value.Scope==null)
            Atomic(LinkPath,ProtectedData.Protect(Serialize(saved),null,DataProtectionScope.CurrentUser));
        links=list;
    }
    static void ForgetTransient(Session t){
        if(links==null)return;
        links.RemoveAll(v=>v.Scope==t);
        foreach(var link in links)if(link.Direct==t)link.Direct=null;
    }
    static string JobTitle(AiJob j){
        var link=j.Record==null?null:Linked(j.Tab,j.Key);
        return link==null||link.Name==""?j.Project:link.Name;
    }
    static string LinkHint(AiJob j){
        var link=Linked(j.Tab,j.Key);
        if(link==null)return "";
        string group=link.Group==""?"":link.Group+"   ·   ";
        if(link.Pane!=""){
            var ids=link.Pane.Split('.');
            return group+"tmux $"+ids[0]+"  @"+ids[2]+"  %"+ids[3];
        }
        return group+(link.Direct==null?"未綁定":Live(link.Direct,link.Epoch)?"本次連線分頁":"分頁已中斷");
    }
    static async Task<AiJob> BoundJob(AiJob origin){
        var link=Linked(origin.Tab,origin.Key);
        if(link==null||(link.Direct==null&&link.Pane==""))return null;
        if(!Live(origin.Tab,origin.Epoch))throw new IOException("工作來源已中斷。");
        if(link.Direct!=null){
            if(!Live(link.Direct,link.Epoch)||!SameLogin(link.Direct,origin.Tab))
                throw new IOException("綁定的分頁已中斷，請重新指定。");
            return new AiJob{Tab=link.Direct,Epoch=link.Epoch,Frame=origin.Frame};
        }
        var ids=link.Pane.Split('.');
        var row=await ResolvePane(new TmuxRow{Source=origin.Tab,Epoch=origin.Epoch,
            Id=ids[0],Created=ids[1],WindowId=ids[2],PaneId=ids[3]});
        if(Linked(origin.Tab,origin.Key)!=link)throw new IOException("綁定已變更。");
        return new AiJob{Tab=origin.Tab,Epoch=origin.Epoch,Frame=origin.Frame,Row=row};
    }
    void EditLink(Window owner,AiJob j){
        var t=j.Tab;var old=Linked(t,j.Key);
        var d=Sheet("工作綁定",590,545);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var box=Page("工作綁定",Tag(t.Target)+"    ·    "+j.Agent+"    ·    "+j.Record.ShortId);
        var name=Input(box,"顯示名稱",old==null?"":old.Name,55);
        var group=Input(box,"分類",old==null?"":old.Group,32);
        var accent=Choice(box,"標記顏色",new[]{"薄荷綠","天藍","琥珀","紫","珊瑚","黃綠"},old==null?0:old.Accent);
        var targets=new List<object>{null};
        var captions=new List<string>{"不綁定，僅保存名稱與分類"};
        int chosen=0;
        if(old!=null&&old.Pane!=""){targets.Add(old.Pane);captions.Add("保留   "+LinkHint(j));chosen=1;}
        foreach(var live in ConnectedTabs().Where(tab=>SameLogin(tab,t))){
            if(old!=null&&old.Direct==live&&Live(live,old.Epoch))chosen=targets.Count;
            var v=windows.First(x=>x.tabs.Contains(live));
            targets.Add(live);captions.Add("視窗 "+v.number+"  分頁 "+(v.tabs.IndexOf(live)+1)+"   ·   "+Tag(live.Target));
        }
        var target=Choice(box,"切換目標",captions.ToArray(),chosen);
        var note=Info("正在取得 tmux 清單…");box.Children.Add(note);root.Children.Add(Scroll(box));
        var save=Link("儲存",delegate{},true);
        d.ContentRendered+=async delegate{
            try{
                var rows=AiPanes(t,j.Epoch,await Query(t,j.Epoch,Sftp.AiList)).Where(r=>!r.Dead).ToArray();
                if(!d.IsVisible)return;
                foreach(var row in rows){
                    targets.Add(row.Key);captions.Add("tmux   "+row.Name+"   @"+row.WindowId+"  %"+row.PaneId+"    "+row.Command);
                }
                var idx=target.SelectedIndex;target.ItemsSource=captions.ToArray();target.SelectedIndex=idx;
                note.Text=String.IsNullOrEmpty(t.Target.User)?"帳號留空，只記到連線結束。":"指定 tmux 窗格可跨次連線接回。分頁只綁定到本次連線。";
            }catch(Exception){note.Text="無法取得 tmux 清單，仍可綁定分頁。";}
        };
        save.Click+=delegate{
            if(!Live(t,j.Epoch)||target.SelectedIndex<0)return;
            try{
                var obj=targets[target.SelectedIndex];
                SaveLink(t,j.Key,new JobLink{Star=old!=null&&old.Star,Started=old==null?0:old.Started,Base=old==null?"":old.Base,Root=old==null?"":old.Root,Name=name.Text.Trim(),Group=group.Text.Trim(),Accent=accent.SelectedIndex,
                    Direct=obj as Session,Pane=obj as string??""});
                d.Close();
            }catch(Exception e){note.Text="無法儲存。"+e.Message;}
        };
        if(old!=null)foot.Children.Add(Link("移除綁定與標記",delegate{
            try{SaveLink(t,j.Key,null);d.Close();}catch(Exception ex){note.Text=ex.Message;}
        }));
        foot.Children.Add(Link("取消",()=>d.Close()));foot.Children.Add(save);d.ShowDialog();
    }
    static async Task<Site> StartLinked(Session t,int epoch,bool claude,string directory,string name,StudioRow baseline=null){
        if(!FilePick.Absolute(directory)&&directory!=".")throw new IOException("目錄需為絕對路徑或 .");
        if(name.Length>55||Regex.IsMatch(name,@"[\p{Cc}\p{Cf}]"))throw new IOException("工作名稱無效。");
        long started=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var result=ReadReport<StartResult>(await Query(t,epoch,claude?Sftp.StartClaude:Sftp.StartCodex,directory));
        Guid id;
        if(result==null||!Guid.TryParseExact(result.key,"D",out id)||result.pane==null||
           !Site.ValidTarget(result.pane)||result.pane.Split('.').Length!=4)
            throw new IOException("無法確認啟動結果。請檢查 tmux、CLI 與 Codex 共用服務，重試前請先核對遠端工作。");
        string key=(claude?"claude.":"codex.")+result.key;
        SaveLink(t,key,new JobLink{Started=started,Name=name,Pane=result.pane,Accent=claude?2:0,
            Root=baseline==null?"":baseline.path,Base=baseline==null?"":baseline.key});
        var site=t.Target.Copy();site.Attach=result.pane;site.Launch=1;site.Check();
        return site;
    }
    void LaunchJob(Window owner,Session[] source,string folder=null){
        var tabs=source.Where(t=>Live(t,t.Epoch)).ToArray();
        if(tabs.Length==0)return;
        var epochs=tabs.Select(t=>t.Epoch).ToArray();
        var d=Sheet("啟動並綁定",660,682);d.Owner=owner;var root=Body(d);var footer=Footer(root);
        var page=Page("啟動並綁定","建立新的 tmux 工作階段並在新 SSH 分頁接回。請選擇信任的主機與專案。");
        var dest=Choice(page,"連線",tabs.Select(t=>Tag(t.Target)+"    "+t.Target.Endpoint).ToArray(),0);
        var tool=Choice(page,"工具",new[]{"Codex","Claude Code"},0);
        var dir=Input(page,"專案絕對路徑  ·  . 代表登入目錄",folder??tabs[0].Cwd??".",4096);
        dest.SelectionChanged+=delegate{if(dest.SelectedIndex>=0&&folder==null)dir.Text=tabs[dest.SelectedIndex].Cwd??".";};
        var name=Input(page,"工作名稱  ·  選填","",55);
        var capture=Flag(page,"記錄乾淨的 Git 起點，供審查及復原",true);
        var create=Flag(page,"先從 HEAD 新建獨立 worktree，自動記錄起點",false);
        var extra=new StackPanel{Visibility=Visibility.Collapsed};page.Children.Add(extra);
        var branch=Input(extra,"新分支","",120);var path=Input(extra,"新工作目錄絕對路徑","",4096);
        create.Click+=delegate{extra.Visibility=Vis(create.IsChecked==true);};
        var note=Info("需要 Python 3、tmux 和對應的 CLI。Codex 需共用 App Server，會先在遠端命名空工作。");
        page.Children.Add(note);root.Children.Add(Scroll(page));
        var start=Link("建立工作",delegate{},true);
        var cancel=Link("取消",()=>d.Close());footer.Children.Add(cancel);footer.Children.Add(start);
        bool busy=false;d.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){if(busy&&!locked)e.Cancel=true;};
        start.Click+=async delegate{
            int i=dest.SelectedIndex;if(i<0||busy||!Live(tabs[i],epochs[i]))return;
            busy=true;start.IsEnabled=cancel.IsEnabled=page.IsEnabled=false;note.Text="正在建立工作…";
            try{
                string destination=dir.Text;StudioRow baseline=null;
                if(create.IsChecked==true){
                    var current=await Studio(tabs[i],epochs[i],"trees",destination);
                    if(!Confirm(d,"新增 worktree",tabs[i].Target.Endpoint+"\n從 "+current.branch+"   "+Brief(current.key)+
                        " 建立 "+branch.Text+" 並在新目錄啟動 AI？若啟動失敗，工作目錄會保留。\n"+path.Text))return;
                    var created=await Studio(tabs[i],epochs[i],"create",current.path,current.key,current.branch,path.Text,branch.Text,"");
                    if(created.path!=path.Text||created.key!=current.key)throw new IOException("請核對工作目錄。");
                    destination=created.path;
                }
                if(capture.IsChecked==true||create.IsChecked==true){
                    try{baseline=await Studio(tabs[i],epochs[i],"baseline",destination);}
                    catch(IOException){
                        if(create.IsChecked==true||!Live(tabs[i],epochs[i])||
                           !Confirm(d,"無法記錄檢查點","請確認此目錄是受信任的工作區。沒有乾淨的 Git 起點，將無法逐區塊復原。仍要建立工作？\n"+destination))return;
                    }
                    if(baseline!=null&&(!FilePick.Absolute(baseline.path)||!ObjectId(baseline.key)))throw new InvalidDataException();
                }
                var site=await StartLinked(tabs[i],epochs[i],tool.SelectedIndex==1,destination,name.Text.Trim(),baseline);
                busy=false;if(!d.IsVisible||!Live(tabs[i],epochs[i]))return;
                d.Close();if(owner.IsVisible)owner.Close();
                if(!closing&&!locked){
                    var before=active;Open(site);
                    if(active!=null&&active!=before){
                        if(FilePick.Absolute(destination))active.Files.Directory=destination;
                        if(baseline!=null){active.ProjectDirectory=baseline.path;active.ProjectBranch=baseline.branch;}
                    }
                }
            }catch(Exception ex){note.Text="請先核對遠端 tmux 工作清單。"+ex.Message;}
            finally{busy=false;start.IsEnabled=cancel.IsEnabled=page.IsEnabled=true;}
        };
        d.ShowDialog();
    }
 }
}
