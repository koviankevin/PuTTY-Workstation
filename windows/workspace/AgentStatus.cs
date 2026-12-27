using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;

namespace Workstation {
#pragma warning disable 0649 // Fields populated by DataContractJsonSerializer
 [DataContract] internal sealed class AgentRecord {
    [DataMember] public string key,tool,cwd,state;
    [DataMember] public long since;
    [DataMember] public string reason;
    public string Identity {get{return tool+"."+key;}}
    public string Name {get{return tool=="codex"?"Codex":"Claude Code";}}
    public string Origin {get{return tool=="codex"?"Codex App Server":"Claude Code CLI";}}
    public string ShortId {get{return key.Substring(0,Math.Min(10,key.Length));}}
    public WorkState State {
        get{
            switch(state){
              case "input":return WorkState.Input;
              case "approval":return WorkState.Approval;
              case "error":return WorkState.Error;
              case "running":return WorkState.Running;
              case "done":return WorkState.Complete;
              case "idle":return WorkState.Idle;
              case "stopped":return WorkState.Stopped;
              default:return WorkState.Unknown;
            }
        }
    }
    public string Details {
        get{
            string hint="";
            switch(State){
              case WorkState.Input:hint="需要回覆或處理對話框，請到原工作確認。";break;
              case WorkState.Approval:hint="請到原工作核對要求並決定是否核准。";break;
              case WorkState.Complete:hint="最近一輪已結束。請在原工作確認結果。";break;
              case WorkState.Error:hint="工具回報異常。請到原工作查看詳細原因。";break;
              case WorkState.Stopped:hint="最近一輪已停止或中斷。";break;
              case WorkState.Unknown:hint="這個版本未提供可辨識的狀態。";break;
            }
            return "回報來源    "+Origin+"\r\n工作代號    "+key+"\r\n工作目錄    "+
                (String.IsNullOrEmpty(cwd)?"未提供":cwd)+"\r\n\r\n"+hint+
                "\r\n\r\n可選「綁定與名稱」指定窗格或分頁，雙擊工作即可切換。";
        }
    }
 }
 [DataContract] internal sealed class AgentReport {
    [DataMember] public int version;
    [DataMember] public bool codex,claude,limited;
    [DataMember] public AgentRecord[] jobs;
    internal string Note {
        get{
            var parts=new List<string>();
            if(!codex)parts.Add("Codex 未連接");
            if(!claude)parts.Add("Claude 無回報");
            if(limited)parts.Add("每工具最多 32 項");
            return parts.Count==0?null:String.Join(" · ",parts);
        }
    }
 }
#pragma warning restore 0649
 internal partial class Workspace {
    internal static T ReadReport<T>(byte[] bytes){
        if(bytes.Length==0||bytes.Length>Sftp.Frame)throw new IOException("無資料，請確認遠端支援 Python 3 與 SSH 命令通道。");
        var quota=new XmlDictionaryReaderQuotas{MaxDepth=8,MaxStringContentLength=Sftp.Frame,
            MaxArrayLength=512,MaxNameTableCharCount=8192,MaxBytesPerRead=4096};
        using(var input=JsonReaderWriterFactory.CreateJsonReader(bytes,quota))
            return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(input);
    }
    internal static AgentReport ParseAgents(byte[] bytes){
        var r=ReadReport<AgentReport>(bytes);
        if(r==null||r.version!=1||r.jobs==null||r.jobs.Length>64)throw new InvalidDataException();
        var seen=new HashSet<string>();
        foreach(var item in r.jobs){
            if(item==null||(item.tool!="codex"&&item.tool!="claude")||
               !Regex.IsMatch(item.key??"",@"\A[a-zA-Z0-9_.:-]{1,160}\z")||
               !seen.Add(item.Identity))throw new InvalidDataException();
            if(!FilePick.Absolute(item.cwd)||Regex.IsMatch(item.cwd,@"[\p{Cc}\p{Cf}]"))item.cwd="";
        }
        return r;
    }
    internal static bool NeedsAction(WorkState state){
        return state==WorkState.Approval||state==WorkState.Input||state==WorkState.Error;
    }
    static async Task<AgentReport> ReadAgents(Session t,int epoch){
        var r=ParseAgents(await Query(t,epoch,Sftp.AgentStatus));
        t.RecentAgents=r.jobs;
        return r;
    }
    static TmuxWatch JobWatch(AiJob j){
        return j.Record==null?Watching(j.Tab,j.Row):j.Tab.Watches.FirstOrDefault(w=>w.AgentKey==j.Key);
    }
    static void Monitor(AiJob j){
        if(j.Record==null){ToggleWatch(j.Tab,j.Row,j.Frame);return;}
        var old=JobWatch(j);
        if(old!=null)j.Tab.Watches.Remove(old);
        else j.Tab.Watches.Add(new TmuxWatch{AgentKey=j.Key,State=j.State,Due=DateTime.UtcNow.AddSeconds(5)});
    }
    static string AgentTransition(TmuxWatch watcher,WorkState next){
        var prev=watcher.State;watcher.State=next;
        if(prev==next||next==WorkState.Unknown||next==WorkState.Running)return null;
        if(next==WorkState.Idle)return prev==WorkState.Running?"工作已回到閒置":null;
        return "工作"+workLabels[(int)next];
    }
    static void NotifyAgents(Session t,AgentReport report){
        foreach(var watch in t.Watches.Where(x=>x.AgentKey!=null).ToArray()){
            var item=report==null?null:report.jobs.FirstOrDefault(x=>x.Identity==watch.AgentKey);
            watch.Due=DateTime.UtcNow.AddSeconds(5);
            if(item==null){
                if(++watch.Failures>=3){
                    t.Watches.Remove(watch);Notify("已停止監看，工作狀態無法取得",t.Target.Name,t);
                }
                continue;
            }
            watch.Failures=0;
            var message=AgentTransition(watch,item.State);
            if(message!=null)Notify(message,t.Target.Name+"    ·    "+item.Name+"    ·    "+item.ShortId,t,item.Identity);
        }
    }
 }
}
