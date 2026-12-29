using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Workstation {
 // Store one index entry per matching block, never one per hit in the file.
 internal sealed class TextSearch {
    internal sealed class Results {
        internal TextSlice Page;
        internal long Before;
        internal readonly List<int> Positions=new List<int>();
        internal Results(TextSlice page,string term,long before){
            Page=page;Before=before;
            CountHits(page,term,Positions);
        }
        internal static int CountHits(TextSlice page,string term,List<int> positions=null){
            if(String.IsNullOrEmpty(term))throw new ArgumentException();
            string value=Workspace.PlainSlice(page);
            int count=0;
            for(int i=0;(i=value.IndexOf(term,i,StringComparison.OrdinalIgnoreCase))>=0;i+=term.Length){
                if(positions!=null)positions.Add(i);
                count++;
            }
            return count;
        }
        internal bool Contains(long index){return index>=Before&&index-Before<Positions.Count;}
    }
    sealed class Block {
        internal long Start,FirstLine,Before;
        internal int Length;
        internal byte[] Digest;
    }
    readonly List<Block> blocks=new List<Block>();
    readonly string term;
    readonly long size;
    internal long Count {get;private set;}
    internal Results First {get;private set;}
    internal TextSearch(string term,long size){
        if(String.IsNullOrEmpty(term))throw new ArgumentException();
        this.term=term;this.size=size;
    }
    const int Frame=TextSlice.Block;
    const string Changed="檔案已變更，請重新搜尋。";
    // Prefer a whole line. For a line larger than a frame, keep enough of its
    // suffix for the next iteration, without splitting a known match or UTF-8.
    static int Boundary(byte[] bytes,int length,string term){
        int n=length;
        if(bytes[n-1]==13)n--;
        int lf=Array.LastIndexOf(bytes,(byte)10,n-1,n);
        if(lf>=0)return lf+1;
        int cr=Array.LastIndexOf(bytes,(byte)13,n-1,n);
        if(cr>=0)return cr+1;
        int lead=n-1;
        while(lead>0&&(bytes[lead]&192)==128)lead--;
        int needed=bytes[lead]<128?1:bytes[lead]<224?2:bytes[lead]<240?3:4;
        if(n-lead<needed)n=lead;
        if(term.Length==1)return n;
        var chunk=TextSlice.Decode(bytes,0,n,0,n);
        string value=Workspace.PlainSlice(chunk);
        int keep=term.Length-1;
        for(int i=0;(i=value.IndexOf(term,i,StringComparison.OrdinalIgnoreCase))>=0;i+=term.Length)
            keep=Math.Min(keep,value.Length-i-term.Length);
        int cut=chunk.Text.Length;
        while(keep>0&&cut>0){
            char c=chunk.Text[--cut];
            if(c=='\t'||(!Char.IsControl(c)&&Char.GetUnicodeCategory(c)!=UnicodeCategory.Format))keep--;
        }
        if(cut>0&&Char.IsHighSurrogate(chunk.Text[cut-1]))cut--;
        return cut==0?n:Encoding.UTF8.GetByteCount(chunk.Text.Substring(0,cut));
    }
    internal void Scan(Session session,string path,CancellationToken token,Action<int,long,Results> report){
        var frame=new byte[Frame];
        var buffer=new byte[2*Frame];
        int used=0;long offset=0,line=1;
        var elapsed=Stopwatch.StartNew();
        using(var input=new Sftp.Reader(session.Engine,path))
        using(var hash=SHA256.Create()){
            while(offset<size){
                token.ThrowIfCancellationRequested();
                if(used<Frame&&input.Position<size){
                    int n=(int)Math.Min(Frame,size-input.Position);
                    if(input.Read(frame,n)!=n)throw new IOException(Changed);
                    token.ThrowIfCancellationRequested();
                    Buffer.BlockCopy(frame,0,buffer,used,n);used+=n;
                }
                int take=size-offset<=Frame?used:Boundary(buffer,Frame,term);
                if(take<=0)throw new IOException("無法辨識為 UTF-8 文字。");
                var slice=TextSlice.Decode(buffer,0,take,offset,size);
                slice.Numbered=true;slice.FirstNumber=line;
                var hits=Count==0?new Results(slice,term,0):null;
                int found=hits==null?Results.CountHits(slice,term):hits.Positions.Count;
                bool first=Count==0&&found>0;
                if(found>0){
                    blocks.Add(new Block{Start=offset,FirstLine=line,Before=Count,Length=take,
                        Digest=hash.ComputeHash(buffer,0,take)});
                    if(first)First=hits;
                    Count+=found;
                }
                line+=slice.Text.Count(c=>c=='\n');
                offset+=take;used-=take;
                if(used>0)Buffer.BlockCopy(buffer,take,buffer,0,used);
                if(first||elapsed.ElapsedMilliseconds>=150){
                    report((int)(100.0*offset/size),Count,first?hits:null);
                    elapsed.Restart();
                }
            }
        }
    }
    internal Results Fetch(Session session,string path,long index,CancellationToken token){
        int lo=0,hi=blocks.Count;
        while(lo+1<hi){
            int mid=lo+(hi-lo)/2;
            if(blocks[mid].Before<=index)lo=mid;else hi=mid;
        }
        var block=blocks[lo];
        var data=new byte[block.Length];
        token.ThrowIfCancellationRequested();
        using(var input=new Sftp.Reader(session.Engine,path)){
            input.Seek(block.Start);
            if(input.Read(data,data.Length)!=data.Length)throw new IOException(Changed);
        }
        token.ThrowIfCancellationRequested();
        using(var hash=SHA256.Create())
            if(!hash.ComputeHash(data).SequenceEqual(block.Digest))throw new IOException(Changed);
        var page=TextSlice.Decode(data,0,data.Length,block.Start,size);
        page.Numbered=true;page.FirstNumber=block.FirstLine;
        return new Results(page,term,block.Before);
    }
 }
}
