using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Serialization;
using System.IO.Compression;
namespace Workstation {
 public class Archive {
    public List<Site> Sites;
    public List<WindowLayout> Windows;
 }
 public class DesktopOptions {
    public bool Hello, Resume;
    public int Idle;
    public string Excludes="";
    public string KeyMap="",Publisher="", Directory="";
 }
 internal static class Consent {
    [ComImport,Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Verifier {
        void GetIids();void GetRuntimeClassName();void GetTrustLevel();
        void RequestVerificationForWindowAsync(IntPtr owner,IntPtr message,ref Guid id,[MarshalAs(UnmanagedType.Interface)]out Verification result);
    }
    [ComImport,Guid("fd596ffd-2318-558f-9dbe-d21df43764a5"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Verification {
        void GetIids();void GetRuntimeClassName();void GetTrustLevel();
        void SetCompleted();void GetCompleted();void GetResults(out int value);
    }
    [ComImport,Guid("00000036-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface AsyncInfo {
        void GetIids();void GetRuntimeClassName();void GetTrustLevel();
        void GetId();void GetStatus(out int value);
    }
    [DllImport("combase.dll",PreserveSig=false,CharSet=CharSet.Unicode)]static extern void WindowsCreateString(string value,int length,out IntPtr str);
    [DllImport("combase.dll")]static extern int WindowsDeleteString(IntPtr str);
    [DllImport("combase.dll",PreserveSig=false)]static extern void RoGetActivationFactory(IntPtr name,ref Guid id,[MarshalAs(UnmanagedType.Interface)]out Verifier result);
    static Verifier Factory(){
        const string cls="Windows.Security.Credentials.UI.UserConsentVerifier";
        IntPtr name=IntPtr.Zero;
        try{
            WindowsCreateString(cls,cls.Length,out name);
            var id=typeof(Verifier).GUID;Verifier factory;RoGetActivationFactory(name,ref id,out factory);
            return factory;
        }finally{if(name!=IntPtr.Zero)WindowsDeleteString(name);}
    }
#if TEST_BUILD
    internal static bool Available(){return Factory()!=null;}
#endif
    internal static async Task<bool> Confirm(Window owner){
        IntPtr message=IntPtr.Zero;
        try{
            const string text="驗證 PuTTY Workstation 使用者身分";
            WindowsCreateString(text,text.Length,out message);
            var factory=Factory();
            var opid=typeof(Verification).GUID;Verification operation;
            factory.RequestVerificationForWindowAsync(new WindowInteropHelper(owner).Handle,message,ref opid,out operation);
            var status=(AsyncInfo)operation;int state;
            do{await Task.Delay(100);status.GetStatus(out state);}while(state==0);
            if(state!=1)return false;
            int result;operation.GetResults(out result);return result==0;
        }catch(Exception){return false;}
        finally{if(message!=IntPtr.Zero)WindowsDeleteString(message);}
    }
 }
 internal partial class Workspace {

    static DesktopOptions options=new DesktopOptions();
    static bool locked,checkedUpdate;
    static string HomePath {get{return Path.GetDirectoryName(db.LayoutPath);}}
    static string SettingsPath {get{return Path.Combine(HomePath,"desktop.xml");}}
    [StructLayout(LayoutKind.Sequential)]struct LastInput {internal uint size,when;}
    [DllImport("user32.dll")]static extern bool GetLastInputInfo(ref LastInput input);
    static byte[] Serialize<T>(T obj){
        using(var stream=new MemoryStream()){new XmlSerializer(typeof(T)).Serialize(stream,obj);return stream.ToArray();}
    }
    static T Deserialize<T>(byte[] data){
        var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4194304};
        using(var input=XmlReader.Create(new MemoryStream(data),settings))return (T)new XmlSerializer(typeof(T)).Deserialize(input);
    }
    static void Atomic(string path,byte[] bytes){
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes,0,bytes.Length);file.Flush(true);}
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static bool LocalUpdateSource(string dir,string pin){
        if(String.IsNullOrEmpty(dir)||!Regex.IsMatch(pin??"",@"\A[0-9a-fA-F]{64}\z")||
           !Regex.IsMatch(dir,@"\A[A-Za-z]:\\")||dir.Length>500)return false;
        try{
            if(new DriveInfo(Path.GetPathRoot(dir)).DriveType!=DriveType.Fixed)return false;
            for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent)
                if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }catch(Exception){return false;}
    }
    static void LoadOptions(){
        if(!File.Exists(SettingsPath))return;
        if(new FileInfo(SettingsPath).Length>65536)throw new InvalidDataException();
        options=Deserialize<DesktopOptions>(File.ReadAllBytes(SettingsPath));
        options.KeyMap=CurrentMap(options.KeyMap);
        excludes=ParseExclusions(options.Excludes);
        // Never probe a network path from a restored or edited configuration.
        if(!LocalUpdateSource(options.Directory,options.Publisher))options.Directory="";
        if(options.Idle<0||options.Idle>4)throw new InvalidDataException();
    }
    static readonly byte[] purpose=Encoding.UTF8.GetBytes("PuTTYWorkstation/settings/v1");
    static byte[] BackupBytes(){
        var snapshot=new Archive{Sites=db.All,Windows=File.Exists(db.LayoutPath)?Saved():null};
        return ProtectedData.Protect(Serialize(snapshot),purpose,DataProtectionScope.CurrentUser);
    }
    static Archive Recover(byte[] data){
        var saved=Deserialize<Archive>(ProtectedData.Unprotect(data,purpose,DataProtectionScope.CurrentUser));
        return CheckedArchive(saved);
    }
    static Archive CheckedArchive(Archive saved){
        if(saved.Sites==null||saved.Sites.Count>10000)throw new InvalidDataException();
        foreach(var site in saved.Sites)site.Check();
        if(saved.Windows!=null&&saved.Windows.Count!=0)Validate(saved.Windows);
        return saved;
    }
    void Backup(Window owner,bool restore){
        try{
            if(!restore){
                var save=new SaveFileDialog{Filter="PuTTY 工作台備份|*.pwb",FileName="PuTTY-"+DateTime.Now.ToString("yyyyMMdd")+".pwb"};
                if(save.ShowDialog(owner)!=true)return;
                Atomic(save.FileName,BackupBytes());MessageBox.Show(owner,"已加密並儲存站台與上次工作區。");return;
            }
            var open=new OpenFileDialog{Filter="PuTTY 工作台備份|*.pwb"};
            if(open.ShowDialog(owner)!=true)return;
            if(new FileInfo(open.FileName).Length>6291456)throw new InvalidDataException();
            var archive=Recover(File.ReadAllBytes(open.FileName));
            RestoreArchive(owner,archive);
        }catch(Exception e){MessageBox.Show(owner,"備份或還原失敗。\n"+e.Message);}
    }
    void RestoreArchive(Window owner,Archive archive){
            bool has=archive.Windows!=null&&archive.Windows.Count!=0;
            if(MessageBox.Show(owner,"以備份內的 "+archive.Sites.Count+" 個站台"+(has?"與工作區":"")+" 取代本機設定？目前的 SSH 連線會保留。",
                "確認還原",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var before=db.All;
            db.Replace(archive.Sites);
            try{if(has)Atomic(db.LayoutPath,Serialize(archive.Windows));}
            catch{db.Replace(before);throw;}
            foreach(var v in windows){v.editing=null;v.RefreshSites();v.ShowRestore();v.EditorMode();}
            MessageBox.Show(owner,"已還原。請重新選取站台並確認登入資訊。");
    }
    static string VerifyPackage(string path,string pin){
        if(!Regex.IsMatch(pin??"",@"\A[0-9A-Fa-f]{64}\z"))throw new InvalidDataException("請先設定發行憑證的 SHA-256 指紋。");
        string signature=path+".p7s";
        if(!File.Exists(signature)||new FileInfo(signature).Length>1048576||new FileInfo(path).Length>134217728)
            throw new InvalidDataException("缺少同名 .zip.p7s 簽章，或檔案超過更新包大小限制。");
        byte[] bytes=File.ReadAllBytes(path);
        var cms=new SignedCms(new ContentInfo(bytes),true);
        cms.Decode(File.ReadAllBytes(signature));
        if(cms.SignerInfos.Count!=1)throw new InvalidDataException();
        var signer=cms.SignerInfos[0];var certificate=signer.Certificate;
        if(certificate==null||signer.DigestAlgorithm.Value!="2.16.840.1.101.3.4.2.1")throw new InvalidDataException("請使用 SHA-256 簽章。");
        using(var sha=SHA256.Create()){
            if(!String.Equals(BitConverter.ToString(sha.ComputeHash(certificate.RawData)).Replace("-",""),pin,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("發行憑證指紋不符。");
        }
        cms.CheckSignature(false);
        using(var chain=new X509Chain()){
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.3"));
            if(!chain.Build(certificate))throw new InvalidDataException("程式碼簽章憑證不受信任。");
        }
        return StagePackage(bytes,null);
    }
    // The CLR cannot reflection-load the same mixed-mode image twice in
    // one AppDomain. Reuse only the metadata of byte-identical images.
    // ZIP signature, payload selection and target version are checked on
    // every request, including when a previous download was deferred.
    static readonly Dictionary<string,Version> inspectedImages=new Dictionary<string,Version>();
    static Version InspectImage(byte[] image){
        string id;
        using(var hash=SHA256.Create())id=Convert.ToBase64String(hash.ComputeHash(image));
        lock(inspectedImages){
            Version version;
            if(inspectedImages.TryGetValue(id,out version))return version;
            var binary=System.Reflection.Assembly.ReflectionOnlyLoad(image);
            version=binary.GetName().Version;
            using(var ui=binary.GetManifestResourceStream("Workstation.UI.dll")){
                if(binary.GetName().Name!="PuTTY-Workstation"||ui==null||ui.Length<1||ui.Length>16*1024*1024)
                    throw new InvalidDataException("缺少內建工作台。");
                using(var reader=new BinaryReader(ui)){
                    var desktop=System.Reflection.Assembly.ReflectionOnlyLoad(reader.ReadBytes((int)ui.Length)).GetName();
                    if(desktop.Name!="Workstation.UI"||desktop.Version!=version)
                        throw new InvalidDataException("工作台與核心版本不符。");
                }
            }
            inspectedImages.Add(id,version);
            return version;
        }
    }
    static string StagePackage(byte[] bytes,Version expected){
        var payload=new Dictionary<string,byte[]>();
        using(var zip=new ZipArchive(new MemoryStream(bytes),ZipArchiveMode.Read)){
            if(zip.Entries.Count(x=>x.FullName.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))!=1)
                throw new InvalidDataException("請使用單一執行檔的正式更新包。");
            foreach(string file in new[]{"PuTTY-Workstation.exe","LICENCE"}){
                var item=zip.Entries.Single(x=>x.FullName=="PuTTY-Workstation/"+file);
                if(item.Length<1||item.Length>67108864)throw new InvalidDataException();
                using(var stream=item.Open())using(var reader=new BinaryReader(stream)){
                    byte[] body=reader.ReadBytes((int)item.Length);
                    if(body.Length!=item.Length||stream.ReadByte()!=-1)throw new InvalidDataException();
                    payload.Add(file,body);
                }
            }
        }
        var version=InspectImage(payload["PuTTY-Workstation.exe"]);
        if(expected!=null&&version!=expected)throw new InvalidDataException("更新版本不符。");
        if(version<=System.Reflection.Assembly.GetExecutingAssembly().GetName().Version)return "目前已是相同或更新的版本。";
        string target=Path.Combine(HomePath,"Updates",version.ToString()+(expected==null?"":"-"+Guid.NewGuid().ToString("N")));
        if(File.Exists(PortableFlag))payload.Add("portable.flag",Encoding.ASCII.GetBytes("shared"));
        if(!Directory.Exists(LocalIO(target))){
            string stage=Path.Combine(Path.GetDirectoryName(target),".new-"+Guid.NewGuid().ToString("N"));
            stage=LocalIO(stage);
            Directory.CreateDirectory(stage);
            foreach(var part in payload)File.WriteAllBytes(LocalIO(Path.Combine(stage,part.Key)),part.Value);
            Directory.Move(stage,LocalIO(target));
        }else foreach(var part in payload)if(!File.ReadAllBytes(LocalIO(Path.Combine(target,part.Key))).SequenceEqual(part.Value))
            throw new InvalidDataException("已解壓縮的版本內容不同，已停止更新。");
        if(expected!=null)return target;
        return "已驗證並準備新版 "+version+"。請在工作結束後開啟\n"+target;
    }
    async void CheckUpdate(string path,string pin,Window owner){
        try{
            string result=await Task.Run(()=>VerifyPackage(path,pin));
            if(owner!=null&&owner.IsVisible)MessageBox.Show(owner,result);
            else if(!locked&&result.StartsWith("已驗證"))Notify("PuTTY Workstation",result);
        }catch(Exception e){if(owner!=null&&owner.IsVisible)MessageBox.Show(owner,"更新未通過驗證。\n"+e.Message);}
    }

    void SecurityTick(){
        if(locked||closing||!w.IsLoaded||windows.Count==0||windows[0]!=this)return;
        if(!checkedUpdate){
            checkedUpdate=true;
            if(LocalUpdateSource(options.Directory,options.Publisher)){
                string path=Path.Combine(options.Directory,"PuTTY-Workstation-update.zip");
                try{
                    if(File.Exists(path)&&File.Exists(path+".p7s")&&
                        ((File.GetAttributes(path)|File.GetAttributes(path+".p7s"))&FileAttributes.ReparsePoint)==0)
                        CheckUpdate(path,options.Publisher,null);
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        if(!options.Hello||options.Idle==0)return;
        var last=new LastInput{size=8};
        if(GetLastInputInfo(ref last)&&unchecked((uint)Environment.TickCount-last.when)>=60000u*new[]{0,5,10,15,30}[options.Idle])
            LockAll(this);
    }
    static void LockAll(Workspace owner){
        if(locked)return;
        if(!options.Hello){owner.Warn("請先在「工作台設定」驗證並開啟 Windows Hello。");return;}
        locked=true;
        foreach(var v in windows){v.CancelConfig();if(v.popup!=null)v.popup.IsOpen=false;}
        var hidden=Application.Current.Windows.Cast<Window>().Where(win=>win.IsVisible).ToArray();
        foreach(var win in hidden){
            if(win.Content is UIElement)((UIElement)win.Content).Visibility=Visibility.Hidden;
        }
        var d=owner.Sheet("PuTTY Workstation",440,288);d.ShowInTaskbar=true;d.ShowActivated=true;
        var root=Body(d);var page=Page("工作台已鎖定","終端仍保持連線。使用 Windows Hello 確認身分即可返回。");
        root.Children.Add(page);var status=Info("");bool exit=false,checking=false;
        var unlock=Link("Windows Hello 解鎖",async delegate{
            if(checking)return;
            checking=true;
            if(await Consent.Confirm(d)){locked=false;d.Close();}
            else status.Text="驗證未完成。請重試，或結束所有連線。";
            checking=false;
        },true);
        page.Children.Add(unlock);
        page.Children.Add(Link("結束工作台",delegate{
            if(checking||MessageBox.Show(d,"結束所有連線並關閉工作台？","PuTTY Workstation",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            exit=true;d.Close();
        }));
        page.Children.Add(status);
        d.Closing+=delegate(object o,System.ComponentModel.CancelEventArgs e){if(locked&&!exit)e.Cancel=true;};
        d.ShowDialog();
        if(locked){
            foreach(var v in windows)foreach(var t in v.tabs.ToArray())if(!t.Engine.HasExited)t.Engine.Kill();
            Environment.Exit(0);return;
        }
        foreach(var win in hidden)if(win.Content is UIElement)((UIElement)win.Content).Visibility=Visibility.Visible;
        foreach(var v in windows){v.UpdateBar();v.ShowFiles();}
    }
    void Preferences(){
        var d=Sheet("工作台設定",700,500);var root=Body(d);var foot=Footer(root);
        var safety=Page("鎖定工作台","適用本次程式的所有工作台視窗。傳統 PuTTY 獨立視窗不受影響。");
        safety.Children.Add(Link("全域快捷鍵…",()=>Customize(d,null,false)));
        var hello=Flag(safety,"使用 Windows Hello 解鎖",options.Hello);
        var idle=Choice(safety,"Windows 閒置後鎖定",new[]{"手動鎖定","5 分鐘","10 分鐘","15 分鐘","30 分鐘"},options.Idle);
        safety.Children.Add(Info("儲存時先驗證裝置是否可用。若要保護整台電腦，請使用 Win + L。這項功能不會加密正在使用的本機設定。"));
        var archive=Page("備份與還原","使用 Windows DPAPI 加密站台、偏好和上次儲存的工作區。需在原 Windows 帳戶和電腦還原。");
        var resume=Flag(archive,"啟動時詢問是否還原上次工作區",options.Resume);
        archive.Children.Add(Link("加密備份…",()=>Backup(d,false)));
        archive.Children.Add(Link("從備份還原…",()=>Backup(d,true)));
        archive.Children.Add(Info("備份含常用指令及 PPK 路徑，請勿在指令內儲存密碼。私鑰檔、Windows Hello、更新信任及登錄資料不隨備份搬移。"));
        var moving=Page("可攜設定","啟用後，下次啟動會使用程式旁的 Data 目錄。舊設定留在原處，請自行匯出並在新位置還原。PuTTY 主機金鑰仍由 Windows 帳戶記錄。");
        moving.Children.Add(Info("Data 內的站台不是加密備份。請使用受保護的磁碟，避免在指令欄填入密碼。"));
        bool wasPortable=File.Exists(PortableFlag);
        var portable=Flag(moving,"使用可攜模式",wasPortable);
        moving.Children.Add(Link("匯出跨電腦加密備份…",()=>PortableArchive(d,false)));
        moving.Children.Add(Link("還原跨電腦加密備份…",()=>PortableArchive(d,true)));
        var updates=Page("更新驗證","手動向 GitHub 查詢正式版，下載前詢問，核對專案簽章與 SHA-256。保留舊版。");
        updates.Children.Add(Link("檢查線上更新…",()=>Online(d)));
        updates.Children.Add(Info("以下為選用的本機 CMS 更新來源。"));
        var pin=Input(updates,"發行憑證 SHA-256 指紋",options.Publisher,95);
        var dir=Input(updates,"啟動時自動驗證並解壓的本機資料夾  ·  留空停用",options.Directory,500);
        updates.Children.Add(Info("自動檢查 PuTTY-Workstation-update.zip 與同名 .zip.p7s。需自行提供憑證。"));
        updates.Children.Add(Link("手動驗證更新包…",delegate{
            var file=new OpenFileDialog{Filter="有簽章的更新包|*.zip"};
            if(file.ShowDialog(d)==true)CheckUpdate(file.FileName,pin.Text.Replace(" ",""),d);
        }));
        Pages(root,new[]{"安全性","備份與還原","跨電腦","更新驗證"},safety,archive,moving,updates);
        foot.Children.Add(Link("取消",()=>d.Close()));
        var save=Link("儲存",delegate{},true);
        save.Click+=async delegate{
            save.IsEnabled=false;
            try{
                var choices=new DesktopOptions{Excludes=options.Excludes,KeyMap=options.KeyMap,Hello=hello.IsChecked==true,Idle=idle.SelectedIndex,Resume=resume.IsChecked==true,
                    Publisher=pin.Text.Replace(" ",""),Directory=dir.Text.Trim()};
                if(!choices.Hello&&choices.Idle>0)throw new IOException("自動鎖定需要先啟用 Windows Hello。");
                if(choices.Publisher!=""&&!Regex.IsMatch(choices.Publisher,@"\A[A-Fa-f0-9]{64}\z"))
                    throw new IOException("發行憑證指紋格式不符。");
                if(choices.Directory!=""&&!LocalUpdateSource(choices.Directory,choices.Publisher))
                    throw new IOException("請指定存在的本機資料夾及憑證指紋。");
                if((choices.Hello||options.Hello)&&!await Consent.Confirm(d))throw new IOException("Windows Hello 無法使用或未完成驗證，原設定未變更。");
                if(!d.IsVisible)return;
                Atomic(SettingsPath,Serialize(choices));options=choices;
                if(wasPortable!=(portable.IsChecked==true)){
                    if(wasPortable){
                        if(new FileInfo(PortableFlag).Length>6)throw new IOException("既有標記非空，請確認 portable.flag。");
                        File.Delete(PortableFlag);
                    }else using(File.Open(PortableFlag,FileMode.CreateNew,FileAccess.Write)){}
                    MessageBox.Show(d,"設定位置將於下次啟動切換。");
                }
                d.Close();
            }catch(Exception e){if(d.IsVisible)MessageBox.Show(d,e.Message);}
            finally{save.IsEnabled=true;}
        };
        foot.Children.Add(save);d.ShowDialog();
    }
 }
}
