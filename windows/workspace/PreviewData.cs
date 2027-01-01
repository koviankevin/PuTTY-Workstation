using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Workstation {
 internal enum Slice { First, Previous, Next, Tail }
 internal sealed class TextSlice {
    internal long Start,End,Size;
    internal string Text;
    internal byte[] Head,Foot;
    internal byte[] TailBytes;
    internal long FirstNumber=1;
    internal int FocusLine;
    internal bool Numbered;
    internal static TextSlice Locate(Session t,string path,ulong length,int target){
        long edge=0;int first=1;
        while(edge<8*1024*1024){
            var page=Read(t,path,length,Slice.Next,edge);
            int breaks=page.Text.Count(c=>c=='\n');
            int last=first+breaks-(page.Text.EndsWith("\n",StringComparison.Ordinal)?1:0);
            if(target>=first&&target<=last){
                page.FirstNumber=first;page.FocusLine=target;page.Numbered=true;return page;
            }
            if(page.End<=edge||page.End>=page.Size)throw new IOException("指定行號超過檔案範圍。");
            first+=breaks;edge=page.End;
        }
        throw new IOException("行號定位最多讀取開頭 8 MiB。");
    }
    internal bool Limited;
    internal const int Block=256*1024;
    const int TailLimit=8*Block;
    static int LastLines(byte[] bytes,int n){
        int i=n-1,lines=0;
        if(i>=0&&bytes[i]=='\n')i--;
        for(;i>=0;i--)if(bytes[i]=='\n'&&++lines==500)return i+1;
        return -1;
    }
    internal static TextSlice Read(Session t,string path,ulong length,Slice mode,long boundary,TextSlice adjacent=null){
        if(length>Int64.MaxValue)throw new IOException("主機未提供可定位的檔案大小。");
        long size=(long)length;
        bool tail=mode==Slice.Tail,back=tail||mode==Slice.Previous;
        if(boundary<0||boundary>size)throw new IOException("檔案長度已變更，請重新整理。");
        long edge=mode==Slice.First?0:tail?size:boundary;
        // Keep the same snapshot while browsing. Read a short overlap to
        // reject a changed boundary before joining pages after log rotation.
        byte[] overlap=adjacent==null?new byte[0]:back?adjacent.Head:adjacent.Foot;
        int block=adjacent==null?Block:64*1024;
        while(true){
            long offset=back?Math.Max(0,edge-block):edge;
            int count=(int)Math.Min(block,back?edge-offset:size-offset);
            byte[] bytes=new byte[count+overlap.Length];
            if(count>0)using(var input=new Sftp.Reader(t.Engine,path)){
                input.Seek(back?offset:offset-overlap.Length);
                if(input.Read(bytes,bytes.Length)!=bytes.Length)throw new IOException("檔案讀取不完整，請重新整理。");
                for(int i=0;i<overlap.Length;i++)
                    if(bytes[(back?count:0)+i]!=overlap[i])throw new IOException("檔案已變更，請按「檔尾」重新讀取。");
                if(!back&&overlap.Length>0)Buffer.BlockCopy(bytes,overlap.Length,bytes,0,count);
            }
            int start=0,end=count;bool limited=false;
            if(tail){
                int at=LastLines(bytes,count);
                if(at>=0)start=at;
                else if(offset>0&&block<TailLimit){block*=2;continue;}
                else if(offset>0)limited=true;
            }
            // Adjacent pages meet at a line boundary or a complete UTF-8 code point.
            if(back&&offset>0&&start==0){
                int line=Array.IndexOf(bytes,(byte)10,0,count);
                if(line>=0&&line<count-1)start=line+1;
                else while(start<count&&(bytes[start]&192)==128)start++;
            }
            if(!back&&count>0&&offset+count<size){
                int line=Array.LastIndexOf(bytes,(byte)10,count-1,count);
                if(line>=0)end=line+1;
                else {
                    int p=count-1;
                    while(p>0&&(bytes[p]&192)==128)p--;
                    int need=bytes[p]<128?1:bytes[p]<224?2:bytes[p]<240?3:4;
                    if(count-p<need)end=p;
                }
            }
            if(adjacent!=null){
                // Bound the number of rows added in a single scroll step.
                int lines=0;
                if(back){
                    for(int i=end-2;i>=start;i--)if(bytes[i]==10&&++lines==1000){start=i+1;break;}
                }else{
                    for(int i=start;i<end;i++)if(bytes[i]==10&&++lines==1000){end=i+1;break;}
                }
            }
            var slice=Decode(bytes,start,end,offset,size,limited);
            if(tail){
                slice.TailBytes=new byte[end-start];
                Buffer.BlockCopy(bytes,start,slice.TailBytes,0,end-start);
            }
            return slice;
        }
    }
    // A cursor is independent of scrollback. Keep the display bounded while
    // passing every complete incoming byte to the keyword matcher.
    internal static TextSlice Advance(Session t,string path,ulong length,TextSlice cursor,out TextSlice changes,out bool reset){
        if(length>Int64.MaxValue)throw new IOException("主機未提供檔案大小。");
        long size=(long)length;reset=false;changes=null;
        long edge=cursor.End;
        byte[] old=cursor.TailBytes;
        if(size<edge||size<cursor.Size){reset=true;edge=0;}
        byte[] bytes;
        using(var input=new Sftp.Reader(t.Engine,path)){
            int overlap=reset?0:Math.Min(2048,old.Length);
            long offset=edge-overlap;
            input.Seek(offset);
            bytes=new byte[(int)Math.Min(size-offset,Block*2+overlap)];
            if(input.Read(bytes,bytes.Length)!=bytes.Length)throw new IOException("日誌長度已變更。");
            for(int i=0;i<overlap;i++){
                if(bytes[i]==old[old.Length-overlap+i])continue;
                reset=true;edge=0;
                bytes=new byte[(int)Math.Min(size,Block*2)];
                input.Seek(0);
                if(input.Read(bytes,bytes.Length)!=bytes.Length)throw new IOException("日誌讀取不完整。");
                break;
            }
            if(!reset&&size==edge)return cursor;
            if(!reset&&overlap>0){
                var combined=new byte[old.Length+bytes.Length-overlap];
                Buffer.BlockCopy(old,0,combined,0,old.Length);
                Buffer.BlockCopy(bytes,overlap,combined,old.Length,bytes.Length-overlap);
                bytes=combined;
            }
        }
        return AdvanceBytes(bytes,reset?0:cursor.Start,size,edge,out changes);
    }
    internal static TextSlice AdvanceBytes(byte[] bytes,long start,long size,long edge,out TextSlice changes){
        int end=bytes.Length;
        // Hold an incomplete trailing code point until the next read.
        if(end>0){
            int lead=end-1;
            while(lead>0&&(bytes[lead]&192)==128)lead--;
            int need=bytes[lead]<128?1:bytes[lead]<224?2:bytes[lead]<240?3:4;
            if(end-lead<need)end=lead;
            if(end>0&&bytes[end-1]==13&&start+end<size)end--;
        }
        if(end==0&&size!=0)throw new IOException("等待完整的 UTF-8 字元。");
        int scan=(int)Math.Max(0,edge-start-2048);
        while(scan<end&&(bytes[scan]&192)==128)scan++;
        changes=Decode(bytes,scan,end,start,size);
        changes.TailBytes=new byte[end-scan];Buffer.BlockCopy(bytes,scan,changes.TailBytes,0,end-scan);
        int first=Math.Max(0,LastLines(bytes,end));
        bool limited=end-first>TailLimit;
        if(limited){
            first=end-TailLimit;
            while(first<end&&(bytes[first]&192)==128)first++;
        }
        var page=Decode(bytes,first,end,start,size,limited);
        page.TailBytes=new byte[end-first];Buffer.BlockCopy(bytes,first,page.TailBytes,0,end-first);
        return page;
    }
    internal static TextSlice Decode(byte[] bytes,int start,int end,long offset,long size,bool limited=false){
            if(size>0&&(start>=end||Array.IndexOf(bytes,(byte)0,start,end-start)>=0))
                throw new IOException("檔案含二進位資料，無法以文字預覽。");
            string content;
            try{content=new UTF8Encoding(false,true).GetString(bytes,start,end-start);}
            catch(DecoderFallbackException){throw new IOException("無法辨識為 UTF-8 文字。");}
            int sample=Math.Min(64,end-start);
            var head=new byte[sample];var foot=new byte[sample];
            Buffer.BlockCopy(bytes,start,head,0,sample);Buffer.BlockCopy(bytes,end-sample,foot,0,sample);
            return new TextSlice{Start=offset+start,End=offset+end,Size=size,Limited=limited,Head=head,Foot=foot,
                Text=content.Replace("\r\n","\n").Replace('\r','\n')};
    }
 }
 // A moving window of contiguous UTF-8 slices. Evicted slices are fetched
 // again on direction changes, so memory use does not depend on file size.
 internal sealed class TextHistory {
    readonly List<TextSlice> parts=new List<TextSlice>();
    internal TextHistory(TextSlice initial){parts.Add(initial);}
    internal TextSlice Extend(TextSlice slice,bool before,out int shift){
        shift=0;
        if(before){
            parts.Insert(0,slice);
            shift=slice.Text.Count(c=>c=='\n');
        }else parts.Add(slice);
        if(parts.Count>6){
            if(!before)shift=-parts[0].Text.Count(c=>c=='\n');
            parts.RemoveAt(before?parts.Count-1:0);
        }
        var first=parts.First();var last=parts.Last();
        return new TextSlice{Start=first.Start,End=last.End,Size=first.Size,
            Head=first.Head,Foot=last.Foot,Text=String.Concat(parts.Select(x=>x.Text))};
    }
 }
 internal sealed class TableSample {
    internal readonly List<string[]> Rows=new List<string[]>();
    internal int Columns;
    internal bool Limited;
    internal static TableSample Parse(string text,char separator,bool partial){
        var table=new TableSample();
        var row=new List<string>();var field=new StringBuilder();
        bool quoted=false,closed=false;
        for(int i=0;i<=text.Length;i++){
            bool end=i==text.Length;
            if(end&&partial){table.Limited=true;break;}
            if(end&&(i==0||text[i-1]=='\n')&&!quoted)break;
            char ch=end?'\n':text[i];
            if(quoted){
                if(end)throw new InvalidDataException("CSV 引號未結束。");
                if(ch!='"'){field.Append(ch);continue;}
                if(i+1<text.Length&&text[i+1]=='"'){field.Append('"');i++;continue;}
                quoted=false;closed=true;continue;
            }
            if(ch=='"'&&field.Length==0&&!closed){quoted=true;continue;}
            if(ch!=separator&&ch!='\n'){
                if(closed)throw new InvalidDataException("CSV 引號後有未預期的字元。");
                field.Append(ch);continue;
            }
            if(row.Count>=100)throw new InvalidDataException("欄數超過 100，改用原文檢視。");
            row.Add(field.ToString());field.Length=0;closed=false;
            if(ch=='\n'){
                table.Columns=Math.Max(table.Columns,row.Count);table.Rows.Add(row.ToArray());row.Clear();
                if(table.Rows.Count>=2000&&i+1<text.Length){table.Limited=true;break;}
            }
        }
        return table;
    }
 }
 internal partial class Workspace {
    internal static string PlainSlice(TextSlice s){
        return CleanText(s.Text).TrimStart('\uFEFF');
    }
    static RemoteEntry FindRemote(Session t,string dir,string name){
        var file=Sftp.Run(t.Engine,Sftp.List,dir,null).FirstOrDefault(e=>e.Name==name);
        if(file==null||file.Special)throw new IOException("找不到可預覽的項目，請確認路徑與權限。");
        return file;
    }
    static byte[] ReadPdf(Session t,RemoteEntry e,string path){
        const int limit=32*1024*1024;
        if(e.Size>limit)throw new IOException("PDF 預覽上限為 32 MiB。");
        var bytes=new byte[(int)e.Size];
        using(var input=new Sftp.Reader(t.Engine,path)){
            if(input.Read(bytes,bytes.Length)!=bytes.Length||bytes.Length<5||
               Encoding.ASCII.GetString(bytes,0,5)!="%PDF-")throw new IOException("PDF 檔頭不完整。");
        }
        return bytes;
    }
    static bool StartsAtTail(string name,ulong length){
        return Regex.IsMatch(name,@"(?i)\.(?:log|out|err|trace)(?:\.[0-9]+)?$")||
            (length>TextSlice.Block&&!Regex.IsMatch(name,@"(?i)\.(csv|tsv|md|markdown)$"));
    }
 }
}
