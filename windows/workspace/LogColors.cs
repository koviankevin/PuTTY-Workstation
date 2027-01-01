using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Workstation {
 internal partial class Workspace {
    internal sealed class LogColors {
        internal readonly string[] Rules;
        readonly Regex pattern,red;
        internal static readonly LogColors Default=new LogColors(new[]{"ERROR, FATAL, FAIL, FAILED, FAILURE, PANIC, EXCEPTION","WARNING, WARN","PASS, OK, SUCCESS"});
        static string Terms(string list){
            if(list==null||list.Length>320)throw new InvalidDataException();
            var values=list.Split(',', '，').Select(x=>x.Trim()).Where(x=>x!="").Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x=>x.Length).ToArray();
            if(values.Length>16)throw new IOException("每種顏色最多 16 個關鍵字。");
            return values.Length==0?"(?!)":String.Join("|",values.Select(x=>
                (Regex.IsMatch(x,@"^\w")?@"\b":"")+Regex.Escape(x)+(Regex.IsMatch(x,@"\w$")?@"\b":"")));
        }
        internal LogColors(string[] rules){
            if(rules.Length!=3)throw new InvalidDataException();
            Rules=rules;var opts=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
            red=new Regex(Terms(rules[0]),opts,TimeSpan.FromMilliseconds(80));
            pattern=new Regex("(?<r>"+Terms(rules[0])+")|(?<y>"+Terms(rules[1])+")|(?<g>"+Terms(rules[2])+")",opts,TimeSpan.FromMilliseconds(80));
        }
        internal bool IsError(string text){
            try{return red.IsMatch(text);}catch(RegexMatchTimeoutException){return false;}
        }
        internal bool Paint(TextBlock view,string text){
            int offset=0,count=0;
            try{
                foreach(Match m in pattern.Matches(text)){
                    if(++count>180)break;
                    if(m.Index>offset)view.Inlines.Add(new Run(text.Substring(offset,m.Index-offset)));
                    view.Inlines.Add(new Run(m.Value){Foreground=m.Groups["r"].Success?ColorOf("#FF948B"):m.Groups["y"].Success?previewGold:previewMint});
                    offset=m.Index+m.Length;
                }
            }catch(RegexMatchTimeoutException){}
            if(offset==0)return false;
            if(offset<text.Length)view.Inlines.Add(new Run(text.Substring(offset)));
            return true;
        }
        internal static LocalRecord Store(Session t){
            using(var key=new MemoryStream(Encoding.UTF8.GetBytes(Receipt.SiteKey(t))))
                return new LocalRecord("LogColors",Path.Combine(HomePath,"LogColors",FileTask.Hash(key)+".dat"));
        }
        internal static LogColors Load(Session t){
            try{
                if(!Directory.Exists(Path.Combine(HomePath,"LogColors")))return Default;
                using(var record=Store(t))return File.Exists(record.FileName)?new LogColors(record.Read<string[]>()):Default;
            }catch(Exception){return Default;}
        }
    }
    LogColors ColorSettings(Window owner,Session t,LogColors current){
        var d=Sheet("日誌標色",610,450);d.Owner=owner;var body=Body(d);var foot=Footer(body);
        var head=Page("日誌標色","以逗號分隔完整關鍵字，忽略大小寫。紅色也套用到「只看錯誤」與錯誤跳轉。通知規則另設。");
        var inputs=new[]{"紅色 · 錯誤","黃色 · 警告","綠色 · 通過"}.Select((v,i)=>Input(head,v,current.Rules[i],320)).ToArray();
        var note=Info("依站台帳號儲存，其他已開啟的預覽下次開啟時套用。");head.Children.Add(note);body.Children.Add(Scroll(head));
        var result=current;
        foot.Children.Add(PeekAction("預設",()=>{for(int i=0;i<3;i++)inputs[i].Text=LogColors.Default.Rules[i];}));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));
        foot.Children.Add(Link("儲存",()=>{
            try{
                var rules=new LogColors(inputs.Select(x=>x.Text).ToArray());
                using(var record=LogColors.Store(t))record.Write(rules.Rules);
                result=rules;d.Close();
            }catch(Exception ex){note.Text=ex.Message;}
        },true));
        d.ShowDialog();return result;
    }
 }
}