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
 [System.Runtime.Serialization.DataContract] internal class OnlineTag {
    [System.Runtime.Serialization.DataMember] public string tag_name {get;set;}
    [System.Runtime.Serialization.DataMember] public bool draft {get;set;}
    [System.Runtime.Serialization.DataMember] public bool prerelease {get;set;}
 }
 internal partial class Workspace {

    const string ReleasePublic="<RSAKeyValue><Modulus>0pHSpaO+NczHJErBUyB35aOWZVFeLMUB+AN0nIBiu+MEmozxU+DzonciNG/9T6e0RSO+RD/e46yPFS8cEq+/R8ssbvFnSG6rtexRG+lLEFzjdBMBO+Vu+vFwmfyKh5+t0SoFdw9rSOYf06iInhu4VyMWtyqO2yHOcq68nlZjNSSZ/YVLX4U5OewPeILgaRGn2vfLky2IYhNv1hMJAremh+/TAdNaBPiAFQ7LYj9BM22/iRY9vg1/4tcwh/y9/XXz3nJR6EU/b50C26iQ+r0T7pfDoJqMbvpVUtc90yMELQYZusfAljjfmxY0YOGt1VCzEWVAiW8h4krapfh3YT1obsCXy0cS1FbqzvpWIAnudgW4aEztONkwySeUi/FyfY/u2xvim1EXdQAcFsAz2YKkRnckuJu3yjt37M8A6c6PNP9wb+RxdYwIl9cMBnKh78yCYXflsvfk8ExVbERypM3fllqIvNPrGVVUbMAIZ7w+XFDBmfcGNPNG4XgTJ0OG8toZ</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    const string Project="koviankevin/PuTTY-Workstation";
    static readonly string InstallDir=AppDomain.CurrentDomain.BaseDirectory;
    static string PortableFlag {get{return Path.Combine(InstallDir,"portable.flag");}}
    static string DataRoot(){
        if(File.Exists(PortableFlag)){
            var here=new DirectoryInfo(InstallDir);
            if(here.Parent!=null&&here.Parent.Name=="Updates"&&here.Parent.Parent!=null&&
                here.Parent.Parent.Name=="Data"&&new FileInfo(PortableFlag).Length==6&&File.ReadAllText(PortableFlag)=="shared")
                return here.Parent.Parent.FullName;
            return Path.Combine(InstallDir,"Data");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PuTTYWorkstation");
    }
    static bool ValidRelease(byte[] zip,byte[] sig){
        if(sig==null||sig.Length!=384||zip==null||zip.Length==0)return false;
        using(var rsa=new RSACng()){
            rsa.FromXmlString(ReleasePublic);
            return rsa.VerifyData(zip,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        }
    }
    static byte[] DownloadAsset(string address,int limit){
        // The legacy compiler targets CLR 4.0. Use TLS 1.2 for this client.
        System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
        var request=(System.Net.HttpWebRequest)System.Net.WebRequest.Create(address);
        request.UserAgent="PuTTY-Workstation";request.Timeout=30000;request.ReadWriteTimeout=30000;
        request.MaximumAutomaticRedirections=4;
        using(var response=request.GetResponse()){
            if(response.ResponseUri.Scheme!="https"||response.ContentLength>limit)throw new InvalidDataException();
            using(var src=response.GetResponseStream())using(var result=new MemoryStream()){
                byte[] buf=new byte[65536];int n;
                while((n=src.Read(buf,0,buf.Length))>0){
                    if(result.Length+n>limit)throw new InvalidDataException();
                    result.Write(buf,0,n);
                }
                return result.ToArray();
            }
        }
    }
    static Version Latest(){
        var json=DownloadAsset("https://api.github.com/repos/"+Project+"/releases/latest",1048576);
        var entry=ReadReport<OnlineTag>(json);
        if(entry==null||entry.draft||entry.prerelease||!Regex.IsMatch(entry.tag_name??"",@"\Av[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z"))
            throw new IOException("未取得有效正式版。");
        return new Version(entry.tag_name.Substring(1)+".0");
    }
    static string FetchSigned(Version version){
        string tag=version.ToString(3);
        string prefix="https://github.com/"+Project+"/releases/download/v"+tag+"/";
        string file="PuTTY-Workstation-"+tag+"-win64.zip";
        byte[] sig=DownloadAsset(prefix+file+".sig",384);
        var manifest=Encoding.ASCII.GetString(DownloadAsset(prefix+"SHA256SUMS.txt",4096)).Trim();
        byte[] zip=DownloadAsset(prefix+file,134217728);
        using(var hash=SHA256.Create()){
            if(manifest!=BitConverter.ToString(hash.ComputeHash(zip)).Replace("-","").ToLowerInvariant()+"  "+file||!ValidRelease(zip,sig))
                throw new InvalidDataException("更新包簽章或 SHA-256 不符。");
        }
        return StagePackage(zip,version);
    }
    static bool checking;
    async void Online(Window owner){
        if(checking)return;checking=true;
        try{
            var latest=await Task.Run(()=>Latest());
            if(locked||!owner.IsVisible)return;
            if(latest<=typeof(Workspace).Assembly.GetName().Version){MessageBox.Show(owner,"目前已是最新版本。");return;}
            if(!Confirm(owner,"GitHub 正式版","下載並驗證 "+latest.ToString(3)+"？將保留目前版本與連線。"))return;
            string path=await Task.Run(()=>FetchSigned(latest));
            if(locked||!owner.IsVisible)return;
            if(windows.Any(x=>x.tabs.Count>0)||!Confirm(owner,"更新已驗證","現在結束工作台並啟動新版？\n"+path)){
                MessageBox.Show(owner,"新版已就緒。結束連線後可開啟\n"+path);return;
            }
            if(locked||!owner.IsVisible||windows.Any(x=>x.tabs.Count>0))return;
            using(var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(path,"PuTTY-Workstation.exe")){
                WorkingDirectory=path,UseShellExecute=false})){}
            Application.Current.Shutdown();
        }catch(Exception e){if(!locked&&owner.IsVisible)MessageBox.Show(owner,"無法完成更新。\n"+e.Message);}
        finally{checking=false;}
    }
    static byte[] PortableCrypt(byte[] input,string secret,bool encrypt){
        // PWB2 | random salt | random IV | AES-CBC | HMAC-SHA256 over all previous bytes.
        var magic=Encoding.ASCII.GetBytes("PWB2");
        if(secret==null||secret.Length<12||secret.Length>256||input.Length>6291456||
            !encrypt&&(input.Length<84||(input.Length-68)%16!=0||!input.Take(4).SequenceEqual(magic)))throw new InvalidDataException();
        var salt=new byte[16];var iv=new byte[16];
        if(encrypt){using(var random=RandomNumberGenerator.Create()){random.GetBytes(salt);random.GetBytes(iv);}}
        else{Buffer.BlockCopy(input,4,salt,0,16);Buffer.BlockCopy(input,20,iv,0,16);}
        using(var derive=new Rfc2898DeriveBytes(secret,salt,600000,HashAlgorithmName.SHA256))
        using(var aes=Aes.Create()){
            byte[] enc=derive.GetBytes(32),auth=derive.GetBytes(32);
            try{
                using(var mac=new HMACSHA256(auth)){
                    aes.Mode=CipherMode.CBC;aes.Padding=PaddingMode.PKCS7;
                    if(encrypt){
                        using(var transform=aes.CreateEncryptor(enc,iv)){
                            var body=magic.Concat(salt).Concat(iv).Concat(transform.TransformFinalBlock(input,0,input.Length)).ToArray();
                            return body.Concat(mac.ComputeHash(body)).ToArray();
                        }
                    }
                    int length=input.Length-32;byte[] expected=mac.ComputeHash(input,0,length);int mismatch=0;
                    for(int i=0;i<32;i++)mismatch|=expected[i]^input[length+i];
                    if(mismatch!=0)throw new InvalidDataException("密碼錯誤或備份已變更。");
                    using(var transform=aes.CreateDecryptor(enc,iv))return transform.TransformFinalBlock(input,36,length-36);
                }
            }finally{Array.Clear(enc,0,32);Array.Clear(auth,0,32);}
        }
    }
    void PortableArchive(Window owner,bool restore){
        var d=Sheet("跨電腦加密備份",560,405);d.Owner=owner;var root=Body(d);var foot=Footer(root);
        var page=Page("跨電腦加密備份","只包含站台與上次儲存的工作區，含常用指令、PPK 路徑，不含私鑰。請保管至少 12 字元的密碼。");
        var pass=new PasswordBox{MaxLength=256,Padding=new Thickness(7)};
        var confirm=new PasswordBox{MaxLength=256,Padding=new Thickness(7)};
        page.Children.Add(Info("備份密碼"));page.Children.Add(pass);
        if(!restore){page.Children.Add(Info("再次輸入"));page.Children.Add(confirm);}
        var note=Info("");page.Children.Add(note);root.Children.Add(page);
        var go=Link(restore?"選擇備份…":"匯出…",delegate{},true);foot.Children.Add(go);
        go.Click+=async delegate{
            string secret=pass.Password;
            if(secret.Length<12||!restore&&secret!=confirm.Password){note.Text="請確認長度及兩次密碼一致。";return;}
            go.IsEnabled=false;
            try{
                Microsoft.Win32.FileDialog dialog=restore?(Microsoft.Win32.FileDialog)new Microsoft.Win32.OpenFileDialog():
                    new Microsoft.Win32.SaveFileDialog{FileName="PuTTY-Portable.pwb2"};
                dialog.Filter="跨電腦加密備份|*.pwb2";
                if(dialog.ShowDialog(d)!=true)return;
                pass.Clear();confirm.Clear();note.Text="正在處理密碼…";
                string path=dialog.FileName;
                if(restore&&new FileInfo(path).Length>6291456)throw new InvalidDataException();
                var bytes=restore?File.ReadAllBytes(path):Serialize(new Archive{Sites=db.All,Windows=File.Exists(db.LayoutPath)?Saved():null});
                byte[] result=await Task.Run(()=>PortableCrypt(bytes,secret,!restore));
                if(!d.IsVisible||locked)return;
                if(restore)RestoreArchive(d,CheckedArchive(Deserialize<Archive>(result)));
                else{Atomic(path,result);MessageBox.Show(d,"已建立跨電腦加密備份。");}
                d.Close();
            }catch(Exception ex){note.Text=ex.Message;}finally{go.IsEnabled=true;}
        };
        d.ShowDialog();
    }
 }
}
