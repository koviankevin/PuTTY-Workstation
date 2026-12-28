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
        byte[] data=input.ReadBytes(264);
        if(data.Length==0)return null; // cancelled before opening a terminal
        if(data.Length!=264||data[0]!='P'||data[1]!='W'||data[2]!='C'||data[3]!=1||
           data[4]>1||data[5]>2)throw new InvalidDataException("完整 PuTTY 設定回應不完整。");
        int port=data[6]<<24|data[7]<<16|data[8]<<8|data[9];
        var host=Encoding.Default.GetString(data,10,data.Length-10).TrimEnd('\0');
        if(host==""||Regex.IsMatch(host,@"[\p{Cc}\p{Cf}]"))host="PuTTY";
        return new Site{NativeConfig=true,OtherProtocol=data[4]==0,Host=host,
            Name=host.Length>64?host.Substring(0,63)+"…":host,Port=port,User="",Paste=data[5]};
    }
    void OpenConfigured(){OpenConfigured(null);}
    async void OpenConfigured(bool? split){
        if(locked||closing||configuring!=null||Blocked(active))return;
        var previous=active;
        Process process=null;
        Btn("Classic").IsEnabled=false;
        try{
            configuring=process=Terminal.Start(null);
            var site=await Task.Run(()=>ConfiguredSite(process));
            if(configuring!=process||site==null||closing||locked||!w.IsVisible)return;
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
        }
    }
 }
}
