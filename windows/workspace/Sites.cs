using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Serialization;

namespace Workstation {
 public class Site {
    public string Name, Host, User;
    public string Group="", KeyFile="", ImageDir="/tmp", Snippets="";
    public bool RestorePorts;
    public string RemoteKeys="",Via="",KeyMap="";
    public bool Follow,Hover;
    public bool PassSpace,SelectionMenu,PassStudio;
    public string Bookmarks="";
    public bool Favorite, Production, Agent=true, Retry, Preview, Notify, CtrlFind, LegacyArrows;
    public int Accent, Font, TextSize=12, Theme, Opacity=100, Expire;
    [XmlIgnore] public string Attach;
    [XmlIgnore] internal string RouteId="";
    internal string LoginId {get{return Endpoint+RouteId;}}
    public int Port = 22, Paste = 1, Launch;
    public string Endpoint { get { return (String.IsNullOrEmpty(User) ? "" : User+"@") +
        (Host.Contains(":") ? "["+Host+"]" : Host) + ":" + Port; } }
    public Site Copy() { return (Site)MemberwiseClone(); }
    public void Check() {
        CheckExtras();
        IPAddress addr;
        if (String.IsNullOrEmpty(Host) || Host.Length>253 ||
            !Regex.IsMatch(Host,@"\A[A-Za-z0-9_:][A-Za-z0-9_\-.:]*\z") ||
            (Host.Contains(":") ? !IPAddress.TryParse(Host,out addr) :
             Host.TrimEnd('.').Split('.').Any(x=>x.Length<1 || x.Length>63 || x.StartsWith("-") || x.EndsWith("-"))))
            throw new ArgumentException("請填寫有效主機名稱或 IP 位址，帳號與連接埠請分開填寫。");
        if (Port<1 || Port>65535) throw new ArgumentException("連接埠範圍為 1 到 65535。");
        if (User==null || !Regex.IsMatch(User,@"\A[A-Za-z0-9_.-]{0,96}\z"))
            throw new ArgumentException("帳號可使用英文字母、數字、點、底線與連字號，也可以留空。");
        if (String.IsNullOrWhiteSpace(Name) || Name.Length>64 || Regex.IsMatch(Name,@"[\p{Cc}\p{Cf}]"))
            throw new ArgumentException("請使用 1 到 64 個可見字元作為站台名稱。");
        if(Paste<0 || Paste>2 || Launch<0 || Launch>7)
            throw new ArgumentException("請選擇登入和貼圖設定。");
    }
    public void CheckExtras(){
        if(Via==null||Via.Length>64||Regex.IsMatch(Via,@"[\p{Cc}\p{Cf}]"))throw new InvalidDataException();
        Workspace.NativeKeys(this);
        if(RemoteKeys==null||RemoteKeys.Length>30||Regex.IsMatch(RemoteKeys,@"[^TNDWBFPJAGE123456#]"))
            throw new ArgumentException("快捷鍵設定無效。");
        if(Group==null||Group.Length>48||Regex.IsMatch(Group,@"[\p{Cc}\p{Cf}]")||
           Accent<0||Accent>5||Font<0||Font>3||TextSize<8||TextSize>32||
           Theme<0||Theme>3||Opacity<70||Opacity>100||Expire<0||Expire>3)
            throw new ArgumentException("請檢查群組名稱及外觀設定。");
        if(KeyFile==null||KeyFile.Length>1000||(KeyFile!=""&&
           (!Regex.IsMatch(KeyFile,@"\A[A-Za-z]:\\[^\p{Cc}:\x22]+\.ppk\z",RegexOptions.IgnoreCase))))
            throw new ArgumentException("請選擇本機的 .ppk 私鑰。");
        if(ImageDir==null||ImageDir.Length>220||!Regex.IsMatch(ImageDir,@"\A(?:/[a-zA-Z0-9._-]+)+\z")||
           ImageDir.Split('/').Any(p=>p=="."||p==".."))
            throw new ArgumentException("圖片目錄請使用絕對路徑，如 /tmp 或 /home/me/images，僅接受英文、數字、點、底線及連字號。");
        if(Bookmarks==null||Bookmarks.Length>4096||Bookmarks.Split('\n').Length>12||
           Bookmarks.Split('\n').Any(path=>path!=""&&(!FilePick.Absolute(path)||Regex.IsMatch(path,@"[\p{Cc}\p{Cf}]"))))
            throw new ArgumentException("目錄書籤最多 12 行，每行使用絕對路徑。");
        if(Snippets==null||Snippets.Length>12000||Snippets.Split('\n').Length>6||
           Snippets.Split('\n').Any(line=>line.Length>1800||Regex.IsMatch(line.TrimEnd('\r'),@"[\p{Cc}\p{Cf}]")))
            throw new ArgumentException("最多 6 行常用指令，每行限 1800 個一般字元。");
        if(Attach!=null&&!Regex.IsMatch(Attach,@"\A[0-9]{1,10}\z")&&!ValidTarget(Attach))throw new InvalidDataException();
    }
    internal static bool ValidTarget(string key){
        return Regex.IsMatch(key,@"\A[0-9]{1,10}\.[0-9]{1,12}(?:\.[0-9]{1,10}\.[0-9]{1,10})?\z");
    }
    internal string TmuxName {
        get{return Launch==1?"workstation":Launch==4?"herdr":Launch==5?"codex":Launch==7?"claude":null;}
    }
    internal bool AttachedTo(string key,string name){
        return !String.IsNullOrEmpty(Attach)?Attach==key||Attach.StartsWith(key+".",StringComparison.Ordinal):
            TmuxName!=null&&TmuxName==name;
    }
    public string Arguments() {
        Check();
        // A fixed positional grammar, no interpolation into a shell. Names never become arguments.
        return String.Format(CultureInfo.InvariantCulture,"-ws {0} {1} \"{2}\" {3} {4}",Host,Port,User,Paste,Launch);
    }
 }
 internal class Catalog {
    readonly string path;
    internal string LayoutPath {get{return Path.Combine(Path.GetDirectoryName(path),"workspace.xml");}}
    readonly XmlSerializer xml=new XmlSerializer(typeof(List<Site>));
    public List<Site> All=new List<Site>();
    byte[] original;
    public Catalog(string dir) {path=Path.Combine(dir,"sites.xml");}
    public void Load() {
        if(!File.Exists(path))return;
        if(new FileInfo(path).Length>2097152) throw new InvalidDataException();
        var data=File.ReadAllBytes(path);
        var secure=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2097152};
        using(var reader=XmlReader.Create(new MemoryStream(data),secure)) {
            var list=(List<Site>)xml.Deserialize(reader);
            foreach(var item in list)item.Check();
            if(list.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=list.Count)
                throw new InvalidDataException();
            All=list;original=data;
        }
    }
    public void Update(Site old,Site item) {
        if(old!=null&&!All.Contains(old))
            throw new InvalidOperationException("此站台已變更，請從清單重新選取。");
        var next=new List<Site>(All);
        if(old!=null)next.Remove(old);
        if(item!=null) {
            item.Check();
            if(next.Any(x=>String.Equals(x.Name,item.Name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("已有同名站台。請使用不同名稱，或先選取要編輯的站台。");
            next.Add(item);
        }
        Replace(next);
    }
    internal void Replace(List<Site> next){
        foreach(var s in next){s.Check();Workspace.Route(s,next);}
        if(next.Select(s=>s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=next.Count)throw new InvalidDataException();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using(var gate=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)) {
            if(File.Exists(path)!=(original!=null)||(original!=null&&!File.ReadAllBytes(path).SequenceEqual(original)))
                throw new InvalidOperationException("其他視窗已更新站台，請重開工作台再編輯。");
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                byte[] bytes;
                using(var ms=new MemoryStream()){xml.Serialize(ms,next);bytes=ms.ToArray();}
                if(bytes.Length>2097152)throw new InvalidDataException();
                File.WriteAllBytes(tmp,bytes);
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                All=next;original=bytes;
            } finally { if(File.Exists(tmp))File.Delete(tmp); }
        }
    }
 }
}
