using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Xml;

namespace Workstation {
 internal partial class Workspace {
    static bool Live(Session t,int epoch){
        return !locked&&windows.Any(v=>!v.closing&&v.tabs.Contains(t))&&
            epoch==t.Epoch&&!t.Retrying&&!t.Engine.HasExited;
    }
    static Session[] ConnectedTabs(){
        return windows.Where(v=>!v.closing).SelectMany(v=>v.tabs)
            .Where(t=>t.Docked&&!t.Retrying&&!t.Engine.HasExited).Distinct().ToArray();
    }
    static async Task<byte[]> Query(Session t,int epoch,int op,string path="."){
        if(!Live(t,epoch))throw new IOException("連線已變更，請重新整理。");
        if(t.Files.Busy)throw new IOException("此分頁忙碌中，請稍後重試。");
        t.Files.Busy=true;
        try{
            byte[] bytes=await Task.Run(()=>Sftp.Operation(t.Engine,op,path));
            if(!Live(t,epoch))throw new IOException("連線已變更，請重新整理。");
            return bytes;
        }finally{t.Files.Busy=false;}
    }
    static string CleanText(string s){
        return Regex.Replace(s,@"(?![\r\n\t])[\p{Cc}\p{Cf}]","");
    }
    internal static T ReadReport<T>(byte[] bytes){
        if(bytes.Length==0||bytes.Length>Sftp.Frame)throw new IOException("無資料，請確認遠端支援 Python 3 與 SSH 命令通道。");
        var quota=new XmlDictionaryReaderQuotas{MaxDepth=8,MaxStringContentLength=Sftp.Frame,
            MaxArrayLength=512,MaxNameTableCharCount=8192,MaxBytesPerRead=4096};
        using(var input=JsonReaderWriterFactory.CreateJsonReader(bytes,quota))
            return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(input);
    }
    static bool JumpTab(Session t){
        var dest=windows.FirstOrDefault(v=>!v.closing&&v.tabs.Contains(t));
        if(dest==null||locked||!dest.Select(t))return false;
        if(dest.w.WindowState==WindowState.Minimized)dest.w.WindowState=WindowState.Normal;
        dest.w.Activate();dest.Slot(t).Refocus();return true;
    }
    bool DraftPreview(Window owner,string title,string label,string draft){
        var d=Sheet(title,760,490);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var note=Info(label);DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
        var b=ReadOnlyText();b.TextWrapping=TextWrapping.Wrap;b.Text=draft;root.Children.Add(b);
        foot.Children.Add(PeekAction("取消",()=>d.Close()));foot.Children.Add(Link("確認填入",()=>d.DialogResult=true,true));
        return d.ShowDialog()==true&&!locked;
    }
 }
}
