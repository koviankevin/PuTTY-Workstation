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
    static IEnumerable<Uri> DetectedLinks(string text){
        var seen=new HashSet<string>();
        foreach(Match m in Regex.Matches(text,@"https?://(?:localhost|127\.0\.0\.1):[0-9]{1,5}(?=[/\s?#]|$)[^\s""'<>]*",RegexOptions.IgnoreCase)){
            var uri=WebAddress(m.Value);
            if(uri!=null&&uri.IsLoopback&&seen.Add(uri.AbsoluteUri))yield return uri;
            if(seen.Count>=24)yield break;
        }
    }
    static int LocalPort(int preferred){
        foreach(int port in new[]{preferred,0}){
            var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,port);
            try{
                listener.ExclusiveAddressUse=true;listener.Start();
                return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            }catch(System.Net.Sockets.SocketException){}finally{listener.Stop();}
        }
        throw new IOException("找不到可用的本機埠。");
    }
    async void DetectTick(Session t){
        if(!t.DetectPorts||t!=active||t.Files.Busy||!w.IsEnabled||DateTime.UtcNow<t.NextScan||!Live(t,t.Epoch))return;
        int epoch=t.Epoch;
        t.NextScan=DateTime.UtcNow.AddSeconds(5);
        try{
            var urls=DetectedLinks((await TabFrame(t,epoch)).Text).ToList();
            if(!t.DetectPorts||!Live(t,epoch)||t!=active||!w.IsEnabled)return;
            var hit=urls.FirstOrDefault(x=>!t.SeenPorts.Contains(x.Port));
            if(hit==null)return;
            t.SeenPorts.Add(hit.Port);
            if(!muted&&Ask(t.Target.Endpoint+"    ·    偵測到 localhost:"+hit.Port+"\n要查看轉送建議嗎？")&&Live(t,epoch)&&active==t)Visit(t,hit);
            else RecordNotice("偵測到開發服務",t.Target.Name+"   ·   localhost:"+hit.Port,t,null);
        }catch(Exception){t.DetectPorts=false;}
    }
    void Services(Window owner,Session t){
        int epoch=t.Epoch;
        var d=Sheet("偵測開發服務",740,510);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var page=Page("偵測開發服務",t.Target.Endpoint+"    ·    只檢查目前可見的終端文字，不掃描網路。");
        var auto=Flag(page,"此分頁在前景時，每 5 秒偵測新的 localhost 連結，斷線後停止",t.DetectPorts);
        auto.Click+=delegate{if(Live(t,epoch)){t.DetectPorts=auto.IsChecked==true;t.SeenPorts.Clear();}};
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var list=StudioList();root.Children.Add(list);
        var read=PeekAction("偵測目前畫面",delegate{});
        read.Click+=async delegate{
            read.IsEnabled=false;list.Items.Clear();
            try{
                foreach(var uri in DetectedLinks((await TabFrame(t,epoch)).Text))
                    list.Items.Add(StudioItem(uri,uri.GetLeftPart(UriPartial.Authority),uri.AbsolutePath));
                if(list.Items.Count!=0)list.SelectedIndex=0;else list.Items.Add("未找到 localhost 或 127.0.0.1 的網址。");
            }catch(Exception ex){list.Items.Add(ex.Message);}finally{read.IsEnabled=true;}
        };
        foot.Children.Add(read);foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        foot.Children.Add(Link("查看轉送建議",delegate{
            var item=list.SelectedItem as ListBoxItem;
            if(item!=null&&Live(t,epoch)&&t==active){
                d.Close();if(owner!=w)owner.Close();Visit(t,(Uri)item.Tag);
            }
        },true));d.ShowDialog();
    }
    static string DisplaySequence(string hex){
        if(String.IsNullOrEmpty(hex)||!Regex.IsMatch(hex,@"\A(?:[0-9a-f]{2}){1,16}\z"))return "沒有收到資料";
        return String.Join(" ",Enumerable.Range(0,hex.Length/2).Select(i=>{
            int c=Convert.ToInt32(hex.Substring(i*2,2),16);return c==27?"ESC":c>=32&&c<=126?((char)c).ToString():"?";
        }));
    }
    void Diagnostics(Session t){
        int epoch=t.Epoch;var d=Sheet("鍵盤與滑鼠診斷",770,604);
        var root=Body(d);var foot=Footer(root);
        var page=Page("鍵盤與滑鼠診斷",t.Target.Endpoint+"    ·    點測試區後按方向鍵，可搭配 Shift、Ctrl 和 Alt。其他按鍵不會記錄。");
        var sample=new Border{Background=ColorOf("#0C1520"),Focusable=true,Padding=new Thickness(14),MinHeight=70};
        var caption=Info("點此測試方向鍵、滑鼠按鈕與滾輪。","#78E4C9");sample.Child=caption;page.Children.Add(sample);
        var result=Info("讀取這個分頁的 PuTTY 設定…","#DCE9F9");page.Children.Add(result);
        var mouse=Info("");page.Children.Add(mouse);
        var profile=Choice(page,"相容性設定  ·  儲存後下次連線生效",new[]{"PuTTY 傳統    ·    傳統方向鍵","tmux    ·    xterm 方向鍵，保留遠端快捷鍵","Codex    ·    xterm 方向鍵，保留 Shift 組合","Vim    ·    保留遠端快捷鍵、關閉浮動選單"},t.Target.LegacyArrows?0:2);
        var info=Info("遠端測試僅傳送選定的方向鍵序列，使用獨立 tmux，忽略使用者設定。");page.Children.Add(info);
        var test=PeekAction("測試遠端與 tmux",delegate{});test.IsEnabled=false;
        bool pending=false;string hex=null;
        Action<char,int> inspect=async (arrow,flags)=>{
            if(pending||!Live(t,epoch)||t.Files.Busy)return;
            pending=true;test.IsEnabled=false;t.Files.Busy=true;
            try{
                var data=await Task.Run(()=>Sftp.Operation(t.Engine,Sftp.KeyTest,".",arrow+flags.ToString()));
                if(!Live(t,epoch)||data.Length<3)throw new IOException("無法讀取核心。");
                hex=BitConverter.ToString(data,1).Replace("-","").ToLowerInvariant();
                caption.Text=((flags&2)!=0?"Ctrl + ":"")+((flags&1)!=0?"Shift + ":"")+((flags&4)!=0?"Alt + ":"")+"↑↓→←"[arrow-'A'];
                result.Text="PuTTY 編碼    "+DisplaySequence(hex)+"    ·    "+((data[0]&4)!=0?"應用程式游標":"一般游標");
                mouse.Text="滑鼠    "+((data[0]&1)==0?"PuTTY 本機選字":"遠端接收"+((data[0]&2)!=0?"，按住 Shift 可改為本機選字":""));
                test.IsEnabled=true;
            }catch(Exception ex){info.Text=ex.Message;}finally{pending=t.Files.Busy=false;}
        };
        sample.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            var k=e.Key==Key.System?e.SystemKey:e.Key;
            int n=Array.IndexOf(new[]{Key.Up,Key.Down,Key.Right,Key.Left},k);
            if(n<0)return;e.Handled=true;var mod=Keyboard.Modifiers;
            inspect("ABCD"[n],((mod&ModifierKeys.Shift)!=0?1:0)|((mod&ModifierKeys.Control)!=0?2:0)|((mod&ModifierKeys.Alt)!=0?4:0));
        };
        sample.MouseDown+=delegate(object sender,MouseButtonEventArgs e){sample.Focus();caption.Text="測試區    "+e.ChangedButton+"    "+Keyboard.Modifiers;e.Handled=true;};
        sample.MouseWheel+=delegate(object sender,MouseWheelEventArgs e){caption.Text=e.Delta>0?"滾輪向上":"滾輪向下";e.Handled=true;};
        test.Click+=async delegate{
            if(pending||hex==null)return;
            pending=true;test.IsEnabled=false;
            try{
                var r=await Studio(t,epoch,"probe",hex);
                result.Text="PuTTY    "+DisplaySequence(hex)+"\n遠端收到    "+DisplaySequence(r.text)+
                    "\ntmux 窗格    "+DisplaySequence(r.detail)+"    ·    "+(r.text==hex&&r.detail==hex?"一致":"請檢查 tmux 或鍵盤模式");
            }catch(Exception ex){info.Text=ex.Message;}finally{pending=false;test.IsEnabled=true;}
        };
        foot.Children.Add(test);foot.Children.Add(PeekAction("儲存相容性設定",delegate{
            var site=db.All.FirstOrDefault(x=>x.Name==t.Target.Name&&x.Endpoint==t.Target.Endpoint);
            if(site==null){info.Text="請先儲存此站台。";return;}
            if(!Confirm(d,"儲存相容性設定","更新 "+Tag(site)+" 的方向鍵、Ctrl+F 和工作台快捷鍵偏好？"))return;
            try{
                var next=site.Copy();int p=profile.SelectedIndex;
                next.LegacyArrows=p==0;next.PassSpace=next.PassStudio=p==1||p==3;next.CtrlFind=false;
                if(p==3)next.SelectionMenu=false;
                db.Update(site,next);foreach(var v in windows)v.RefreshSites();info.Text="已儲存，重新連線後套用。";
            }catch(Exception ex){info.Text=ex.Message;}
        }));foot.Children.Add(PeekAction("關閉",()=>d.Close()));
        root.Children.Add(Scroll(page));d.ContentRendered+=delegate{sample.Focus();inspect('D',1);};d.ShowDialog();
    }
 }
}
