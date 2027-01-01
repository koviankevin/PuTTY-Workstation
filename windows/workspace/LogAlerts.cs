using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Workstation {
 internal partial class Workspace {
    sealed class LogAnchor {
        internal string Path,Directory,Name,Digest;
        internal long Start;
        internal int Length,Row,Count;
        internal TextSlice Read(Session t){
            var entry=FindRemote(t,Directory,Name);
            if(entry.Folder||entry.Size<(ulong)(Start+Length))throw new IOException("日誌已輪替，原記錄已不在此位置。");
            long begin=Math.Max(0,Start-65536);
            int prefix=(int)(Start-begin);
            int after=(int)Math.Min(65536L,(long)entry.Size-Start-Length);
            var bytes=new byte[prefix+Length+after];
            using(var reader=new Sftp.Reader(t.Engine,Path)){
                reader.Seek(begin);
                if(reader.Read(bytes,bytes.Length)!=bytes.Length)throw new IOException("日誌讀取不完整。");
            }
            return Context(bytes,prefix,begin,(long)entry.Size);
        }
        internal TextSlice Context(byte[] bytes,int prefix,long begin,long size){
            using(var input=new MemoryStream(bytes,prefix,Length,false))if(FileTask.Hash(input)!=Digest)
                throw new IOException("日誌內容已改變，無法確認原來的行。");
            int hit=prefix;
            for(int i=1;i<Row;i++){
                while(hit<prefix+Length&&bytes[hit]!=10&&bytes[hit]!=13)hit++;
                if(hit>=prefix+Length)throw new IOException("日誌行號已變更。");
                if(bytes[hit++]==13&&hit<prefix+Length&&bytes[hit]==10)hit++;
            }
            int left=hit,right=hit,focus=1;
            for(int i=hit-1;i>=0;i--){
                if(bytes[i]==10||bytes[i]==13&&(i+1==bytes.Length||bytes[i+1]!=10)){
                    if(focus==11){left=i+1;break;}focus++;
                }
                left=i;
            }
            while(left<hit&&(bytes[left]&192)==128)left++;
            for(int rows=0;right<bytes.Length&&rows<11;){
                int c=bytes[right++];
                if(c==13&&right<bytes.Length&&bytes[right]==10)right++;
                if(c==10||c==13)rows++;
            }
            // The additional context could end in a partial UTF-8 character.
            if(right>prefix+Length&&right==bytes.Length){
                int p=right-1;while(p>prefix+Length&&(bytes[p]&192)==128)p--;
                int need=bytes[p]<128?1:bytes[p]<224?2:bytes[p]<240?3:4;
                if(right-p<need)right=p;
            }
            var page=TextSlice.Decode(bytes,left,right,begin,size);
            page.FocusLine=focus;return page;
        }
    }
    sealed class LogWatch {
        internal string[] Words=new string[0];
        internal bool Enabled {get{return Words.Length!=0;}}
        long edge;
        internal LogWatch Copy(){return (LogWatch)MemberwiseClone();}
        internal void Reset(long end){edge=end;}
        internal LogAnchor Match(TextSlice slice,bool rotated,string path,string directory,string name){
            var bytes=slice.TailBytes;
            long after=rotated||slice.End<edge?slice.Start:Math.Max(edge,slice.Start);
            edge=slice.End;
            if(!Enabled||bytes==null||bytes.Length==0||after>=slice.End)return null;
            int row=0,first=0,count=0;
            // Use wire offsets (including CRLF). A match split across two
            // polls counts once, when the final byte arrives.
            for(int start=0;start<bytes.Length;){
                int end=start;
                while(end<bytes.Length&&bytes[end]!=10&&bytes[end]!=13)end++;
                row++;
                if(slice.Start+end>after){
                    string value=Encoding.UTF8.GetString(bytes,start,end-start);
                    int before=(int)Math.Max(0,after-slice.Start-start);
                    int prefix=Encoding.UTF8.GetCharCount(bytes,start,Math.Min(end-start,before));
                    foreach(string term in Words){
                        int pos=value.LastIndexOf(term,StringComparison.OrdinalIgnoreCase);
                        if(pos>=0&&pos+term.Length>prefix){
                            if(first==0)first=row;
                            count++;break;
                        }
                    }
                }
                if(end<bytes.Length&&bytes[end]==13&&end+1<bytes.Length&&bytes[end+1]==10)end++;
                start=end+1;
            }
            if(first==0)return null;
            using(var mem=new MemoryStream(bytes))return new LogAnchor{Start=slice.Start,Length=bytes.Length,
                Digest=FileTask.Hash(mem),Row=first,Count=count,Path=path,Directory=directory,Name=name};
        }
    }
    bool ConfigureWatch(Window owner,LogWatch watch,long size){
        var d=Sheet("日誌通知",570,330);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page("通知關鍵字","只提醒新命中的行。啟用即開始追蹤，切換預覽分頁後仍會檢查。關閉此預覽即結束。");
        var input=Input(page,"用逗號分隔，忽略大小寫",watch.Enabled?String.Join(", ",watch.Words):"ERROR, FATAL, Build failed",320);
        var note=Info("每次檢查合併為一則通知。Windows 通知不顯示日誌原文。");
        page.Children.Add(note);root.Children.Add(Scroll(page));
        if(watch.Enabled)foot.Children.Add(PeekAction("停止通知",()=>{watch.Words=new string[0];d.DialogResult=true;}));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));
        foot.Children.Add(Link("啟用通知",()=>{
            var words=input.Text.Split(',', '，').Select(s=>s.Trim()).Where(s=>s!="").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(words.Length==0||words.Length>12){note.Text="請輸入 1 至 12 個關鍵字。";return;}
            watch.Words=words;watch.Reset(size);d.DialogResult=true;
        },true));
        return d.ShowDialog()==true;
    }
    static async void OpenNotice(Notice notice){
        if(locked||!inbox.Contains(notice)||(notice.Anchor==null&&notice.Open==null))return;
        var t=notice.Tab;var anchor=notice.Anchor;
        var host=windows.FirstOrDefault(v=>v.tabs.Contains(t)&&!v.closing&&v.w.IsEnabled);
        if(t==null||host==null)return;
        try{
            if(!JumpTab(t))return;
            if(notice.Open!=null){notice.Read=true;MarkNotices();notice.Open(host,t);return;}
            if(t.Files.Busy){host.Warn("檔案通道忙碌，請稍後從通知中心再開啟。");return;}
            t.Files.Busy=true;TextSlice page;
            try{page=await Task.Run(()=>anchor.Read(t));}finally{FinishRequest(t);}
            if(notice.Tab!=t||locked||host.active!=t||host.closing)return;
            notice.Read=true;MarkNotices();
            await host.ShowText(host.w,t,notice.Epoch,anchor.Path,anchor.Directory,anchor.Name,page);
        }catch(Exception ex){if(!locked&&!host.closing)host.Warn(ex.Message);}
    }
 }
}
