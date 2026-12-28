using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {

 internal partial class Workspace {

    static string ProjectRoot(Session t){
        if(t.Target.PaneMode!=0)return t.Files.Directory;
        return (t.Target.Follow?t.Cwd:null)??t.Files.Directory;
    }
    Session[] SearchScope(Window owner,Session[] tabsNow,string term){
        var d=Sheet("搜尋內容",736,498);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var page=Page("搜尋內容","搜尋所選分頁的終端與捲動記錄。");
        page.Children.Add(Info("關鍵字    "+term));
        var picks=tabsNow.Select(t=>Flag(page,Tag(t.Target)+"    "+t.Target.Endpoint+"    "+ProjectRoot(t),true)).ToArray();
        root.Children.Add(Scroll(page));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));
        foot.Children.Add(Link("開始搜尋",()=>d.DialogResult=true,true));
        bool run=d.ShowDialog()==true;
        return run&&!locked?tabsNow.Where((t,i)=>picks[i].IsChecked==true).ToArray():null;
    }
    static string[] MatchingLines(string body,string term){
        return body.Split('\n').Where(x=>x.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)
            .Take(31).Select(x=>CleanText(x.Substring(0,Math.Min(x.Length,300))).Trim()).ToArray();
    }
    async Task<int> ScanContents(Session t,string term,List<JumpResult> results){
        int epoch=t.Epoch,miss=0;string host=Tag(t.Target)+"   ·   "+t.Target.Endpoint;
        try{
            string history=Encoding.Unicode.GetString(await Query(t,epoch,Sftp.History));
            var lines=await Task.Run(()=>MatchingLines(history,term));
            if(lines.Length>30)miss++;
            foreach(string line in lines.Take(30)){
                results.Add(new JumpResult{Title=line,Keywords=term,Detail=host,Type="終端",
                    Run=()=>{if(Live(t,epoch)&&JumpTab(t)){
                        var owner=windows.FirstOrDefault(v=>v.active==t);
                        if(owner!=null)owner.SearchOutput(t,term);
                    }}});
            }
        }catch(Exception){miss++;}
        return miss;
    }
    static string TokenKind(string s){
        if(Regex.IsMatch(s,@"\A(?i:pid[:=])?[1-9][0-9]{0,6}\z"))return "process";
        var m=Regex.Match(s,@"\A((?:[0-9]{1,3}\.){3}[0-9]{1,3}|localhost):([0-9]{1,5})\z");
        if(m.Success&&Int32.Parse(m.Groups[2].Value)>0&&Int32.Parse(m.Groups[2].Value)<65536&&
           (m.Groups[1].Value=="localhost"||Uri.CheckHostName(m.Groups[1].Value)==UriHostNameType.IPv4))return "port";
        return "";
    }
    bool SmartToken(Session t,FilePick hit){
        string s=hit.Name.Trim('(',')','[',']',',',';');
        string kind=TokenKind(s);
        if(kind=="")return false;
        var menu=new ContextMenu();
        if(kind=="port"){
            var parts=s.Split(':');
            Menu(menu,"建立轉送    "+s,()=>Tunnels(t,parts[0],Int32.Parse(parts[1])));
        }else{
            string v=Regex.Replace(s,"(?i)^pid[:=]","");
            Menu(menu,"檢視程序    "+v,()=>InspectProcess(t,v));
        }
        Menu(menu,"當作檔名預覽",()=>PickedFile(t,hit));ShowPopup(menu,t);return true;
    }
    async void InspectProcess(Session t,string value){
        int epoch=t.Epoch;
        if(!Ask("讀取程序資訊？\n"+t.Target.Endpoint+"    "+value))return;
        try{
            var data=await Studio(t,epoch,"process",".",value);
            if(Live(t,epoch))PlainView(t.Target.Endpoint+"    "+value,CleanText(data.text));
        }catch(Exception ex){if(Live(t,epoch))Warn(ex.Message);}
    }
    static string WrapCommand(string text,string key){
        if(String.IsNullOrWhiteSpace(text)||Regex.IsMatch(text,@"[\p{Cc}\p{Cf}]")||
           !Regex.IsMatch(key,@"^[a-f0-9]{12}$"))throw new IOException("請輸入單行指令。");
        return "(printf '\\nPW+"+key+"\\n'; SECONDS=0; bash -c '"+text.Replace("'","'\\''")+
            "'; rc=$?; printf '\\nPW-"+key+" %s %ss\\n' \"$rc\" \"$SECONDS\"; exit \"$rc\")";
    }
    static string BlockOutput(string history){
        var rows=new List<string>();
        foreach(Match m in Regex.Matches(history,@"(?m)^PW\+([a-f0-9]{12})\r?\n([\s\S]*?)^PW-\1 (\d+) (\d+)s\r?$",RegexOptions.None,TimeSpan.FromSeconds(1))){
            rows.Add("結束碼 "+m.Groups[3].Value+"    ·    "+m.Groups[4].Value+" 秒    ·    "+m.Groups[1].Value+
                "\r\n\r\n"+m.Groups[2].Value.TrimEnd());
        }
        rows.Reverse();return String.Join("\r\n\r\n──────────────\r\n\r\n",rows);
    }
    void CommandBlocks(Session t){
        var d=Sheet("指令區塊",800,582);int epoch=t.Epoch;var root=Body(d);var foot=Footer(root);
        var page=Page("指令區塊","在 Bash 提示符使用。透過子 Shell 執行單行指令並加上可見標記，完成後回來讀取輸出、結束碼和秒數。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var command=Input(page,"單行指令  ·  不儲存，請勿填入密碼","",1700);
        var note=Info("只辨識終端捲動記錄內完整的標記。");page.Children.Add(note);
        var body=ReadOnlyText();root.Children.Add(body);
        foot.Children.Add(PeekAction("Shell 整合…",()=>Timeline(d,t)));
        foot.Children.Add(PeekAction("讀取結果",async delegate{
            try{
                var history=Encoding.Unicode.GetString(await Query(t,epoch,Sftp.History));
                body.Text=await Task.Run(()=>BlockOutput(history));note.Text=body.Text==""?"找不到完整區塊。":"最新結果在最上面。";
            }catch(Exception e){note.Text=e.Message;}
        }));
        foot.Children.Add(PeekAction("複製輸出",delegate{
            try{Clipboard.SetText(body.SelectionLength>0?body.SelectedText:body.Text);}catch(Exception){note.Text="無法寫入剪貼簿。";}
        }));
        foot.Children.Add(Link("預覽指令",async delegate{
            try{
                string line=WrapCommand(command.Text,Guid.NewGuid().ToString("N").Substring(0,12));
                if(!DraftPreview(d,"預覽指令",t.Target.Endpoint+"    ·    請確認在 Bash 提示符，不自動送出。",line)||
                    !Live(t,epoch)||active!=t)return;
                await ReadTool(t,Sftp.Paste,line);if(d.IsVisible)d.Close();
            }catch(Exception ex){note.Text=ex.Message;}
        },true));
        d.ShowDialog();
    }

 }
}
