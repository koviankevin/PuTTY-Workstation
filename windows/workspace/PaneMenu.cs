using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;

namespace Workstation {
 internal partial class Workspace {
    // Keep the confirmed absolute paths, independent of the SFTP browser.
    async Task TerminalMenu(Session t,int epoch,byte[] snapshot,bool pane){
        if(t.Files.Busy||active!=t||!Live(t,epoch))return;
        var selection=t.Picks.Items.ToArray();
        t.Files.Busy=true;
        PaneItem item;PaneGrid grid=null;
        try{
            item=await Task.Run(delegate{
                if(!pane)return new PaneItem{Entry=TerminalFile(t,snapshot,false)};
                var result=ReadPaneItem(t,snapshot);
                if(result!=null)try{grid=new PaneGrid(Sftp.Operation(t.Engine,Sftp.PaneMap));}catch(IOException){}
                return result;
            });
        }finally{t.Files.Busy=false;}
        if(item==null||!Live(t,epoch)||t!=active||!w.IsEnabled)return;
        var chosen=selection.Any(i=>SameSource(i,item))?selection:new[]{item};
        var menu=new ContextMenu{Placement=PlacementMode.MousePoint};
        var entry=item.Entry;
        var paths=chosen.Select(i=>i.Entry.Remote).ToArray();
        var source=grid==null?null:grid.Source(snapshot);
        Func<bool> ready=()=>active==t&&Live(t,epoch)&&!t.Files.Busy&&w.IsEnabled;
        menu.Items.Add(new MenuItem{Header=chosen.Length==1?entry.Name:chosen.Length+" 個項目",IsEnabled=false});
        if(chosen.Length==1){
            if(!entry.Folder&&!entry.Special&&entry.Size<=EditLimit)
                Menu(menu,"本機編輯器同步…",()=>{if(ready())EditRemote(w,t,entry.Remote,true);});
            Menu(menu,entry.Name.EndsWith(".tflite",StringComparison.OrdinalIgnoreCase)?"預覽模型 · Netron":"預覽",async delegate{
                if(!ready())return;
                try{await OpenRemote(w,t,epoch,entry.Remote);}
                catch(Exception ex){if(!locked)Warn(ex.Message);}
            });
        }
        if(chosen.Length==2&&chosen.All(i=>!i.Entry.Folder))
            Menu(menu,PairAction(chosen.Select(x=>x.Entry).ToArray()),()=>{if(ready())CompareFiles(t,epoch,chosen);});
        Menu(menu,"複製遠端項目",()=>{if(ready())CopyRemoteItems(t,chosen.Select(i=>i.Entry).ToArray(),null);});
        if(RemoteAvailable())Menu(menu,"貼上遠端項目…",()=>{if(ready())PasteRemote(t,
            entry.Folder?entry.Remote:item.Hit==null?null:item.Hit.PaneDirectory);});
        Menu(menu,"複製完整路徑",delegate{
            if(ready())try{Clipboard.SetText(String.Join("\r\n",paths));}catch(Exception){Warn("剪貼簿忙碌中。");}
        });
        if(source!=null||!pane)Menu(menu,"填入目前窗格",async delegate{
            if(!ready())return;
            try{
                if(!pane)await ReadTool(t,Sftp.Paste,InsertPaths(paths));
                else await RunMenuJob(t,epoch,new PaneJob(grid,source,chosen){Insert=true});
            }catch(Exception ex){if(!locked)Warn(ex.Message);}
        });
        menu.Items.Add(new Separator());
        Menu(menu,"下載到本機…",()=>{if(ready())MenuDownload(t,epoch,chosen);});
        if(chosen.All(x=>!x.Entry.Special))
            Menu(menu,"可續傳下載…",()=>{if(ready())QueueDownloads(t,paths);});
        if(source!=null&&grid.Boxes.Count()>1){
            var targets=new MenuItem{Header="複製到其他窗格"};
            foreach(var box in grid.Boxes.Where(b=>b!=source)){
                var target=box;
                Menu(targets,box.Id+"   "+box.Directory,async delegate{
                    if(ready())await RunMenuJob(t,epoch,new PaneJob(grid,target,chosen));
                });
            }
            menu.Items.Add(targets);
        }
        if(chosen.Length==1){
            Menu(menu,"跨主機比較…",()=>{if(ready())CompareHosts(t,entry.Remote);});
            if(entry.Folder)Menu(menu,"搜尋此目錄…",()=>{if(ready())SearchRemote(t,"",entry.Remote);});
            Menu(menu,"在 SFTP 中顯示",delegate{
                if(!ready())return;
                t.Files.Open=true;t.Files.Reveal=entry.Name;
                BrowseTo(t,Sftp.Parent(entry.Remote));
            });
            Menu(menu,"檔案資訊",()=>{if(ready())PlainView("檔案資訊",t.Target.Endpoint+"\r\n"+entry.Remote+
                "\r\n"+(entry.Folder?"資料夾":entry.DisplaySize+"    "+entry.Size+" bytes"));});
        }
        if(popup!=null)popup.IsOpen=false;
        popup=menu;
        menu.Closed+=delegate{if(popup==menu)popup=null;};
        menu.IsOpen=true;
    }
    async Task RunMenuJob(Session t,int epoch,PaneJob job){
        if(t.Files.Busy||!Live(t,epoch))return;
        t.Files.Busy=t.Files.Transferring=true;t.Files.Cancel=t.Files.Error=false;
        Func<bool> current=()=>t.Epoch==epoch&&!locked&&!t.Files.Cancel&&!t.Retrying;
        try{
            if(job.Insert)await Task.Run(()=>job.Run(t,0,current));
            else await PaneCopyPrompt(t,job,current);
        }catch(Exception ex){if(!locked)Warn(ex.Message);}
        finally{FinishRequest(t);}
    }
    async void MenuDownload(Session t,int epoch,PaneItem[] chosen){
        using(var chooser=new System.Windows.Forms.FolderBrowserDialog{Description="選擇下載目的地"}){
            if(chooser.ShowDialog()!=System.Windows.Forms.DialogResult.OK||active!=t||!Live(t,epoch))return;
            var folder=chooser.SelectedPath;
            await TreeOperation(t,false,delegate{
                var files=chosen.Select(i=>i.Entry).ToArray();
                using(var progress=new FolderDragProgress(t.Files,()=>t.Files.Cancel){Roots=files.Length}){
                    var tree=RemoteTree(t,files,progress);
                    progress.Ready(tree);
                    TransferTree(t,tree,folder,null,progress);
                    return "下載完成"+progress.Summary;
                }
            });
        }
    }

    // Bounded line alignment. A large edit falls back to a positional view.
    static string CompareLines(string a,string b){
        string[] x=a.Replace("\r\n","\n").Split('\n'),y=b.Replace("\r\n","\n").Split('\n');
        bool align=(long)(x.Length+1)*(y.Length+1)<=3000000;
        var lengths=align?new int[x.Length+1,y.Length+1]:null;
        if(align)for(int l=x.Length-1;l>=0;l--)for(int r=y.Length-1;r>=0;r--)
            lengths[l,r]=x[l]==y[r]?1+lengths[l+1,r+1]:Math.Max(lengths[l+1,r],lengths[l,r+1]);
        var result=new StringBuilder(align?"":"行數較多，依行號比較。\r\n");
        int i=0,j=0,changes=0;
        while(i<x.Length||j<y.Length){
            if(i<x.Length&&j<y.Length&&x[i]==y[j]){i++;j++;continue;}
            if(++changes>3000){result.AppendLine("僅顯示前 3,000 個差異。");break;}
            bool remove=i<x.Length&&(j==y.Length||!align||lengths[i+1,j]>=lengths[i,j+1]);
            if(remove)result.Append("- ").Append(i+1).Append("   ").AppendLine(x[i++]);
            if((!remove||!align)&&j<y.Length)result.Append("+ ").Append(j+1).Append("   ").AppendLine(y[j++]);
        }
        return changes==0?"文字相同，原始位元組可能因 BOM 或換行不同。":result.ToString();
    }

    sealed class FilePair {
        internal string Info,Text;
        internal BitmapSource[] Images;
    }
    static FilePair ReadPair(Session t,RemoteEntry[] pair){
        var hashes=pair.Select(e=>FileTask.Inspect(t,"stage",e.Remote)).ToArray();
        if(hashes.Any(h=>!ObjectId(h.key))||hashes.Where((h,i)=>h.stamp!=(long)pair[i].Size).Any())
            throw new IOException("檔案已變更，請重新選取。");
        bool equal=hashes[0].key==hashes[1].key;
        var result=new FilePair{Info=equal?"內容相同":"內容不同"};
        result.Text=String.Join("\r\n\r\n",hashes.Select((h,i)=>pair[i].Remote+"   "+pair[i].DisplaySize+"\r\nSHA-256   "+h.key));
        if(pair.All(e=>Viewable(e)&&e.Size<=32UL*1024*1024))
            result.Images=pair.Select(e=>FetchPreview(t,e,e.Remote)).ToArray();
        else if(!equal&&pair.All(e=>e.Size<=EditLimit)){
            try{
                var text=pair.Select(e=>LocalText(PeekBytes(t,e.Remote,e.Size,EditLimit))).ToArray();
                result.Text=CompareLines(text[0],text[1])+"\r\n\r\n"+result.Text;
            }catch(DecoderFallbackException){}catch(InvalidDataException){}
        }
        if(pair.Where((e,i)=>FileTask.Inspect(t,"stage",e.Remote).detail!=hashes[i].detail).Any())
            throw new IOException("比較期間檔案已變更，請重新選取。");
        return result;
    }
    async void CompareFiles(Session t,int epoch,PaneItem[] selected){
        var pair=selected.Select(i=>i.Entry).ToArray();
        if(pair.Length!=2||pair.Any(e=>e.Folder||e.Special||e.Size>Int64.MaxValue))return;
        if(ModelPair(pair)||pair.All(IsBuildLog)){CompareBuildFiles(t,epoch,pair);return;}
        t.Files.Busy=true;
        FilePair data;
        try{data=await Task.Run(()=>ReadPair(t,pair));}
        catch(Exception ex){if(!locked)Warn(ex.Message);return;}
        finally{t.Files.Busy=false;}
        if(active!=t||!Live(t,epoch))return;
        var d=Sheet("比較檔案",900,580);var root=Body(d);
        var foot=Footer(root);foot.Children.Add(Link("關閉",()=>d.Close()));
        var head=Page(data.Info,"−  "+pair[0].Remote+"\n+  "+pair[1].Remote);
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var body=ReadOnlyText();body.Text=data.Text;
        if(data.Images==null)root.Children.Add(body);
        else{
            var grid=new UniformGrid{Rows=1,Columns=2};
            foreach(var image in data.Images){
                var panel=new DockPanel{Margin=new Thickness(5)};
                var size=Info(image.PixelWidth+" × "+image.PixelHeight);
                DockPanel.SetDock(size,Dock.Bottom);panel.Children.Add(size);
                panel.Children.Add(new Image{Source=image,Stretch=Stretch.Uniform});grid.Children.Add(panel);
            }
            root.Children.Add(grid);
            foot.Children.Insert(0,Link("SHA-256",()=>PlainView("檔案摘要",data.Text)));
        }
        d.ShowDialog();
    }
 }
}
