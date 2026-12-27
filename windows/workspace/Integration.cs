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
 internal sealed class CommandEntry {
    internal string Command,Output;
    internal int Status,Elapsed;
 }
 internal partial class Workspace {

    // Sent only after a preview; the user still has to press Enter in a shell.
    // Never interpolate a filename, transcript or remote title into these hooks.
    const string BashHook=@"if [[ -n $BASH_VERSION ]] && ! declare -F __pw_post >/dev/null; then __pw_post(){ local r=$? h s cmd; h=$(HISTTIMEFORMAT='%s ' builtin history 1); read -r _ s cmd <<< ""$h""; [[ $s =~ ^[0-9]+$ ]] || s=$(date +%s); printf '\033]777;PW+D;%s;%s;%s\007' ""$r"" ""$(( $(date +%s)-s ))"" ""$(printf '%s' ""$cmd"" | head -c 1200 | base64 | tr -d '\n')""; printf '\033]7;file://%s\007' ""$(printf '%s' ""$PWD"" | sed 's/%/%25/g;s/#/%23/g;s/?/%3F/g' | tr -d '[:cntrl:]')""; return ""$r""; }; PS0+=$'\033]777;PW+C\007'; PROMPT_COMMAND=(__pw_post ""${PROMPT_COMMAND[@]}""); fi";
    const string ZshHook=@"if [[ -n $ZSH_VERSION ]] && ! typeset -f __pw_post >/dev/null; then autoload -Uz add-zsh-hook; __pw_pre(){ __pw_s=$SECONDS; __pw_cmd=$1; printf '\033]777;PW+C\007'; }; __pw_post(){ local r=$?; printf '\033]777;PW+D;%s;%s;%s\007' ""$r"" ""$(( SECONDS-__pw_s ))"" ""$(printf '%s' ""$__pw_cmd"" | head -c 1200 | base64 | tr -d '\n')""; printf '\033]7;file://%s\007' ""$(printf '%s' ""$PWD"" | sed 's/%/%25/g;s/#/%23/g;s/?/%3F/g' | tr -d '[:cntrl:]')""; return ""$r""; }; add-zsh-hook preexec __pw_pre; add-zsh-hook precmd __pw_post; fi";
    static string PaneDirectory(Site site,string panes){
        foreach(var row in panes.Split('\n')){
            var f=row.TrimEnd('\r').Split(new[]{'|'},12);
            if(f.Length==12&&f[2]=="A"&&f[0].StartsWith("$")&&FilePick.Absolute(f[11])&&
               site.AttachedTo(f[0].Substring(1)+"."+f[1],f[10]))return f[11];
        }
        return null;
    }
    static string Segment(BinaryReader input,Encoding encoding){
        var h=input.ReadBytes(4);
        if(h.Length!=4||h[0]!=0||h[1]!=0)throw new InvalidDataException();
        int n=h[2]*256+h[3];var raw=input.ReadBytes(n);
        if(raw.Length!=n)throw new InvalidDataException();
        return encoding.GetString(raw);
    }
    static string CollectContext(Session t,byte[] bytes){
        using(var ms=new MemoryStream(bytes))using(var input=new BinaryReader(ms)){
            var hint=Segment(input,Encoding.UTF8);
            while(t.Recording&&ms.Position<ms.Length){
                string[] fields=Segment(input,Encoding.UTF8).Split(';');
                string value=Segment(input,Encoding.Unicode);
                int rc,elapsed;
                if(fields.Length!=3||!Int32.TryParse(fields[0],out rc)||!Int32.TryParse(fields[1],out elapsed)||
                    rc<0||rc>255||elapsed<0||elapsed>31536000)continue;
                string command;
                try{command=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(fields[2]));}
                catch(ArgumentException){continue;}catch(FormatException){continue;}
                if(command.Length==0||Regex.IsMatch(command,@"[\p{Cc}\p{Cf}]"))command="";
                t.Blocks.Insert(0,new CommandEntry{Command=command,Output=CleanText(value),Status=rc,Elapsed=elapsed});
                if(t.Blocks.Count>80)t.Blocks.RemoveAt(t.Blocks.Count-1);
                if(elapsed>=30&&t.Target.Notify&&(DateTime.UtcNow-t.LastAlert).TotalSeconds>=10){
                    t.LastAlert=DateTime.UtcNow;Notify("長指令完成",t.Target.Name+"   ·   "+elapsed+" 秒   ·   結束碼 "+rc,t);
                }
            }
            Uri uri;
            if(hint.StartsWith("file://")&&Uri.TryCreate(hint,UriKind.Absolute,out uri)&&uri.IsFile&&uri.Query==""&&uri.Fragment==""){
                string path=Uri.UnescapeDataString(uri.AbsolutePath);
                if(FilePick.Absolute(path))return path;
            }
            return null;
        }
    }
    async void ContextTick(Session t){
        if(!(t.Recording||t.Target.Follow&&t==active)||DateTime.UtcNow<t.NextContext||
            !t.Docked||t.Files.Busy||!Live(t,t.Epoch)||!w.IsEnabled)return;
        int epoch=t.Epoch;t.NextContext=DateTime.UtcNow.AddSeconds(2.5);
        try{
            string path=CollectContext(t,await Query(t,epoch,35));
            if(t!=active||!t.Target.Follow||!w.IsEnabled)return;
            if(t.Target.Attach!=null||t.Target.TmuxName!=null)
                path=PaneDirectory(t.Target,Encoding.UTF8.GetString(await Query(t,epoch,16)));
            if(!w.IsEnabled||active!=t||!Live(t,epoch)||t.Cwd==path)return;
            if(path==null){t.Cwd=null;return;}
            t.Cwd=path;
            if(t.Files.Open)Request(t,Sftp.List,path,null);
            else{t.Files.Directory=path;t.Files.Loaded=false;t.Files.Entries.Clear();}
        }catch(Exception){ /* Optional hints may be unavailable during login or reconnect. */ }
    }
    void Timeline(Window owner,Session t){
        int epoch=t.Epoch;
        var d=Sheet("Shell 整合",815,620);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var page=Page("指令時間軸","只在信任的 Shell 提示符啟用。可能含敏感輸出，只留本分頁最近 80 筆。離開 Shell 即移除掛鉤。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var find=Input(page,"搜尋指令或輸出","",160);
        var note=Info("從終端標記讀取，每筆最多 8192 字元。Bash 需啟用歷史記錄。");page.Children.Add(note);
        var body=new StackPanel();root.Children.Add(Scroll(body));
        Action render=delegate{
            body.Children.Clear();
            foreach(var entry in t.Blocks.Where(x=>(x.Command+"\n"+x.Output).IndexOf(find.Text,StringComparison.OrdinalIgnoreCase)>=0)){
                var item=entry;
                var row=new Expander{Header=item.Status+"    ·    "+item.Elapsed+" 秒    "+(item.Command==""?"（未取得指令）":item.Command),
                    Foreground=item.Status==0?previewMint:previewGold,Margin=new Thickness(5)};
                body.Children.Add(row);
                row.Expanded+=delegate{
                    if(row.Content!=null)return;
                    var part=new StackPanel();var actions=new WrapPanel();part.Children.Add(actions);
                    actions.Children.Add(PeekAction("複製輸出",delegate{try{Clipboard.SetText(item.Output);}catch(Exception ex){note.Text=ex.Message;}}));
                    actions.Children.Add(PeekAction("交給 AI…",()=>Handoff(d,t,ProjectRoot(t),"shell",item.Command+"\n"+item.Output)));
                    if(item.Command!=""&&Encoding.UTF8.GetByteCount(item.Command)<1200)
                        actions.Children.Add(PeekAction("重新填入…",async delegate{
                            if(!DraftPreview(d,"重新填入",t.Target.Endpoint+"   ·   遠端提供的指令，請核對。不會按 Enter。",item.Command)||!Live(t,epoch)||active!=t)return;
                            try{await ReadTool(t,Sftp.Paste,item.Command);d.Close();if(owner!=w)owner.Close();}
                            catch(Exception ex){note.Text=ex.Message;}
                        }));
                    var text=ReadOnlyText();text.Text=item.Output;text.MaxHeight=280;part.Children.Add(text);row.Content=part;
                };
            }
            if(body.Children.Count==0)body.Children.Add(Info(t.Recording?"尚無相符的指令區塊。":"選擇 Bash 或 Zsh，在終端按 Enter 啟用本次整合。"));
        };
        find.TextChanged+=delegate{render();};render();
        foreach(string shell in new[]{"Bash","Zsh"}){
            string line=shell=="Bash"?BashHook:ZshHook;
            foot.Children.Add(PeekAction(shell+"…",async delegate{
                if(!DraftPreview(d,"本次 Shell 整合",t.Target.Endpoint+"    ·    "+shell+"，不修改啟動檔。不自動送出。",line)||!Live(t,epoch)||active!=t)return;
                try{
                    await ReadTool(t,37,"1");if(!Live(t,epoch)||active!=t)return;
                    t.Recording=true;await ReadTool(t,Sftp.Paste,line);
                    if(d.IsVisible){d.Close();if(owner!=w)owner.Close();}
                }catch(Exception ex){note.Text=ex.Message;}
            }));
        }
        foot.Children.Add(PeekAction("停止接收並清空",async delegate{
            try{await ReadTool(t,37,"0");t.Recording=false;t.Blocks.Clear();render();note.Text="已清空。離開此 Shell 可移除遠端掛鉤。";}
            catch(Exception ex){note.Text=ex.Message;}
        }));
        foot.Children.Add(Link("關閉",()=>d.Close(),true));d.ShowDialog();
    }
 }
}
