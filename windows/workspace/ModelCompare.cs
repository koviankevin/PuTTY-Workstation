using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;

namespace Workstation {
 internal partial class Workspace {
    // Read only the graph metadata. Offsets are relative to their own fields
    // and a shared FlatBuffers vtable can be on either side of the object.
    internal sealed class ModelSummary {
        internal readonly Dictionary<string,string> Rows=new Dictionary<string,string>();
        internal readonly List<string> Ports=new List<string>();
        internal int Operators,Tensors,Graphs,Quantized;
        internal long Length;
        internal string Overview {
            get{return Length.ToString("N0")+" B    ·    子圖 "+Graphs+"    ·    算子 "+Operators+"    ·    Tensor "+Tensors+"    ·    量化 "+Quantized;}
        }
        internal static string Compare(ModelSummary a,ModelSummary b){
            var result=new StringBuilder();int differences=0;
            foreach(var key in a.Rows.Keys.Union(b.Rows.Keys)){
                string left,right;a.Rows.TryGetValue(key,out left);b.Rows.TryGetValue(key,out right);
                if(left==right)continue;
                if(++differences<=2000)result.AppendLine(key).AppendLine("  A    "+(left??"—")).AppendLine("  B    "+(right??"—"));
            }
            return "A    "+a.Overview+"\r\n"+String.Join("\r\n",a.Ports)+"\r\n\r\nB    "+b.Overview+"\r\n"+
                String.Join("\r\n",b.Ports)+"\r\n\r\n依子圖和索引比較    ·    "+differences+" 項差異"+
                (differences>2000?"（顯示前 2,000 項）":"")+"\r\n"+result;
        }
    }
    sealed class ModelReader {
        readonly byte[] data;
        readonly CancellationToken cancel;
        int budget=12000000;
        ModelReader(byte[] source,CancellationToken token){data=source;cancel=token;}
        static void Require(bool valid){if(!valid)throw new InvalidDataException("TFLite 結構不完整或超出比較範圍。");}
        int Bounds(long p,int size){
            Require(p>=0&&size>=0&&p<=data.Length-size);
            return (int)p;
        }
        int Int(int p){return BitConverter.ToInt32(data,Bounds(p,4));}
        int Short(int p){return BitConverter.ToUInt16(data,Bounds(p,2));}
        int Target(int p){
            int delta=Int(p);Require(delta>=4);
            return Bounds((long)p+delta,4);
        }
        int Field(int table,int slot,int width=4){
            int v=Bounds((long)table-Int(table),4);
            int size=Short(v),length=Short(v+2);
            Require(size>=4&&length>=4);Bounds(v,size);Bounds(table,length);
            if(slot+2>size)return 0;
            int offset=Short(v+slot);if(offset==0)return 0;
            Require(offset>=4&&offset<=length-width);
            return Bounds(table+offset,width);
        }
        int Scalar(int table,int slot,int fallback=0){
            int f=Field(table,slot);return f==0?fallback:Int(f);
        }
        int Byte(int table,int slot){
            int f=Field(table,slot,1);return f==0?0:data[f];
        }
        int Vector(int table,int slot,int width,int limit,out int count){
            int f=Field(table,slot);
            if(f==0){count=0;return 0;}
            int start=Target(f);count=Int(start);Require(count>=0&&count<=limit);
            Require((budget-=count)>=0);
            return Bounds(start+4,count*width);
        }
        int[] List(int table,int slot,int limit,bool tables=false){
            int n;int p=Vector(table,slot,4,limit,out n);
            var values=new int[n];
            for(int i=0;i<n;i++)values[i]=tables?Target(p+i*4):Int(p+i*4);
            return values;
        }
        string Name(int table,int slot){
            int n;int p=Vector(table,slot,1,65536,out n);
            string value=CleanText(new UTF8Encoding(false,true).GetString(data,p,n)).Replace('\n',' ').Replace('\r',' ');
            return value.Length>160?value.Substring(0,160)+"…":value;
        }
        string QuantValues(int q,int slot,bool integer){
            int n,width=integer?8:4;
            int start=Vector(q,slot,width,1048576,out n);
            var summary=new List<string>();
            for(int i=0;i<Math.Min(5,n);i++){
                int offset=start+i*width;
                summary.Add(integer?BitConverter.ToInt64(data,offset).ToString(CultureInfo.InvariantCulture):
                    BitConverter.ToSingle(data,offset).ToString("R",CultureInfo.InvariantCulture));
            }
            if(n>5)using(var sha=SHA256.Create()){
                summary.Add("… 共 "+n+"，SHA-256 "+BitConverter.ToString(sha.ComputeHash(data,start,n*width)).Replace("-",""));
            }
            return String.Join(", ",summary);
        }
        string Tensor(int table,ModelSummary model){
            var shape=List(table,4,128);var dynamicShape=List(table,18,128);
            string info=Name(table,10)+"   "+NetronViewer.SchemaName("TensorType",Byte(table,6))+" ["+String.Join("×",shape)+"]";
            if(dynamicShape.Length>0&&!shape.SequenceEqual(dynamicShape))info+=" 動態 ["+String.Join("×",dynamicShape)+"]";
            int field=Field(table,12);
            if(field!=0){
                int q=Target(field);string scale=QuantValues(q,8,false),zero=QuantValues(q,10,true);
                if(scale!=""||zero!=""){
                    model.Quantized++;
                    info+="  scale=["+scale+"]  zero_point=["+zero+"]  axis="+Scalar(q,16);
                }
            }
            return info;
        }
        static string Edges(int[] ids,int total){
            Require(ids.All(i=>i>=-1&&i<total));
            return String.Join(",",ids);
        }
        ModelSummary Read(){
            Require(TfliteHeader(data,(ulong)data.Length));
            int root=Target(0);Require(Scalar(root,4)==3);
            var model=new ModelSummary{Length=data.Length};
            var codes=List(root,6,65536,true).Select(table=>{
                int id=Scalar(table,10,Byte(table,4));
                string name=NetronViewer.SchemaName("BuiltinOperator",id);
                return name+(id==32?" "+Name(table,6):"")+" v"+Scalar(table,8,1);
            }).ToArray();
            var graphs=List(root,8,1024,true);Require(graphs.Length>0);model.Graphs=graphs.Length;
            int characters=0;
            for(int g=0;g<graphs.Length;g++){
                int graph=graphs[g];string label="子圖 "+g;
                var tensors=List(graph,4,200000,true);var ops=List(graph,10,200000,true);
                model.Tensors+=tensors.Length;model.Operators+=ops.Length;
                Require(model.Tensors+model.Operators<=300000);
                for(int i=0;i<tensors.Length;i++){
                    cancel.ThrowIfCancellationRequested();
                    string line=Tensor(tensors[i],model);
                    Require((characters+=line.Length)<32000000);
                    model.Rows.Add(label+"  Tensor "+i,line);
                }
                foreach(int field in new[]{6,8}){
                    int port=0;
                    foreach(var index in List(graph,field,8192)){
                        Require(index>=0&&index<tensors.Length);
                        string key=label+(field==6?"  輸入 ":"  輸出 ")+port++;
                        string line="#"+index+"  "+model.Rows[label+"  Tensor "+index];
                        model.Rows.Add(key,line);
                        if(model.Ports.Count<100)model.Ports.Add(key+"    "+line);
                        else if(model.Ports.Count==100)model.Ports.Add("… 僅列前 100 個輸入輸出");
                    }
                }
                for(int i=0;i<ops.Length;i++){
                    cancel.ThrowIfCancellationRequested();
                    int op=ops[i],code=Scalar(op,4);Require(code>=0&&code<codes.Length);
                    string line=codes[code]+"   "+Edges(List(op,6,65536),tensors.Length)+" → "+Edges(List(op,8,65536),tensors.Length);
                    Require((characters+=line.Length)<32000000);model.Rows.Add(label+"  算子 "+i,line);
                }
            }
            return model;
        }
        internal static ModelSummary Parse(byte[] bytes,CancellationToken cancel){
            return new ModelReader(bytes,cancel).Read();
        }
    }
 }
}