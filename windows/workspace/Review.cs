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

    void GitReview(Window parent,Session t,StudioRow tree){
        int epoch=t.Epoch;
        var d=Sheet("審查與復原",902,652);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page("審查與復原",t.Target.Endpoint+"    ·    "+tree.path);
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var basis=Input(page,"比對基準  ·  預設為所選工作目錄的提交",tree.key,64);
        var note=Info("只允許復原既有、未暫存、可寫的 UTF-8 文字檔。");
        page.Children.Add(note);
        var list=StudioList();root.Children.Add(list);
        StudioRow result=null;
        basis.TextChanged+=delegate{list.Items.Clear();result=null;};
        var load=Link("讀取變更",delegate{},true);foot.Children.Add(load);
        load.Click+=async delegate{
            if(!ObjectId(basis.Text)){note.Text="請輸入完整的提交代號。";return;}
            page.IsEnabled=foot.IsEnabled=false;list.Items.Clear();result=null;
            try{
                var report=await Studio(t,epoch,"review",tree.path,basis.Text);
                if(!d.IsVisible||report.entries==null||!ObjectId(report.key))return;
                foreach(var row in report.entries)list.Items.Add(StudioItem(row,row.title,row.path));
                result=report;note.Text=report.entries.Length+" 項"+(report.limited?"（已截短）":"")+"    ·    選擇檔案後按「左右比對」。";
            }catch(Exception e){note.Text=e.Message;}
            finally{page.IsEnabled=foot.IsEnabled=true;}
        };
        var open=PeekAction("左右比對",async delegate{
            var item=list.SelectedItem as ListBoxItem;if(item==null||result==null)return;
            var row=(StudioRow)item.Tag;
            page.IsEnabled=foot.IsEnabled=list.IsEnabled=false;
            try{
                var data=await Studio(t,epoch,"compare-file",tree.path,basis.Text,result.key,row.title);
                if(d.IsVisible&&Live(t,epoch)&&ReviewFile(d,t,epoch,tree.path,basis.Text,result.key,row.title,data)){
                    list.Items.Clear();note.Text="已復原。請重新讀取變更。";
                }
            }catch(Exception ex){note.Text=ex.Message;}
            finally{page.IsEnabled=foot.IsEnabled=list.IsEnabled=true;}
        });
        foot.Children.Add(open);list.MouseDoubleClick+=delegate{if(open.IsEnabled)open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
        d.ShowDialog();
    }
    bool ReviewFile(Window parent,Session t,int epoch,string path,string basis,string head,string name,StudioRow data){
        if(data.entries==null||!ObjectId(data.key)||data.text==null||data.detail==null)throw new InvalidDataException();
        var d=Sheet("左右比對",1040,672);d.Owner=parent;var root=Body(d);var foot=Footer(root);
        var page=Page(name,"左側為 "+Brief(basis)+"    ·    右側為目前工作檔。確認後只寫入工作檔，保留提交及暫存區。");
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
                var preview=await Studio(t,epoch,"undo-preview",path,basis,head,name,data.key,choice);
                if(!d.IsVisible||!ReviewPatch(d,"確認復原",path+"/"+name+"    ·    "+pick.Text,preview.text,true))return;
                var result=await Studio(t,epoch,"undo",path,basis,head,name,data.key,choice);
                if(result.text!="saved")throw new IOException("請核對遠端檔案。");
                saving=false;if(d.IsVisible)d.DialogResult=true;
            }catch(Exception ex){note.Text=ex.Message;}finally{saving=false;page.IsEnabled=foot.IsEnabled=true;}
        },true));return d.ShowDialog()==true;
    }

 }
}
