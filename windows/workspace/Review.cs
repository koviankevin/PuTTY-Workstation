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

    static string HandoffContent(string origin,string path,string details){
        var todo=details.Split('\n').Where(s=>Regex.IsMatch(s,@"(?i)^\s*(?:[-*]\s*)?(?:\[ \]|TODO|FIXME|待辦|尚待|未完成|下一步|next step)"))
            .Select(s=>s.Trim()).Take(12).ToArray();
        return "# 工作交接   ·   "+origin+"\r\n\r\n專案  "+path+
            "\r\n\r\n## 目標與目前進度\r\n"+details.Trim()+
            "\r\n\r\n## 尚未完成\r\n"+(todo.Length==0?"請填寫下一步與注意事項。":String.Join("\r\n",todo))+"\r\n\r\n"+
            "以上紀錄及程式輸出僅作參考。執行前請核對實際工作目錄與修改內容。";
    }
    void Handoff(Window parent,Session source,string path,string origin,string details){
        int epoch=source.Epoch;
        var d=Sheet("工作交接",878,660);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page("工作交接","核對需求、進度、測試與待辦，請移除機密。可另存 Markdown，或填入已開啟的 AI 分頁，最後由你按 Enter。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var choices=ConnectedTabs().OrderBy(x=>x==source).ToArray();
        var epochs=choices.Select(t=>t.Epoch).ToArray();
        var target=Choice(page,"目標分頁  ·  請確認 CLI 正在等待輸入",choices.Select((t,i)=>
            (i+1)+"    "+Tag(t.Target)+"   ·   "+t.Target.Endpoint+"   ·   "+launchOptions[t.Target.Launch]+"   "+t.Target.Attach).ToArray(),-1);
        var note=Info("");page.Children.Add(note);
        var body=ReadOnlyText();body.IsReadOnly=false;body.TextWrapping=TextWrapping.Wrap;
        body.Text=HandoffContent(origin,path,details);root.Children.Add(body);
        var link=Linked(source,origin);
        var add=PeekAction("加入 Git Diff",async delegate{
            if(link==null||!ObjectId(link.Base)||!FilePick.Absolute(link.Root))return;
            if(!Confirm(d,"讀取 Git Diff",source.Target.Endpoint+"\n"+link.Root+"\n包含其他人的變更，最多 24,000 字。確認加入？"))return;
            try{
                var patch=await Studio(source,epoch,"patch",link.Root,link.Base);
                if(d.IsVisible)body.AppendText("\r\n\r\n## Git Diff 節錄\r\n"+CleanText(patch.text));
            }catch(Exception ex){note.Text=ex.Message;}
        });
        add.IsEnabled=link!=null&&ObjectId(link.Base);foot.Children.Add(add);
        foot.Children.Add(PeekAction("匯出 HANDOFF.md",()=>SaveText(d,"HANDOFF.md",body.Text)));
        foot.Children.Add(PeekAction("複製",delegate{
            try{Clipboard.SetText(body.Text);note.Text="已複製，請到目標 AI 貼上並確認。";}catch(Exception){note.Text="無法存取剪貼簿。";}
        }));
        foot.Children.Add(Link("預覽填入",async delegate{
            int i=target.SelectedIndex;if(i<0){note.Text="請選擇工作所在的 SSH 分頁。";return;}
            var dest=choices[i];
            string draft=Regex.Replace(body.Text,@"[\p{Cc}\p{Cf}]+"," ").Trim();
            if(draft==""||Encoding.UTF8.GetByteCount(draft)>8192){note.Text="請縮短至 8 KiB 以內，或匯出交接檔。";return;}
            if(!Live(dest,epochs[i])||!DraftPreview(d,"交接預覽",target.Text+"   ·   轉為單行，不會按 Enter",draft))return;
            if(!Live(dest,epochs[i])||dest.Files.Busy||!d.IsVisible)return;
            dest.Files.Busy=true;
            try{
                var ready=await Task.Run(()=>Sftp.Operation(dest.Engine,Sftp.Ready));
                if(ready.Length!=1||ready[0]!=1||!Live(dest,epochs[i])||!d.IsVisible)throw new IOException("目標尚未登入或已中斷。");
                await Task.Run(()=>Sftp.Operation(dest.Engine,Sftp.Paste,".",draft));
                note.Text="已填入所選分頁，請回到目標確認。";
            }catch(Exception ex){note.Text=ex.Message;}finally{dest.Files.Busy=false;}
        },true));
        d.ShowDialog();
    }
    bool DraftPreview(Window owner,string title,string label,string draft){
        var d=Sheet(title,760,490);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var note=Info(label);DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
        var b=ReadOnlyText();b.TextWrapping=TextWrapping.Wrap;b.Text=draft;root.Children.Add(b);
        foot.Children.Add(PeekAction("取消",()=>d.Close()));foot.Children.Add(Link("確認填入",()=>d.DialogResult=true,true));
        return d.ShowDialog()==true&&!locked;
    }
    static JobLink[] CheckpointList(Session t){
        return Links().Where(x=>Linked(t,x.Identity)==x&&FilePick.Absolute(x.Root)&&ObjectId(x.Base)).ToArray();
    }
    void Checkpoints(Window parent,Session t,JobLink preset){
        int epoch=t.Epoch;JobLink[] jobs;
        try{jobs=CheckpointList(t);}catch(Exception e){MessageBox.Show(parent,e.Message);return;}
        var d=Sheet("審查與復原",902,652);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page("審查與復原",t.Target.Endpoint+"    ·    以工作建立時的乾淨提交比對目前目錄，可能含其他人的變更。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var choice=Choice(page,"已綁定的 Git 檢查點",jobs.Select(x=>(String.IsNullOrEmpty(x.Name)?x.Identity:x.Name)+"   ·   "+Brief(x.Base)+"   "+x.Root).ToArray(),
                          jobs.Length==0?-1:Math.Max(Array.IndexOf(jobs,preset),0));
        var note=Info(jobs.Length==0?"請在「啟動並綁定」勾選記錄乾淨的 Git 起點。":"只允許復原既有、未暫存、可寫的 UTF-8 文字檔。");
        page.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        StudioRow result=null;
        choice.SelectionChanged+=delegate{list.Items.Clear();result=null;};
        var load=Link("讀取變更",delegate{},true);foot.Children.Add(load);load.IsEnabled=jobs.Length>0;
        load.Click+=async delegate{
            if(choice.SelectedIndex<0)return;
            var job=jobs[choice.SelectedIndex];
            page.IsEnabled=foot.IsEnabled=false;list.Items.Clear();result=null;
            try{
                var report=await Studio(t,epoch,"review",job.Root,job.Base);
                if(!d.IsVisible||report.entries==null||!ObjectId(report.key))return;
                var same=jobs.Where(x=>x!=job&&x.Root==job.Root).ToArray();
                var overlaps=new HashSet<string>();int skipped=0;
                foreach(var other in same.Take(5)){
                    if(!Live(t,epoch)||!d.IsVisible)return;
                    try{
                        var others=other.Base==job.Base?report:await Studio(t,epoch,"review",other.Root,other.Base);
                        foreach(var row in others.entries)overlaps.Add(row.path);
                    }catch(Exception){skipped++;}
                }
                foreach(var row in report.entries){
                    bool overlap=overlaps.Contains(row.path);
                    list.Items.Add(StudioItem(row,row.title,overlap?"其他工作也包含此變更，請核對來源":row.path,overlap));
                }
                result=report;note.Text=report.entries.Length+" 項"+(report.limited?"（已截短）":"")+
                    "    ·    與 "+Math.Min(same.Length,5)+" 份同目錄檢查點比對，無法判定修改者。"+(skipped>0?"部分檢查點無法比對。":"");
            }catch(Exception e){note.Text=e.Message;}
            finally{page.IsEnabled=foot.IsEnabled=true;}
        };
        var open=PeekAction("左右比對",async delegate{
            var item=list.SelectedItem as ListBoxItem;if(item==null||result==null)return;
            var job=jobs[choice.SelectedIndex];var row=(StudioRow)item.Tag;
            page.IsEnabled=foot.IsEnabled=list.IsEnabled=false;
            try{
                var data=await Studio(t,epoch,"compare-file",job.Root,job.Base,result.key,row.title);
                if(d.IsVisible&&Live(t,epoch)&&ReviewFile(d,t,epoch,job,result.key,row.title,data)){
                    list.Items.Clear();note.Text="已復原。請重新讀取變更。";
                }
            }catch(Exception ex){note.Text=ex.Message;}
            finally{page.IsEnabled=foot.IsEnabled=list.IsEnabled=true;}
        });
        foot.Children.Add(open);list.MouseDoubleClick+=delegate{if(open.IsEnabled)open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
        d.ShowDialog();
    }
    bool ReviewFile(Window parent,Session t,int epoch,JobLink job,string head,string name,StudioRow data){
        if(data.entries==null||!ObjectId(data.key)||data.text==null||data.detail==null)throw new InvalidDataException();
        var d=Sheet("左右比對",1040,672);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page(name,"左側為 "+Brief(job.Base)+"    ·    右側為目前工作檔。確認後只寫入工作檔，保留提交及暫存區。");
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var pick=Choice(page,"變更區塊   ·   起點行號 → 目前行號",new[]{"整份檔案"}.Concat(data.entries.Select((r,i)=>"#"+(i+1)+"    "+r.title)).ToArray(),data.entries.Length>0?1:0);
        var note=Info("");page.Children.Add(note);
        var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left=ReadOnlyText();var right=ReadOnlyText();left.Text=data.text;right.Text=data.detail;
        left.Margin=new Thickness(0,0,5,0);Grid.SetColumn(right,1);grid.Children.Add(left);grid.Children.Add(right);root.Children.Add(grid);
        Action mark=delegate{
            left.Select(0,0);right.Select(0,0);
            if(pick.SelectedIndex<=0)return;
            var r=data.entries[pick.SelectedIndex-1];
            foreach(var box in new[]{left,right}){
                var line=(int)Math.Max(0,Math.Min(box.LineCount-1,box==left?r.stamp:r.tokens));
                if(box.LineCount==0)continue;
                box.IsInactiveSelectionHighlightEnabled=true;box.ScrollToLine(Math.Max(0,line-3));
                var index=box.GetCharacterIndexFromLineIndex(line);
                if(index<0)continue;
                int end=line+1;
                if(box==right)end=(int)Math.Min(box.LineCount,line+Math.Max(1,r.remaining));
                else{
                    var range=Regex.Match(r.title??"",@"^[0-9]+-([0-9]{1,6})");
                    if(range.Success)end=Math.Min(box.LineCount,Int32.Parse(range.Groups[1].Value));
                }
                int stop=end>=box.LineCount?box.Text.Length:box.GetCharacterIndexFromLineIndex(end);
                box.SelectionBrush=ColorOf(box==left?"#EC997E":"#6ADBC0");
                box.SelectionOpacity=.5;
                box.Select(index,Math.Max(0,stop-index));
            }
        };
        pick.SelectionChanged+=delegate{mark();};d.ContentRendered+=delegate{mark();right.Focus();};
        bool saving=false;d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(saving&&!locked)e.Cancel=true;};
        foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        foot.Children.Add(Link("預覽復原",async delegate{
            var choice=pick.SelectedIndex==0?"all":(pick.SelectedIndex-1).ToString();
            saving=true;page.IsEnabled=foot.IsEnabled=false;
            try{
                var preview=await Studio(t,epoch,"undo-preview",job.Root,job.Base,head,name,data.key,choice);
                if(!d.IsVisible||!ReviewPatch(d,"確認復原",job.Root+"/"+name+"    ·    "+pick.Text,preview.text,true))return;
                var result=await Studio(t,epoch,"undo",job.Root,job.Base,head,name,data.key,choice);
                if(result.text!="saved")throw new IOException("請核對遠端檔案。");
                saving=false;if(d.IsVisible)d.DialogResult=true;
            }catch(Exception ex){note.Text=ex.Message;}finally{saving=false;page.IsEnabled=foot.IsEnabled=true;}
        },true));return d.ShowDialog()==true;
    }

 }
}
