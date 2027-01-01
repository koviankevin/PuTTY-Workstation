using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Workstation {

 internal partial class Workspace {
    const int EditLimit=112*1024;
    static readonly UTF8Encoding StrictText=new UTF8Encoding(false,true);
    static string LocalText(byte[] bytes){
        if(bytes.Length>EditLimit)throw new IOException("檔案超過 112 KiB。");
        string value=StrictText.GetString(bytes);
        if(Regex.IsMatch(value,@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]"))throw new InvalidDataException();
        return value.TrimStart('\uFEFF').Replace("\r\n","\n").Replace("\n","\r\n");
    }
    static byte[] Edited(string text,string original){
        var line=original.Contains("\r\n")?"\r\n":"\n";
        var bytes=StrictText.GetBytes((original.StartsWith("\uFEFF",StringComparison.Ordinal)?"\uFEFF":"")+
            text.Replace("\r\n","\n").Replace("\n",line));
        if(bytes.Length>EditLimit)throw new IOException("編輯上限為 112 KiB。");
        return bytes;
    }
    static async Task<string> CodeEdit(string path,byte[] data){
        var exe=CodePath();
        if(exe==null)throw new IOException("找不到標準安裝位置的 VS Code。");
        var cli=Path.Combine(Path.GetDirectoryName(exe),"resources","app","out","cli.js");
        if(!File.Exists(cli))throw new IOException("找不到 VS Code 命令列介面。");
        var ext=TextSuffix(path);
        string file=Path.Combine(Path.GetTempPath(),"pw-"+Guid.NewGuid().ToString("N")+ext);
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.Write(data,0,data.Length);
        try{
            var infoStart=new System.Diagnostics.ProcessStartInfo(exe,
                "\""+cli+"\" --new-window --wait --disable-extensions \""+file+"\""){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetTempPath()};
            infoStart.EnvironmentVariables["ELECTRON_RUN_AS_NODE"]="1";
            using(var p=System.Diagnostics.Process.Start(infoStart)){
                await Task.Run(()=>p.WaitForExit());
                if(p.ExitCode!=0)throw new IOException("VS Code 未正常結束。");
            }
            var info=new FileInfo(file);
            if(!info.Exists||info.Length>EditLimit||(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            return LocalText(File.ReadAllBytes(file));
        }finally{try{File.Delete(file);}catch(IOException){}}
    }
    async void EditRemote(Window owner,Session t,string path,bool sync=false){
        int epoch=t.Epoch;
        if(!Live(t,epoch)||!Confirm(owner,"遠端編輯","在這台受信任的主機用 Python 3 讀取原檔？支援 112 KiB 內的 UTF-8 一般檔案。開始同步或手動寫回前會再確認。\n\n"+
            t.Target.Endpoint+"\n"+path))return;
        try{
            var data=await Studio(t,epoch,"open",path);
            if(!FilePick.Absolute(data.path))throw new InvalidDataException("遠端未提供可核對的完整路徑。");
            if(owner.IsVisible&&Live(t,epoch)){
                if(sync)LiveEditor(t,epoch,data.path,data);
                else EditBuffer(owner,t,epoch,data.path,data);
            }
        }catch(Exception ex){if(owner.IsVisible&&!locked)MessageBox.Show(owner,ex.Message,"遠端編輯");}
    }
    bool EditBuffer(Window owner,Session t,int epoch,string path,StudioRow data,string restored=null){
        if(!ObjectId(data.key))throw new InvalidDataException();
        var raw=Convert.FromBase64String(data.text);string original=StrictText.GetString(raw),initial=LocalText(raw);
        var d=Sheet("遠端編輯",1060,674);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var caption=Label(t.Target.Endpoint+"    ·    "+path,"#E0EBFA",16);caption.ToolTip=path;
        DockPanel.SetDock(caption,Dock.Top);root.Children.Add(caption);
        var bar=new WrapPanel{Margin=new Thickness(0,12,0,10)};DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
        var search=new TextBox{Width=144,Height=32,ToolTip="搜尋"};var replacement=new TextBox{Width=165,Height=32,ToolTip="取代為"};
        var note=Info("先預覽差異再寫回。原檔被改動時將停止儲存。");DockPanel.SetDock(note,Dock.Bottom);root.Children.Add(note);
        var grid=new Grid();root.Children.Add(grid);
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(56)});
        grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(0)});
        var edit=ReadOnlyText();edit.IsReadOnly=false;edit.Text=initial;edit.MaxLength=EditLimit*2;
        edit.AcceptsTab=true;edit.TextWrapping=TextWrapping.NoWrap;edit.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var lineNumbers=new TextBlock{FontFamily=edit.FontFamily,FontSize=14,Foreground=ColorOf("#839CBC"),TextAlignment=TextAlignment.Right,
            Margin=new Thickness(0,11,9,0),ClipToBounds=true};
        TextBlock.SetLineHeight(edit,20);lineNumbers.LineHeight=20;
        grid.Children.Add(lineNumbers);Grid.SetColumn(edit,1);grid.Children.Add(edit);
        var preview=CodeList();Grid.SetColumn(preview,2);grid.Children.Add(preview);
        bool color=false,waiting=false,saved=false,dirty=false;
        Action number=delegate{
            int start=edit.GetFirstVisibleLineIndex(),last=edit.GetLastVisibleLineIndex();
            if(start>=0&&last>=start)lineNumbers.Text=String.Join("\n",Enumerable.Range(start+1,Math.Min(last-start+1,300)));
        };
        Action paint=delegate{
            if(!color)return;
            var lines=edit.Text.Replace("\r","").Split('\n');
            preview.ItemsSource=lines.Select((s,i)=>new CodeRow{Number=i+1,Value=s,Hash=Regex.IsMatch(path,@"(?i)\.(py|sh|yaml|tcl)$")}).ToList();
            int focus=edit.GetLineIndexFromCharacterIndex(edit.CaretIndex);
            if(focus>=0&&focus<preview.Items.Count){preview.SelectedIndex=focus;preview.ScrollIntoView(preview.Items[focus]);}
        };
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(220)};
        timer.Tick+=delegate{timer.Stop();if(d.IsVisible)paint();};d.Closed+=delegate{timer.Stop();};
        var journal=new EditJournal(t,path,data.key);
        var checkpointDraft=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        Func<bool> keep=delegate{
            checkpointDraft.Stop();
            try{
                if(dirty&&!saved)journal.Store(Edited(edit.Text,original));else journal.Clear();
                return true;
            }catch(Exception ex){note.Text="未能備份草稿。"+ex.Message;return false;}
        };
        checkpointDraft.Tick+=delegate{keep();};
        edit.TextChanged+=delegate{
            dirty=edit.Text!=initial;timer.Stop();if(color)timer.Start();
            if(!checkpointDraft.IsEnabled)checkpointDraft.Start();
        };
        if(restored!=null)edit.Text=restored;
        edit.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((sender,e)=>number()));
        edit.SelectionChanged+=delegate{if(color){timer.Stop();timer.Start();}};
        Action next=delegate{
            var s=search.Text;if(s=="")return;
            var start=edit.SelectionStart+edit.SelectionLength;
            int i=edit.Text.IndexOf(s,start,StringComparison.Ordinal);
            if(i<0)i=edit.Text.IndexOf(s,StringComparison.Ordinal);
            if(i<0){note.Text="找不到符合的文字。";return;}
            edit.Focus();edit.Select(i,s.Length);edit.ScrollToLine(edit.GetLineIndexFromCharacterIndex(i));
        };
        bar.Children.Add(Label("搜尋   ","#A2B7D1",13));bar.Children.Add(search);bar.Children.Add(PeekAction("下一個",next));
        bar.Children.Add(Label("取代為   ","#A2B7D1",13));bar.Children.Add(replacement);
        bar.Children.Add(PeekAction("取代",()=>{if(search.Text!=""&&edit.SelectedText==search.Text)edit.SelectedText=replacement.Text;next();}));
        bar.Children.Add(PeekAction("全部取代",delegate{
            if(search.Text=="")return;
            int count=Regex.Matches(edit.Text,Regex.Escape(search.Text)).Count;
            if(edit.Text.Length+(long)count*(replacement.Text.Length-search.Text.Length)>EditLimit*2){note.Text="取代後會超過容量。";return;}
            if(count>0&&Confirm(d,"全部取代","取代 "+count+" 處？仍需確認後才會寫回。"))edit.Text=edit.Text.Replace(search.Text,replacement.Text);
        }));
        bar.Children.Add(PeekAction("語法預覽",delegate{
            color=!color;grid.ColumnDefinitions[2].Width=color?new GridLength(1,GridUnitType.Star):new GridLength(0);paint();
        }));
        Action<bool> busy=value=>{waiting=value;foot.IsEnabled=edit.IsEnabled=bar.IsEnabled=!value;};
        var external=PeekAction("用 VS Code 編輯",delegate{});
        external.Click+=async delegate{
            if(!Confirm(d,"VS Code","建立本機暫存副本？VS Code 可能保留歷史。儲存並關閉檔案後會載回編輯器，確認差異才會上傳。"))return;
            busy(true);note.Text="在 VS Code 儲存並關閉此檔案後返回。";
            try{string nextText=await CodeEdit(path,Edited(edit.Text,original));if(d.IsVisible){edit.Text=nextText;note.Text="已載入本機內容，尚未寫回。";}}
            catch(Exception ex){note.Text=ex.Message;}finally{busy(false);}
        };
        var save=Link("預覽差異並儲存",delegate{},true);
        save.Click+=async delegate{
            if(!dirty||waiting){note.Text="沒有變更。";return;}
            busy(true);
            try{
                var changed=Edited(edit.Text,original);
                var newText=Convert.ToBase64String(changed);
                var diff=await Studio(t,epoch,"preview",path,data.key,newText);
                if(!d.IsVisible||String.IsNullOrEmpty(diff.text)||!ReviewPatch(d,"確認遠端變更",t.Target.Endpoint+"    ·    "+path,diff.text,true))return;
                await SaveVersioned(t,epoch,path,data.key,raw,changed);
                t.Files.Loaded=false;saved=true;busy(false);d.Close();
                if(restored==null&&owner!=w&&owner.IsVisible)owner.Close();
                if(t==active&&t.Files.Open)Request(t,Sftp.List,t.Files.Directory,null);
            }catch(Exception ex){note.Text=ex.Message;}finally{busy(false);}
        };
        foot.Children.Add(PeekAction("儲存時同步…",delegate{
            if(dirty||waiting){note.Text="請先儲存目前的內容，再啟動同步。";return;}
            d.Close();if(owner!=w&&owner.IsVisible)owner.Close();
            if(Live(t,epoch))LiveEditor(t,epoch,path,data);
        }));
        foot.Children.Add(external);foot.Children.Add(PeekAction("關閉",()=>d.Close()));foot.Children.Add(save);
        d.PreviewKeyDown+=delegate(object s,KeyEventArgs e){
            if(waiting||Keyboard.Modifiers!=ModifierKeys.Control)return;
            if(e.Key==Key.F){search.Focus();search.SelectAll();e.Handled=true;}
            if(e.Key==Key.S){save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));e.Handled=true;}
        };
        bool discard=false;
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(saved||!dirty&&!waiting)return;
            if(waiting&&!locked){e.Cancel=true;return;}
            if(!locked){
                var answer=MessageBox.Show(d,"保留草稿以便稍後繼續？\n「否」放棄這次修改。","關閉編輯器",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Yes);
                if(answer==MessageBoxResult.Cancel){e.Cancel=true;return;}
                discard=answer==MessageBoxResult.No;
            }
            if(!discard&&!keep()&&!locked)e.Cancel=true;
        };
        d.Closed+=delegate{
            checkpointDraft.Stop();
            if(!saved&&dirty&&!discard&&keep())RecordNotice("已保留編輯草稿","從快速搜尋選「找回編輯草稿」。",t);
            journal.DisposeRecord(saved||discard||!dirty);
        };
        d.ContentRendered+=delegate{edit.Focus();number();};d.ShowDialog();
        return saved;
    }
 }
}
