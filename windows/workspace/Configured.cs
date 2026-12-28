using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    Process configuring;
    void CancelConfig(){
        var p=configuring;configuring=null;
        if(p!=null)try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}
    }
    static Site ConfiguredSite(Process process){
        var input=new BinaryReader(process.StandardOutput.BaseStream);
        byte[] data=input.ReadBytes(617);
        if(data.Length==0)return null; // cancelled before opening a terminal
        if(data.Length!=617||data[0]!='P'||data[1]!='W'||data[2]!='C'||data[3]!=2||
           data[4]>1||data[5]>2)throw new InvalidDataException("完整 PuTTY 設定回應不完整。");
        int port=data[6]<<24|data[7]<<16|data[8]<<8|data[9];
        var host=Encoding.Default.GetString(data,10,254).TrimEnd('\0');
        if(host==""||Regex.IsMatch(host,@"[\p{Cc}\p{Cf}]"))host="PuTTY";
        var id=Encoding.ASCII.GetString(data,264,256).TrimEnd('\0');
        if(id!=""&&data[4]==1){
            try{
                using(var root=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ProfileRoot)){
                    var linked=ReadProfile(root,id,null);
                    var user=Encoding.Default.GetString(data,520,97).TrimEnd('\0');
                    if(linked.Host==host&&linked.Port==port&&linked.User==user&&linked.Paste==data[5])return linked;
                }
            }catch(Exception){ /* An incompatible profile stays in this process only. */ }
        }
        return new Site{NativeConfig=true,OtherProtocol=data[4]==0,Host=host,
            Name=host.Length>64?host.Substring(0,63)+"…":host,Port=port,User="",Paste=data[5]};
    }
    void OpenConfigured(){
        if(draft.Linked){OpenProfile(draft);return;}
        if(String.IsNullOrWhiteSpace(Field("Host").Text)){OpenConfigured(null);return;}
        try{
            var s=Read();
            if(s.Via!="")throw new IOException("工作台跳板無法轉成原生代理，請從空白的新增連線開啟完整設定。");
            OpenConfigured(null,s);
        }catch(Exception ex){Note(ex.Message);}
    }
    async void OpenConfigured(bool? split,Site initial=null){
        if(locked||closing||configuring!=null||Blocked(active))return;
        var previous=active;
        Process process=null;
        Btn("Classic").IsEnabled=false;
        try{
            configuring=process=Terminal.Start(initial,true);
            var site=await Task.Run(()=>ConfiguredSite(process));
            if(configuring!=process||site==null||closing||locked||!w.IsVisible)return;
            if(site.Linked){
                var prefs=StoredSite(site);
                if(prefs!=null){var saved=NativeSite(prefs);if(saved.Endpoint==site.Endpoint)site=saved;}
            }
            var session=new Session(site,process);
            configuring=process=null;
            tabs.Add(session);savedClosing=false;
            if(split.HasValue&&active==previous&&active!=null&&!Split){
                side.Active=session;stacked=split.Value;Arrange(.5);Present();
            }else if(!Select(session)){
                tabs.Remove(session);session.Engine.Kill();session.Engine.Dispose();
                throw new IOException("目前分頁有待處理視窗，請關閉後再連線。");
            }
        }catch(Exception e){
            if(!locked&&!closing&&w.IsVisible)Warn(e.Message);
        }finally{
            if(configuring==process)CancelConfig();
            if(process!=null)process.Dispose();
            Btn("Classic").IsEnabled=true;
            RefreshProfiles();
            foreach(var view in windows)view.RefreshSites();
        }
    }
 }
}
