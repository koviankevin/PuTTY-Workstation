using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workstation {
 internal partial class Workspace {
    static bool ModelPair(RemoteEntry[] files){
        return files.Length==2&&files.All(x=>x.Name.EndsWith(".tflite",StringComparison.OrdinalIgnoreCase));
    }
    static string PairAction(RemoteEntry[] files){
        return ModelPair(files)?"比較 TFLite 模型":files.Length==2&&files.All(IsBuildLog)?"比較完整編譯日誌":"比較檔案";
    }
    // Keep only unique diagnostics and one partial line. Do not materialize
    // whole logs or split UTF-8 code points at SFTP packet boundaries.
    sealed class DiagnosticStream {
        readonly MemoryStream line=new MemoryStream();
        readonly HashSet<string> seen=new HashSet<string>(StringComparer.Ordinal);
        readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
        internal readonly List<BuildIssue> Issues=new List<BuildIssue>();
        int chars;
        void Finish(){
            if(line.Length==0)return;
            string value=utf8.GetString(line.GetBuffer(),0,(int)line.Length).TrimStart('\uFEFF');
            line.SetLength(0);
            var issue=BuildIssue.FromLine(value);
            if(issue==null||!seen.Add(issue.Message))return;
            if(Issues.Count>=100000||(chars+=issue.Message.Length)>32000000)
                throw new IOException("單份日誌超過 10 萬筆診斷或 3,200 萬字診斷內容，已停止比較。");
            Issues.Add(issue);
        }
        internal void Feed(byte[] bytes,int n){
            int start=0;
            for(int i=0;i<n;i++){
                if(bytes[i]==0)throw new IOException("請選取 UTF-8 文字日誌。");
                if(bytes[i]!=10&&bytes[i]!=13)continue;
                Append(bytes,start,i-start);Finish();start=i+1;
            }
            Append(bytes,start,n-start);
            if(n==0)Finish();
        }
        void Append(byte[] bytes,int offset,int length){
            if(line.Length+length>1048576)throw new IOException("單行超過 1 MiB，已停止比較。");
            line.Write(bytes,offset,length);
        }
        internal static List<BuildIssue> Load(Session t,RemoteEntry file,CancellationToken token,Action<long> report){
            var stream=new DiagnosticStream();
            using(var input=new Sftp.Reader(t.Engine,file.Remote)){
                var bytes=new byte[Sftp.Frame];
                while(true){
                    token.ThrowIfCancellationRequested();
                    int n=input.Read(bytes,bytes.Length,()=>token.IsCancellationRequested);
                    if(input.Position>(long)file.Size)throw new IOException("讀取時日誌仍在寫入，請稍後再試。");
                    stream.Feed(bytes,n);
                    report(input.Position);
                    if(n==0)break;
                }
                if(input.Position!=(long)file.Size)throw new IOException("日誌已變更。");
            }
            return stream.Issues;
        }
    }
    void CompareBuildFiles(Session t,int epoch,RemoteEntry[] pair){
        if(!Live(t,epoch)||t.Files.Busy)return;
        bool models=ModelPair(pair);
        string label=PairAction(pair);
        var d=Sheet(label,890,565);var root=Body(d);var foot=Footer(root);
        var head=Page(label,"A    "+pair[0].Remote+"\nB    "+pair[1].Remote);
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var note=Info("準備核對檔案…");head.Children.Add(note);
        var close=PeekAction("取消",()=>d.Close());foot.Children.Add(close);
        var cancel=new CancellationTokenSource();var token=cancel.Token;
        d.Closed+=delegate{cancel.Cancel();};
        d.ContentRendered+=async delegate{
            if(t.Files.Busy||!Live(t,epoch)){d.Close();return;}
            t.Files.Busy=true;
            var summaries=new ModelSummary[2];var logs=new List<BuildIssue>[2];
            var stamps=new StudioRow[2];string text=null;BuildDelta delta=null;
            bool complete=false;
            IProgress<string> progress=new Progress<string>(message=>{if(!complete&&d.IsVisible)note.Text=message;});
            try{
                await Task.Run(delegate{
                    if(models&&pair.Any(f=>f.Size>ModelLimit))throw new IOException("單一模型比較上限為 512 MiB。");
                    for(int i=0;i<2;i++){
                        var file=pair[i];string part=(i==0?"A":"B")+"    "+file.Name;
                        token.ThrowIfCancellationRequested();
                        progress.Report("核對 "+part);
                        var stamp=stamps[i]=FileTask.Inspect(t,"stage",file.Remote);
                        if(stamp.stamp!=(long)file.Size||!ValidDigest(stamp.detail)||!ValidDigest(stamp.key))throw new IOException("檔案已變更，請重新選取。");
                        if(models){
                            byte[] header=PeekBytes(t,file.Remote,file.Size,64);
                            var data=ReadModel(t,file.Remote,file.Size,header,token,new ModelProgress(progress,part));
                            using(var source=new MemoryStream(data))if(FileTask.Hash(source)!=stamp.key)throw new IOException("模型已變更。");
                            summaries[i]=ModelReader.Parse(data,token);
                        }else{
                            int last=-1;
                            logs[i]=DiagnosticStream.Load(t,file,token,position=>{
                                int value=(int)(100.0*position/Math.Max(1L,stamp.stamp));
                                if(value!=last)progress.Report(part+"    "+(last=value)+"%");
                            });
                        }
                    }
                    for(int i=0;i<2;i++){
                        token.ThrowIfCancellationRequested();
                        var stamp=stamps[i];
                        if(FileTask.Inspect(t,"unchanged",pair[i].Remote,"",stamp.detail,stamp.stamp.ToString()).detail!=stamp.detail)
                            throw new IOException("比較期間檔案已變更，請重新選取。");
                    }
                    if(models)text=ModelSummary.Compare(summaries[0],summaries[1]);
                    else delta=BuildDelta.FromIssues(logs[0],logs[1]);
                });
                if(!d.IsVisible||!Live(t,epoch)||active!=t){d.Close();return;}
                complete=true;close.Content="關閉";
                if(models){
                    note.Text=(stamps[0].key==stamps[1].key?"內容相同":"內容不同")+"    ·    結構比較不含權重數值及算子選項";
                    var result=ReadOnlyText();result.Text=text+"\r\n\r\nSHA-256\r\nA    "+stamps[0].key+"\r\nB    "+stamps[1].key;root.Children.Add(result);
                    foreach(int index in new[]{0,1}){
                        int n=index;
                        foot.Children.Insert(n,PeekAction((n==0?"A":"B")+" · Netron",async ()=>{
                            if(!Live(t,epoch))return;d.Close();
                            try{await OpenRemote(w,t,epoch,pair[n].Remote);}catch(Exception ex){if(!locked)Warn(ex.Message);}
                        }));
                    }
                }else{
                    ShowDiagnostics(d,t,epoch,root,head,note,delta);
                }
            }catch(OperationCanceledException){}
            catch(Exception ex){if(!locked&&d.IsVisible){note.Text=ex.Message;close.Content="關閉";}}
            finally{complete=true;FinishRequest(t);}
        };
        d.ShowDialog();
    }
    sealed class ModelProgress:IProgress<int>{
        readonly IProgress<string> report;readonly string label;
        internal ModelProgress(IProgress<string> value,string name){report=value;label=name;}
        public void Report(int percent){report.Report(label+"    "+percent+"%");}
    }
    void ShowDiagnostics(Window d,Session t,int epoch,DockPanel root,StackPanel head,TextBlock note,BuildDelta delta){
        var rows=new List<KeyValuePair<string,BuildIssue>>();
        Action<string,List<BuildIssue>> add=(label,items)=>rows.AddRange(items.Select(item=>new KeyValuePair<string,BuildIssue>(label,item)));
        add("新增",delta.Added);add("已解決",delta.Resolved);add("仍存在",delta.Kept);
        var list=StudioList();root.Children.Add(list);
        var bar=new WrapPanel();head.Children.Add(bar);
        var find=new TextBox{Height=32,Width=240,ToolTip="篩選所有診斷"};bar.Children.Add(find);
        int page=0;
        Action show=()=>{
            var visible=rows.Where(x=>find.Text==""||(x.Key+" "+x.Value.Message).IndexOf(find.Text,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            int pages=Math.Max(1,(visible.Count+99)/100);page=Math.Min(pages-1,Math.Max(0,page));
            note.Text="完整日誌    ·    新增 "+delta.Added.Count+"    已解決 "+delta.Resolved.Count+"    仍存在 "+delta.Kept.Count+
                "    ·    符合 "+visible.Count+" 筆    ·    "+(page+1)+" / "+pages+" 頁";
            list.Items.Clear();
            foreach(var row in visible.Skip(page*100).Take(100)){
                var item=row.Value;
                list.Items.Add(StudioItem(item,row.Key+"    "+(item.Warning?"警告":"錯誤")+"    "+item.Path+":"+item.Line,item.Message));
            }
            if(list.Items.Count>0)list.SelectedIndex=0;
        };
        find.TextChanged+=delegate{page=0;show();};
        bar.Children.Add(PeekAction("上一頁",()=>{page--;show();}));bar.Children.Add(PeekAction("下一頁",()=>{page++;show();}));
        Action open=delegate{
            var row=list.SelectedItem as ListBoxItem;
            if(row==null||!Live(t,epoch)||active!=t)return;
            var issue=(BuildIssue)row.Tag;d.Close();PickedFile(t,new FilePick{Name=issue.Path+":"+issue.Line});
        };
        list.KeyDown+=(o,e)=>{if(e.Key==Key.Enter){e.Handled=true;open();}};
        list.MouseDoubleClick+=delegate{open();};show();
    }
 }
}