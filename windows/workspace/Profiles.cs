using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Workstation {
 internal partial class Workspace {
    const string ProfileRoot=@"Software\SimonTatham\PuTTY\Sessions";
    static readonly StringComparer SameId=StringComparer.OrdinalIgnoreCase;
    static List<Site> nativeSites=new List<Site>();

    // PuTTY escapes bytes in the Windows ANSI code page, including the
    // leading dot. Do not interpret the key as a URI or a registry path.
    internal static string ProfileName(string id){
        if(String.IsNullOrEmpty(id)||id.Length>255||id[0]=='.'||id.IndexOfAny(new[]{'\\','*','?'})>=0||
            !Regex.IsMatch(id,@"\A(?:[\x21-\x24\x26-\x7e]|%[A-F0-9]{2})+\z"))
            throw new InvalidDataException("PuTTY 站台識別碼無效。");
        var bytes=new List<byte>();
        for(int i=0;i<id.Length;i++){
            if(id[i]!='%'){bytes.Add((byte)id[i]);continue;}
            var b=Convert.ToByte(id.Substring(i+1,2),16);
            if(b<32||b==127||(b<127&&" \\*?%".IndexOf((char)b)<0&&!(b==46&&i==0)))
                throw new InvalidDataException("PuTTY 站台識別碼無效。");
            bytes.Add(b);i+=2;
        }
        var name=Encoding.Default.GetString(bytes.ToArray());
        if(!Encoding.Default.GetBytes(name).SequenceEqual(bytes)||String.IsNullOrWhiteSpace(name)||
           SameId.Equals(name,"Default Settings")||Regex.IsMatch(name,@"[\p{Cc}\p{Cf}]"))
            throw new InvalidDataException("請使用具名的 PuTTY SSH 站台。");
        return name;
    }
    static string ProfileId(string name){
        var bytes=Encoding.Default.GetBytes(name);
        var id=new StringBuilder();
        foreach(byte b in bytes){
            if(b<33||b>126||"\\*?%".Contains((char)b)||b==46&&id.Length==0)id.Append('%').Append(b.ToString("X2"));
            else id.Append((char)b);
        }
        if(ProfileName(id.ToString())!=name)
            throw new IOException("此名稱無法用目前的 Windows 字碼儲存。請改用英數字，連結後可另設顯示名稱。");
        return id.ToString();
    }
#if TEST_BUILD
    static bool shareNewProfiles;
#else
    static bool shareNewProfiles=true;
#endif
    static Site CreateProfile(Site s){
        if(s.Linked||s.Via!=""||db.All.Any(x=>SameId.Equals(x.Via,s.Name)))
            throw new IOException("工作台跳板路徑請保留本機設定。");
        string id=ProfileId(s.Name);
        if(db.All.Any(x=>x!=s&&(SameId.Equals(x.Name,s.Name)||SameId.Equals(x.Profile,id))))
            throw new IOException("已有同名站台。請先選取原站台。");
        using(var child=Terminal.Start(s.Copy(),false,id)){
            if(!child.WaitForExit(5000)){
                child.Kill();
                throw new IOException("儲存逾時，請在完整 PuTTY 設定確認站台。");
            }
            if(child.ExitCode!=0)throw new IOException("無法建立 PuTTY 站台。請檢查名稱是否已存在，原設定會保留。");
        }
        var linked=s.Copy();linked.Profile=id;linked.KeyFile="";
        var result=NativeSite(linked);
        if(result.Endpoint!=s.Endpoint)throw new IOException("無法核對新站台，請開啟完整 PuTTY 設定確認。");
        return result;
    }
    void ShareSite(Site original){
        if(!Ask("把「"+original.Name+"」儲存為同名 PuTTY 原生站台？之後登入和終端設定由 PuTTY 管理。"))return;
        try{
            var s=CreateProfile(original);
            db.Update(original,s);RefreshProfiles();Edit(s);
            foreach(var view in windows)view.RefreshSites();
        }catch(Exception ex){Warn(ex.Message);}
    }
    static Site ReadProfile(RegistryKey root,string id,Site preferences){
        string title=ProfileName(id);
        using(var k=root==null?null:root.OpenSubKey(id)){
            if(k==null)throw new IOException("找不到 PuTTY 站台「"+title+"」。請確認原站台是否已改名或刪除。");
            Func<string,string,string> read=(key,fallback)=>Convert.ToString(k.GetValue(key,fallback,RegistryValueOptions.DoNotExpandEnvironmentNames));
            if(read("Protocol","")!="ssh")throw new IOException("PuTTY 站台「"+title+"」並非 SSH 連線。");
            var s=preferences==null?new Site{Name=title.Substring(0,Math.Min(64,title.Length)),Group="PuTTY"}:preferences.Copy();
            s.Profile=id;
            s.Host=read("HostName","").Trim();s.User=read("UserName","");
            int at=s.Host.LastIndexOf('@');
            if(at>=0){s.User=s.Host.Substring(0,at);s.Host=s.Host.Substring(at+1);}
            if(!Int32.TryParse(read("PortNumber","22"),out s.Port)||
               !Int32.TryParse(read("WorkstationPaste","1"),out s.Paste))
                throw new InvalidDataException("PuTTY 站台設定無效。");
            s.LegacyArrows=read("ShiftedArrowKeys","0")!="1";
            s.Agent=read("TryAgent","1")=="1";
            s.Check();
            return s;
        }
    }
    static List<Site> RegistrySites(RegistryKey root,ref int skipped){
        var result=new List<Site>();
        if(root!=null)foreach(var id in root.GetSubKeyNames().Take(2048)){
            if(SameId.Equals(id,"Default%20Settings"))continue;
            try{result.Add(ReadProfile(root,id,null));}
            catch(Exception ex){
                if(!(ex is IOException||ex is InvalidDataException||ex is ArgumentException||ex is UnauthorizedAccessException))throw;
                skipped++;
            }
        }
        return result;
    }
    static DateTime nextProfileRefresh;
    static void RefreshProfiles(){
        nextProfileRefresh=DateTime.UtcNow.AddSeconds(3);
#if !TEST_BUILD
        try{
            int skipped=0;
            using(var k=Registry.CurrentUser.OpenSubKey(ProfileRoot))nativeSites=RegistrySites(k,ref skipped);
            // Keep the endpoint preview current. Each actual launch also
            // rechecks the record even if the list has not been refreshed.
            var lookup=nativeSites.ToDictionary(s=>s.Profile,SameId);
            foreach(var s in db.All.Where(x=>x.Linked)){
                Site current;
                if(lookup.TryGetValue(s.Profile,out current)){
                    s.Host=current.Host;s.Port=current.Port;s.User=current.User;
                    s.LegacyArrows=current.LegacyArrows;s.Agent=current.Agent;s.Paste=current.Paste;
                }
            }
        }catch(Exception){nativeSites.Clear();} // still allow local sites and native setup
#endif
    }
    static IEnumerable<Site> SiteList(){
        var linked=new HashSet<string>(db.All.Where(x=>x.Linked).Select(x=>x.Profile),SameId);
        return db.All.Concat(nativeSites.Where(x=>!linked.Contains(x.Profile)));
    }
    void FinishProfileChange(string id){
        RefreshProfiles();
        foreach(var v in windows){
            if(v.active==null&&v.draft!=null&&SameId.Equals(v.draft.Profile,id))v.Edit(null);
            else v.RefreshSites();
        }
    }
    void ForgetPreferences(Site target){
        var stored=StoredSite(target);
        if(stored==null||!Ask("清除「"+stored.Name+"」的工作台偏好？PuTTY 原生站台會保留。"))return;
        try{db.Update(stored,null);FinishProfileChange(target.Profile);}
        catch(Exception e){Warn(e.Message);}
    }
    void DeleteNative(Site target){
        try{
            var site=target.Copy();
            string id=site.Profile,title=ProfileName(id);
            if(!SameDestination(site,NativeSite(site)))throw new IOException("站台已變更，請重新選取並確認主機。");
            if(!Ask("刪除 PuTTY 站台「"+title+"」？\n"+site.Endpoint+
                "\n\n會從 PuTTY 和工作台移除這個站台及其偏好，無法復原。已開啟的連線會保留。"))return;
            if(locked||closing)return;
            using(var root=Registry.CurrentUser.OpenSubKey(ProfileRoot,true)){
                if(!SameDestination(site,ReadProfile(root,id,null)))
                    throw new IOException("站台已變更，已取消刪除。");
                var stored=StoredSite(site);
                if(stored!=null)db.Update(stored,null);
                try{
                    // A PuTTY session is a single key. Never remove a subtree.
                    root.DeleteSubKey(id,true);
                }catch{
                    if(stored!=null)db.Update(null,stored);
                    throw;
                }
            }
            nativeSites.RemoveAll(x=>SameId.Equals(x.Profile,id));
            FinishProfileChange(id);
        }catch(Exception e){Warn(e.Message);}
    }
    static Site NativeSite(Site s){
        using(var k=Registry.CurrentUser.OpenSubKey(ProfileRoot))return ReadProfile(k,s.Profile,s);
    }
    static Site StoredSite(Site s){
        if(s==null)return null;
        if(s.Linked)return db.All.FirstOrDefault(x=>SameId.Equals(x.Profile,s.Profile));
        if(s.SiteId!="")return db.All.FirstOrDefault(x=>x.SiteId==s.SiteId);
        return null;
    }
    static string Destination(Site s){
        return (s.Production?"正式機   ":"")+(s.Linked?"PuTTY「"+ProfileName(s.Profile)+"」   ":"")+s.Endpoint;
    }
    const string NativeNotice="\nPuTTY 站台會沿用原生設定，包括代理、啟動指令及轉送。";
    // Re-read by identity, never by display name or matching host. Local
    // quick connections without a saved identity keep their one-off values.
    static Site Relaunch(Site previous){
        var saved=StoredSite(previous);
        if(saved==null&&!previous.Linked&&previous.SiteId!="")
            throw new IOException("原工作台站台已刪除，請重新選取連線。");
        var site=(saved??previous).Copy();
        if(site.Linked)site=NativeSite(site);
        site.Paste=Math.Min(1,site.Paste);
        site.Check();Route(site,db.All);
        return site;
    }
    static bool SameDestination(Site a,Site b){
        return a.Endpoint==b.Endpoint&&SameId.Equals(a.Profile,b.Profile)&&a.Via==b.Via;
    }
    static void ResolveLayouts(List<WindowLayout> items,bool project){
        Validate(items);
        foreach(var item in items)for(int i=0;i<item.Tabs.Count;i++){
            var old=item.Tabs[i];
            var site=Relaunch(old);
            if(project&&!SameDestination(old,site))
                throw new IOException("專案站台目的地已變更，請重新儲存專案。");
            item.Tabs[i]=site;
        }
    }
    void OpenProfile(Site site){
        try{OpenConfigured(null,NativeSite(site));}catch(Exception ex){Warn(ex.Message);}
    }
 }
}
