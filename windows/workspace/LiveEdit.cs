using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Diagnostics;

namespace Workstation {
 internal partial class Workspace {
    static string CodePath(){
        return new[]{
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Microsoft VS Code","Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Microsoft VS Code","Code.exe")}.FirstOrDefault(File.Exists);
    }
    static string TextSuffix(string path){
        string ext=Path.GetExtension(path);
        return Regex.IsMatch(ext,@"\A\.(py|js|jsx|ts|tsx|cs|sv|v|vhd|go|rs|java|h|cpp|c|sh|tcl|md|csv|log|json|yaml|yml|toml|txt|ini|xml|cfg|conf)\z",RegexOptions.IgnoreCase)?ext:".txt";
    }
    static async Task<string> SaveChecked(Session t,int epoch,string path,string key,byte[] bytes){
        var result=await Studio(t,epoch,"write",path,key,Convert.ToBase64String(bytes));
        using(var input=new MemoryStream(bytes,false))
            if(result.text!="saved"||!ValidDigest(result.key)||result.detail!=FileTask.Hash(input))
                throw new IOException("寫入結果未確認。請比對遠端檔案後再操作。");
        t.Files.Loaded=false;
        return result.key;
    }

    sealed class Draft {
        internal string FileName,Original,Key;
        internal byte[] Saved;
        byte[] candidate;
        internal Draft(string path,StudioRow data){
            if(!ValidDigest(data.key))throw new InvalidDataException();
            Saved=Convert.FromBase64String(data.text);Key=data.key;
            LocalText(Saved);
            Original=StrictText.GetString(Saved);
            FileName=Path.Combine(Path.GetTempPath(),"pw-"+Guid.NewGuid().ToString("N")+TextSuffix(path));
            using(var stream=new FileStream(FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                stream.Write(Saved,0,Saved.Length);
        }
        internal byte[] Read(){
            var info=new FileInfo(FileName);
            if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("本機副本不存在或已變更類型。");
            using(var s=new FileStream(FileName,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(s.Length>EditLimit)throw new InvalidDataException("編輯上限為 112 KiB。");
                byte[] bytes=new BinaryReader(s).ReadBytes((int)s.Length);
                string text=LocalText(bytes);
                if(text.Replace("\r\n","").Contains("\r")||StrictText.GetString(bytes).StartsWith("\uFEFF\uFEFF",StringComparison.Ordinal))
                    throw new InvalidDataException("請檢查檔案編碼與換行。");
                return Edited(text,Original);
            }
        }
        internal byte[] Poll(){
            byte[] value=Read();
            if(value.SequenceEqual(Saved)){candidate=null;return null;}
            if(candidate==null||!candidate.SequenceEqual(value)){candidate=value;return null;}
            if(value.Length==0||LocalText(value).Length==0)
                throw new InvalidDataException("不自動清空遠端檔案，請改用手動編輯。");
            return value;
        }
        internal void Acknowledge(byte[] bytes,string key){Saved=bytes;Key=key;candidate=null;}
        internal bool Clean(){
            try{return Read().SequenceEqual(Saved);}catch(Exception){return false;}
        }
    }

    void LiveEditor(Session t,int epoch,string path,StudioRow data){
        var d=Sheet("本機編輯器同步",624,420);
        var root=Body(d);var foot=Footer(root);
        var page=Page("儲存時同步",t.Target.Endpoint+"\n"+path);root.Children.Add(Scroll(page));
        var code=CodePath();
        var choice=Choice(page,"本機編輯器",code==null?new[]{"記事本"}:new[]{"VS Code","記事本"},0);
        var note=Info("開始後，此檔案每次儲存會自動寫回遠端，不再逐次詢問。遠端有變更時停止同步。編輯器可能保留本機歷史。");
        page.Children.Add(note);
        var local=Input(page,"本機暫存副本","",4096);local.IsReadOnly=true;
        Draft draft=null;bool writing=false,stopped=false;int unavailable=0;
        var journal=new EditJournal(t,path,data.key);
        string synced="等待本機儲存。完成編輯後請按「結束同步」。";
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(700)};
        var stop=Link("關閉",()=>d.Close());
        var start=Link("開始同步",delegate{},true);
        var compare=PeekAction("比對遠端",delegate{});
        compare.Visibility=Visibility.Collapsed;
        compare.Click+=async delegate{
            if(!stopped||draft==null||!Live(t,epoch)){note.Text="請重新登入後再比對，原副本已保留。";return;}
            compare.IsEnabled=false;
            try{
                var latest=await Studio(t,epoch,"open",path);
                string changes=CompareLines(LocalText(Convert.FromBase64String(latest.text)),LocalText(draft.Read()));
                if(d.IsVisible&&!locked)PlainView("− 遠端   /   + 本機副本    ·    "+path,changes);
            }catch(Exception ex){note.Text=ex.Message;}finally{compare.IsEnabled=true;}
        };
        foot.Children.Add(compare);foot.Children.Add(stop);foot.Children.Add(start);
        Action<string> fail=why=>{
            timer.Stop();stopped=true;stop.Content="保留副本並關閉";
            compare.Visibility=Visibility.Visible;
            note.Text="已停止同步。"+why+" 本機副本已保留。";
            if(!locked)Notify("已停止同步",t.Target.Endpoint+"   ·   "+why,t);
        };
        timer.Tick+=async delegate{
            if(stopped||writing||draft==null)return;
            if(!Live(t,epoch)){fail("原連線已變更或已鎖定。");return;}
            if(t.Files.Busy){note.Text="等待檔案通道可用…";return;}
            byte[] bytes;
            try{bytes=draft.Poll();unavailable=0;}
            catch(IOException ex){if(++unavailable>=5)fail(ex.Message);return;}
            catch(Exception ex){fail(ex.Message);return;}
            if(bytes==null){note.Text=synced;return;}
            writing=true;stop.IsEnabled=false;note.Text="正在核對原檔並同步…";
            try{
                journal.Store(bytes,draft.FileName,draft.Key);
                var key=await SaveVersioned(t,epoch,path,draft.Key,draft.Saved,bytes);
                draft.Acknowledge(bytes,key);
                if(!stopped)journal.Store(bytes,draft.FileName,key);
                note.Text=synced=DateTime.Now.ToString("HH:mm:ss")+"  已同步並核對 SHA-256。完成編輯後請按「結束同步」。";
            }catch(Exception ex){fail(ex.Message);}
            finally{writing=false;stop.IsEnabled=true;}
        };
        start.Click+=delegate{
            if(draft!=null||!Live(t,epoch)){note.Text="請重新開啟檔案。";return;}
            try{
                draft=new Draft(path,data);local.Text=draft.FileName;
                journal.Store(draft.Saved,draft.FileName,draft.Key);
                var useCode=code!=null&&choice.SelectedIndex==0;
                var exe=useCode?code:Path.Combine(Environment.SystemDirectory,"notepad.exe");
                var args=(useCode?"--new-window --disable-extensions ":"")+"\""+draft.FileName+"\"";
                using(var p=Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,WorkingDirectory=Path.GetTempPath()}))
                    if(p==null)throw new IOException("無法開啟編輯器。");
                choice.IsEnabled=false;start.Visibility=Visibility.Collapsed;stop.Content="結束同步";
                note.Text="等待本機儲存…";timer.Start();
            }catch(Exception ex){
                if(draft!=null)try{File.Delete(draft.FileName);}catch(Exception){}
                journal.DisposeRecord(true);draft=null;local.Text="";note.Text=ex.Message;
            }
        };
        bool cleanup=false;
        d.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(locked||draft==null||stopped)return;
            if(writing){e.Cancel=true;return;}
            timer.Stop();
            if(!draft.Clean()){
                if(!Confirm(d,"尚未同步","仍有未同步的內容。結束同步並保留本機副本？\n"+draft.FileName)){
                    e.Cancel=true;if(!locked)timer.Start();return;
                }
            }else cleanup=true;
        };
        d.Closed+=delegate{
            timer.Stop();stopped=true;
            bool clean=cleanup&&draft!=null&&draft.Clean();
            if(!clean&&draft!=null)try{journal.Store(draft.Read(),draft.FileName,draft.Key);}catch(Exception){}
            journal.DisposeRecord(clean);
            if(clean)
                try{File.Delete(draft.FileName);}catch(Exception){if(!locked)Warn("暫存副本仍在 "+draft.FileName);}
        };
        d.Show();
    }
 }
}
