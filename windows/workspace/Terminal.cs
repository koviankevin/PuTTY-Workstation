using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Diagnostics;
using System.IO;
namespace Workstation {
 internal class Terminal : HwndHost {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex,string cls,string title,int style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr h,IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int n);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h,int n,int v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr order,int x,int y,int w,int height,int flags);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int how);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder sb,int count);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr state);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] internal static extern IntPtr GetLastActivePopup(IntPtr h);
    [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int value,int bytes);
    delegate bool EnumProc(IntPtr h,IntPtr p);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int l,t,r,b;}
    public IntPtr Container;
    internal Session Active;
    protected override HandleRef BuildWindowCore(HandleRef parent) {
        Container=CreateWindowEx(0,"Static","",0x56000000,0,0,4,4,parent.Handle,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(Container==IntPtr.Zero)throw new InvalidOperationException("無法建立終端畫面。");
        return new HandleRef(this,Container);
    }
    protected override void DestroyWindowCore(HandleRef h){DestroyWindow(h.Handle);Container=IntPtr.Zero;}
    protected override IntPtr WndProc(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled) {
        if(msg==5)Fit();
        if(msg==7)Refocus();
        return base.WndProc(h,msg,w,l,ref handled);
    }
    public static bool Owns(Session t) {
        int pid;
        return t!=null && t.Handle!=IntPtr.Zero && !t.Engine.HasExited &&
            GetWindowThreadProcessId(t.Handle,out pid)!=0 && pid==t.Engine.Id;
    }
    public static bool Blocked(Session t) {
        if(!Owns(t))return false;
        IntPtr popup=GetLastActivePopup(t.Handle);
        return !IsWindowEnabled(t.Handle) || (popup!=IntPtr.Zero && popup!=t.Handle);
    }
    internal static bool Control(Session t,int op,int value){
        return Owns(t)&&PostMessage(t.Handle,0x8017,new IntPtr(op),new IntPtr(value));
    }
    public static void Close(Session t) {if(Owns(t))PostMessage(t.Handle,16,IntPtr.Zero,IntPtr.Zero);}
    public static void Hide(Session t) {if(Owns(t))ShowWindowAsync(t.Handle,0);}
    public static IntPtr Find(Process p) {
        IntPtr found=IntPtr.Zero;
        if(p.HasExited)return found;
        EnumWindows(delegate(IntPtr h,IntPtr param) {
            int id;
            if(GetWindowThreadProcessId(h,out id)!=0 && id==p.Id) {
                var title=new StringBuilder(64);
                GetClassName(h,title,64);
                if(title.ToString()=="PuTTY"){found=h;return false;}
            }
            return true;
        },IntPtr.Zero);
        return found;
    }
    public bool Dock(Session t,bool focus=true) {
        if(Container==IntPtr.Zero || !Owns(t))return false;
        if(GetParent(t.Handle)!=Container) {
            int style=GetWindowLong(t.Handle,-16);
            SetWindowLong(t.Handle,-16,(style & ~unchecked((int)0x80CF0000))|0x40000000);
            SetWindowLong(t.Handle,-20,GetWindowLong(t.Handle,-20)&~0x40300);
            SetParent(t.Handle,Container);
            if(GetParent(t.Handle)!=Container)return false;
        }
        if(t==Active) {
            Fit();ShowWindowAsync(t.Handle,focus?5:4);if(focus)Refocus();
        } else Hide(t);
        return true;
    }
    public void Fit() {
        Rect r;
        if(Owns(Active)&&Container!=IntPtr.Zero&&GetParent(Active.Handle)==Container &&
           GetClientRect(Container,out r)&&r.r>1&&r.b>1)
            SetWindowPos(Active.Handle,IntPtr.Zero,0,0,r.r,r.b,0x4034);
    }
    public void Refocus() {
        if(Owns(Active))PostMessage(Active.Handle,0x8013,IntPtr.Zero,IntPtr.Zero);
    }
    public static Process Start(Site s,bool edit=false,string create=null) {
        // Use the actual process image, even when the user renamed or moved
        // the download before launching it. Never search for a sibling core.
        using(var current=Process.GetCurrentProcess()){
            string path=current.MainModule.FileName;
            string args=s==null?"--ws-config":s.Linked?(edit?"--ws-config":"--ws-profile"):
                edit||create!=null?(edit?"--ws-edit ":"--ws-save ")+s.Arguments().Substring(4):s.Arguments();
            var info=new ProcessStartInfo(path,args);
            info.EnvironmentVariables["PW_EMBEDDED"]="1";
            info.EnvironmentVariables.Remove("PW_RETURN");
            info.EnvironmentVariables.Remove("PW_REMEMBER");
            info.WorkingDirectory=Path.GetDirectoryName(path);
            info.UseShellExecute=false;
            info.RedirectStandardInput=info.RedirectStandardOutput=true;
            foreach(var name in new[]{"PROFILE","ENDPOINT","PASTE_MAX","AGENT","KEY","SIZE","FONT","THEME","GAP","CUSTOM_F12","RETRY","FIND","PREVIEW","LEGACY_ARROWS","PASS_SPACE","PASS_STUDIO","SELECT","KEYS","MAP","HOVER","HIGHLIGHT","MARKS"})
                info.EnvironmentVariables.Remove("PW_"+name);
            if(s!=null){
                var env=info.EnvironmentVariables;
                s.Check();
                Workspace.PrepareRoute(s,env);
                if(create!=null)env["PW_PROFILE"]=create;
                if(s.Linked){
                    env["PW_PROFILE"]=s.Profile;
                    env["PW_ENDPOINT"]=s.Host+"|"+s.Port+"|"+s.User;
                    env["PW_PASTE_MAX"]=s.Paste.ToString();
                }
                env["PW_AGENT"]=s.Agent?"1":"0";
                if(s.Highlight){env["PW_HIGHLIGHT"]="1";env["PW_MARKS"]=s.HighlightWords;}
                if(s.KeyFile!=""){
                    if(!File.Exists(s.KeyFile))throw new FileNotFoundException("找不到站台指定的 PPK 私鑰。");
                    env["PW_KEY"]=s.KeyFile;
                }
                env["PW_SIZE"]=s.TextSize.ToString();env["PW_FONT"]=s.Font.ToString();env["PW_THEME"]=s.Theme.ToString();
                if(s.RemoteKeys!="")env["PW_KEYS"]=s.RemoteKeys;
                env["PW_GAP"]=s.LineGap.ToString();
                if(Workspace.CustomF12(s))env["PW_CUSTOM_F12"]="1";
                if(s.Retry)env["PW_RETRY"]="1";
                if(!edit&&create==null&&(s.RememberLocation||s.TmuxSession!="")){
                    env["PW_REMEMBER"]="1";
                    string point=Workspace.StartPoint(s);
                    if(point!="")env["PW_RETURN"]=point;
                }
                if(s.SelectionMenu)env["PW_SELECT"]="1";
                if(s.PassStudio)env["PW_PASS_STUDIO"]="1";
                if(s.PassSpace)env["PW_PASS_SPACE"]="1";
                if(s.CtrlFind)env["PW_FIND"]="1";
                if(s.LegacyArrows)env["PW_LEGACY_ARROWS"]="1";
            }
            return Process.Start(info);
        }
    }
 }
 internal class Session {
    public Site Target;
    internal Session Replaces;
    internal bool Replaced;
    internal int DirectoryRevision;
    internal System.Threading.Tasks.TaskCompletionSource<bool> HoverRead;
    internal int HoverRevision;
    internal readonly Workspace.PaneSelection Picks=new Workspace.PaneSelection();
    public readonly FileState Files=new FileState();
    public readonly System.Collections.Generic.List<Tunnel> Tunnels=new System.Collections.Generic.List<Tunnel>();
    public readonly System.Collections.Generic.List<string> Log=new System.Collections.Generic.List<string>();
    public readonly System.Collections.Generic.Dictionary<string,DateTime> Temporary=new System.Collections.Generic.Dictionary<string,DateTime>();
    public DateTime LastAlert=DateTime.MinValue;
    public bool Retrying,NotifyOnce,RemotePriority,LocalMouse;
    internal readonly Workspace.DirectoryTrail Trail=new Workspace.DirectoryTrail();
    internal Workspace.BuildRule BuildAlert;
    internal BuildStamp PendingBuild;
    internal Workspace.ArtifactMonitor Artifacts;
    internal bool RetryPaused,ApplyModes;
    internal string LastPoint="";
    internal DateTime NextPoint;
    internal System.Threading.Tasks.Task ReadingPoint;
    internal bool PictureTrusted;
    internal string Cwd,OfferDirectory;
    internal DateTime CheckDirectory;
    internal DateTime NextContext;
    internal bool Recording;
    internal readonly List<CommandEntry> Blocks=new List<CommandEntry>();
    internal SessionPlan PendingPlan,RecoveryPlan;
    internal bool DetectPorts;
    internal DateTime NextScan,NextReady;
    internal readonly HashSet<int> SeenPorts=new HashSet<int>();
    public int Epoch;
    public Process Engine;
    public IntPtr Handle;
    public bool Docked;
    public DateTime Started=DateTime.UtcNow;
    public Session(Site s){
        if(s.NativeConfig)throw new InvalidOperationException("請從完整 PuTTY 設定開啟這條連線。");
        Target=s.Copy();LastPoint=Workspace.StartPoint(Target);Engine=Terminal.Start(Target);
        Target.ReturnPoint="";
    }
    public Session(Site s,Process configured){Target=s;Engine=configured;}
 }
}
