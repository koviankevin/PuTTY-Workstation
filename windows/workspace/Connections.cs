using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Workstation {
 internal partial class Workspace {
    // Parse only an endpoint. Never pass a pasted string to a command interpreter.
    static void ParseAddress(Site site){
        string text=site.Host;
        if(text.StartsWith("ssh://",StringComparison.OrdinalIgnoreCase))text=text.Substring(6);
        int at=text.IndexOf('@');
        if(at>=0){
            string user=text.Substring(0,at);
            if(user==""||(!String.IsNullOrEmpty(site.User)&&site.User!=user))
                throw new ArgumentException("請確認主機欄與使用者欄的帳號一致。");
            site.User=user;text=text.Substring(at+1);
        }
        string port=null;
        if(text.StartsWith("[")){
            int end=text.IndexOf(']');
            if(end<2||text.IndexOf(':',0,end)<0||(end+1<text.Length&&text[end+1]!=':'))
                throw new ArgumentException("IPv6 位址及連接埠請用 [::1]:22 的格式。");
            if(end+1<text.Length)port=text.Substring(end+2);
            text=text.Substring(1,end-1);
        }else if(text.IndexOf(':')>=0&&text.IndexOf(':')==text.LastIndexOf(':')){
            int i=text.IndexOf(':');port=text.Substring(i+1);text=text.Substring(0,i);
        }
        if(port!=null){
            int n;
            if(!Regex.IsMatch(port,@"\A[0-9]{1,5}\z")||!Int32.TryParse(port,out n)||n<1||n>65535)
                throw new ArgumentException("連接埠範圍為 1 到 65535。");
            if(site.Port!=22&&site.Port!=n)throw new ArgumentException("兩個連接埠設定不同，請確認後再連線。");
            site.Port=n;
        }
        site.Host=text;
    }

    // Only copy connection settings. Do not expand environment variables, read
    // private key contents or import commands, forwarding or trust decisions.
    static Site Imported(string name,string host,string user,string port,string key,string source){
        int number;
        if(!Int32.TryParse(port,out number))return null;
        var s=new Site{Name=name,Host=host,User=user,Port=number,Group=source,Agent=false};
        if(!String.IsNullOrEmpty(key)&&Regex.IsMatch(key,@"\A[A-Za-z]:[\\/][^:""\p{Cc}]+\.ppk\z",RegexOptions.IgnoreCase))
            s.KeyFile=key.Replace('/','\\');
        try{s.Check();return s;}catch(ArgumentException){return null;}
    }
    static List<Site> RegistrySites(RegistryKey root,ref int skipped){
        if(root==null)return new List<Site>();
        var list=new List<Site>();
        foreach(string raw in root.GetSubKeyNames().Take(2048)){
            using(var key=root.OpenSubKey(raw)){
                if(key==null)continue;
                Func<string,string,string> read=(name,fallback)=>Convert.ToString(key.GetValue(name,fallback,RegistryValueOptions.DoNotExpandEnvironmentNames));
                string title=Uri.UnescapeDataString(raw);
                if(title=="Default Settings")continue;
                var site=read("Protocol","ssh")=="ssh"&&read("ProxyMethod","0")=="0"&&
                    read("ProxyType","0")=="0"?
                    Imported(title,read("HostName",""),read("UserName",""),read("PortNumber","22"),
                             read("PublicKeyFile",""),"PuTTY"):null;
                if(site==null){skipped++;continue;}
                site.Agent=read("TryAgent","1")=="1";
                list.Add(site);
            }
        }
        return list;
    }
    sealed class SshBlock {
        internal string[] Hosts;
        internal Dictionary<string,string> Data=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    }
    static List<Site> OpenSshSites(string config,ref int skipped){
        if(config.Length>1048576)throw new InvalidDataException("設定檔超過 1 MiB。");
        var aliases=new List<string>();
        var current=new SshBlock{Hosts=new[]{"*"}};
        var blocks=new List<SshBlock>{current};
        foreach(string raw in config.Split('\n')){
            var line=raw.Trim();
            if(line==""||line[0]=='#')continue;
            var entry=Regex.Match(line,@"\A([a-zA-Z0-9]+)(?:\s*=\s*|\s+)(.+)\z");
            if(!entry.Success)throw new InvalidDataException("無法解析設定檔，請選擇僅含 Host 區段的檔案。");
            string key=entry.Groups[1].Value.ToLowerInvariant();
            var value=entry.Groups[2].Value.Trim();
            int comment=value.IndexOf(" #",StringComparison.Ordinal);
            if(comment>=0)value=value.Substring(0,comment).Trim();
            if(value.Length>=2&&value[0]=='"'&&value.EndsWith("\""))value=value.Substring(1,value.Length-2);
            if(key=="include"||key=="match")
                throw new InvalidDataException("為避免錯過跳板設定，請先將要匯入的 Host 獨立列出。此處不處理 Include 或 Match。");
            if(key=="host"){
                current=new SshBlock{Hosts=Regex.Split(value,@"\s+")};blocks.Add(current);
                foreach(var name in current.Hosts){
                    if(name=="*")continue;
                    if(!Regex.IsMatch(name,@"\A[a-zA-Z0-9_.-]{1,64}\z"))
                        throw new InvalidDataException("支援具名 Host 和 Host *。請將萬用字元或排除規則改成具名站台後再匯入。");
                    aliases.Add(name);
                }
                if(aliases.Count>1024||blocks.Count>1024)throw new InvalidDataException("單次最多 1,024 組 Host。");
            }else if(new[]{"hostname","user","port","identityfile","proxycommand","proxyjump","identitiesonly"}.Contains(key)
                     &&!current.Data.ContainsKey(key))current.Data.Add(key,value);
        }
        var list=new List<Site>();
        foreach(var alias in aliases.Distinct(StringComparer.OrdinalIgnoreCase)){
            var settings=new Dictionary<string,string>();
            foreach(var block in blocks.Where(x=>x.Hosts.Contains("*")||x.Hosts.Contains(alias,StringComparer.OrdinalIgnoreCase)))
                foreach(var pair in block.Data)if(!settings.ContainsKey(pair.Key))settings.Add(pair.Key,pair.Value);
            Func<string,string,string> get=(key,fallback)=>settings.ContainsKey(key)?settings[key]:fallback;
            if(!String.Equals(get("proxycommand","none"),"none",StringComparison.OrdinalIgnoreCase)){skipped++;continue;}
            var site=Imported(alias,get("hostname",alias),get("user",""),get("port","22"),get("identityfile",""),"OpenSSH");
            if(site==null){skipped++;continue;}
            var via=get("proxyjump","none");
            if(!String.Equals(via,"none",StringComparison.OrdinalIgnoreCase))site.Via=via;
            site.Agent=String.Equals(get("identitiesonly","no"),"no",StringComparison.OrdinalIgnoreCase);
            list.Add(site);
        }
        return list;
    }
    static List<Site> NewSites(IEnumerable<Site> choices,List<Site> existing,ref int skipped){
        var names=new HashSet<string>(existing.Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
        var result=new List<Site>();
        foreach(var site in choices)if(names.Add(site.Name))result.Add(site);else skipped++;
        // Resolve jumps exclusively against this import. A name collision
        // must not silently send traffic through a different local site.
        foreach(var site in result.ToArray()){
            try{Route(site,result);}
            catch(IOException){result.Remove(site);skipped++;}
        }
        return result;
    }
    void ImportSites(){
        var d=Sheet("匯入 SSH 站台",715,540);
        var root=Body(d);var foot=Footer(root);
        var page=Page("匯入 SSH 站台","僅加入勾選的新站台。同名略過。保留帳號、主機、埠與相容的本機 PPK 路徑。請另行確認登入方式、跳板和正式機標記。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var actions=new StackPanel{Orientation=Orientation.Horizontal};page.Children.Add(actions);
        var status=Info("不匯入密碼、信任紀錄、啟動指令及轉送規則。");
        page.Children.Add(status);
        var lines=new StackPanel();root.Children.Add(Scroll(lines));
        var items=new Dictionary<Site,CheckBox>();
        Action<bool> preview=fromFile=>{
            try{
                int skipped=0;
                List<Site> found;
                if(fromFile){
                    var picker=new OpenFileDialog{Title="選擇 OpenSSH config",Filter="SSH config|config;*.conf|所有檔案|*.*"};
                    if(picker.ShowDialog(d)!=true)return;
                    using(var input=new FileStream(picker.FileName,FileMode.Open,FileAccess.Read,FileShare.Read)){
                        if(input.Length>1048576)throw new InvalidDataException("設定檔超過 1 MiB。");
                        using(var reader=new StreamReader(input,new UTF8Encoding(false,true)))found=OpenSshSites(reader.ReadToEnd(),ref skipped);
                    }
                }else using(var key=Registry.CurrentUser.OpenSubKey(@"Software\SimonTatham\PuTTY\Sessions"))
                    found=RegistrySites(key,ref skipped);
                var add=NewSites(found,db.All,ref skipped);
                items.Clear();lines.Children.Clear();
                foreach(var s in add){
                    var box=Flag(lines,s.Name+"    ·    "+s.Endpoint+(s.Via==""?"":"    經 "+s.Via)+(s.KeyFile==""?"":"    PPK"),false);
                    box.ToolTip=s.Endpoint+"\n"+(s.KeyFile!=""?s.KeyFile:"未指定本機 PPK")+(s.Agent?"    ·    Pageant":"");
                    items.Add(s,box);
                }
                status.Text="可加入 "+items.Count+" 個    ·    略過 "+skipped+" 個。請同時勾選所需的跳板。";
            }catch(Exception e){items.Clear();lines.Children.Clear();status.Text=e.Message;}
        };
        actions.Children.Add(Link("從傳統 PuTTY",()=>preview(false)));
        actions.Children.Add(Link("從 OpenSSH 檔案…",()=>preview(true)));
        actions.Children.Add(Link("全選",()=>{foreach(var box in items.Values)box.IsChecked=true;}));
        foot.Children.Add(Link("取消",d.Close));
        foot.Children.Add(Link("加入勾選項目",()=>{
            if(locked)return;
            try{
                var selected=items.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
                if(selected.Count==0){status.Text="請先選擇站台。";return;}
                foreach(var s in selected)Route(s,selected);
                db.Replace(db.All.Concat(selected).ToList());
                foreach(var v in windows)v.RefreshSites();
                d.Close();Note("已加入 "+selected.Count+" 個站台。",true);
            }catch(Exception ex){status.Text=ex.Message;}
        },true));
        d.ShowDialog();
    }
 }
}
