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

    internal static Site[] Route(Site target,IEnumerable<Site> all){
        var result=new List<Site>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){target.Name};
        while(!String.IsNullOrEmpty(target.Via)){
            var next=all.SingleOrDefault(x=>String.Equals(x.Name,target.Via,StringComparison.OrdinalIgnoreCase));
            if(next==null)throw new IOException("找不到跳板站台 "+target.Via+"，請先調整相依站台。");
            if(next.Linked)throw new IOException("跳板請選擇本機站台。原生 PuTTY 站台請在完整設定中指定代理。");
            if(!seen.Add(next.Name)||result.Count==4)throw new IOException("跳板路徑循環或超過四層。");
            result.Add(next);target=next;
        }
        return result.ToArray();
    }
    internal static void PrepareRoute(Site site,System.Collections.Specialized.StringDictionary env){
        for(int i=1;i<=4;i++){env.Remove("PW_HOP"+i);env.Remove("PW_HOPKEY"+i);}
        int n=0;
        var route=Route(site,db.All);
        site.RouteId=String.Concat(route.Select(x=>"|"+x.Endpoint));
        foreach(var hop in route){
            hop.Check();n++;
            env["PW_HOP"+n]=hop.Host+"|"+hop.Port+"|"+hop.User+"|"+(hop.Agent?"1":"0");
            if(hop.KeyFile!=""){
                if(!File.Exists(hop.KeyFile))throw new IOException("找不到跳板 "+hop.Name+" 的 PPK。");
                env["PW_HOPKEY"+n]=hop.KeyFile;
            }
        }
        if(site.Hover)env["PW_HOVER"]="1";
        if(String.IsNullOrEmpty(site.KeyMap))site.KeyMap=options.KeyMap;
        env["PW_MAP"]=NativeKeys(site);
    }
    static Dictionary<int,int> Chords(string spec){
        var result=new Dictionary<int,int>();
        foreach(string label in Keys17.Where(x=>x[0]!='#'))result.Add(label[0],768+label[0]);
        result[1]=521;result[2]=777;
        if(!String.IsNullOrEmpty(spec)){
            if(spec.Length>300)throw new InvalidDataException();
            foreach(string item in spec.Split(';')){
                int cmd,chord;
                var parts=item.Split('=');
                // Ignore retired actions in previously saved key maps.
                if(parts.Length==2&&(parts[0]=="65"||parts[0]=="71"))continue;
                if(parts.Length!=2||!Int32.TryParse(parts[0],out cmd)||!result.ContainsKey(cmd)||
                    !Int32.TryParse(parts[1],out chord)||!LegalKey(chord))throw new IOException("按鍵設定無效。");
                result[cmd]=chord;
            }
        }
        if(result.Values.Distinct().Count()!=result.Count)throw new IOException("快捷鍵重複，請重新指定。");
        return result;
    }
    internal static string CurrentMap(string map){
        Chords(map);
        return String.Join(";",(map??"").Split(';').Where(p=>!p.StartsWith("65=",StringComparison.Ordinal)&&!p.StartsWith("71=",StringComparison.Ordinal)));
    }
    internal static bool CustomF12(Site site){return Chords(site.KeyMap).ContainsValue(768+123);}
    static bool LegalKey(int chord){
        if(chord<0||chord>1023)return false;
        int vk=chord%256;
        if(vk>=112&&vk<=123)return true;
        return chord>=512&&chord!=512+'V'&&chord!=512+'K'&&chord!=512+'F'&&
            (vk==9||vk==32||vk>=48&&vk<=57||vk>=65&&vk<=90);
    }
    static int Chord(KeyEventArgs e){
        var m=Keyboard.Modifiers;
        if((m&(ModifierKeys.Alt|ModifierKeys.Windows))!=0)return -1;
        return (m.HasFlag(ModifierKeys.Control)?512:0)+(m.HasFlag(ModifierKeys.Shift)?256:0)+KeyInterop.VirtualKeyFromKey(e.Key);
    }
    static string KeyText(int value){
        int vk=value%256;
        return (value>=512?"Ctrl+":"")+((value&256)!=0?"Shift+":"")+
            (vk>=48&&vk<=57?((char)vk).ToString():KeyInterop.KeyFromVirtualKey(vk).ToString());
    }
    static string Hint(Site site,int action){
        return Reserved(site,action)?"":"    "+KeyText(Chords(site.KeyMap)[action]);
    }
    internal static string NativeKeys(Site site){
        var list=Chords(site.KeyMap).Where(x=>!Reserved(site,x.Key)).Select(x=>
            (x.Value/256)+":"+(x.Value%256)+":"+x.Key).ToList();
        if(site.CtrlFind&&!Reserved(site,'F'))list.Add("2:70:70");
        return list.Count==0?"-":String.Join(",",list);
    }
    static string ActionLabel(int id){
        return id==1?"下一分頁":id==2?"上一分頁":Keys17.First(x=>x[0]==id).Substring(1);
    }
    static int ChordOwner(Dictionary<int,int> map,int action,int chord){
        return map.FirstOrDefault(x=>x.Key!=action&&x.Value==chord).Key;
    }
    static void ApplyChord(Dictionary<int,int> map,int action,int chord){
        if(!LegalKey(chord)||!map.ContainsKey(action))throw new IOException("按鍵設定無效。");
        int other=ChordOwner(map,action,chord);
        if(other!=0)map[other]=map[action];
        map[action]=chord;
    }
    void Customize(Window owner,Site site,bool save){
        bool global=site==null;
        var d=Sheet(global?"全域快捷鍵":"自訂站台快捷鍵",615,610);d.Owner=owner;
        var root=Body(d);var foot=Footer(root);
        var page=Page("按鍵配置","選取操作後按新組合鍵。可用 F1–F12 或 Ctrl 搭配字母、數字、Tab、空白與 Shift。保留 Ctrl+K、Ctrl+F、Ctrl+V。");
        var style=Choice(page,"範本",new[]{"目前設定","PuTTY Workstation","Vim  ·  功能鍵"},0);
        var note=Info("下次連線套用。站台自訂優先於全域。");page.Children.Add(note);
        DockPanel.SetDock(page,Dock.Top);root.Children.Add(page);
        var list=StudioList();root.Children.Add(list);
        var map=Chords(global||String.IsNullOrEmpty(site.KeyMap)?options.KeyMap:site.KeyMap);
        Action refresh=delegate{
            int index=list.SelectedIndex;list.Items.Clear();
            foreach(var pair in map){
                string title=ActionLabel(pair.Key);
                list.Items.Add(StudioItem(pair.Key,title,KeyText(pair.Value)));
            }
            list.SelectedIndex=index;
        };
        refresh();
        style.SelectionChanged+=delegate{
            map=Chords(style.SelectedIndex==0?(global||String.IsNullOrEmpty(site.KeyMap)?options.KeyMap:site.KeyMap):"");
            string keys=style.SelectedIndex==2?"PFEBJ":"";
            for(int i=0;i<keys.Length;i++)map[keys[i]]=116+i;
            refresh();
        };
        Action<int,int> assign=(action,chord)=>{
            int other=ChordOwner(map,action,chord);
            if(other!=0&&MessageBox.Show(d,KeyText(chord)+" 已指派給「"+ActionLabel(other)+"」。要與「"+ActionLabel(action)+"」交換按鍵嗎？","交換快捷鍵",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){
                note.Text="已保留「"+ActionLabel(other)+"」的 "+KeyText(chord);return;
            }
            ApplyChord(map,action,chord);
            note.Text=ActionLabel(action)+"    "+KeyText(chord)+(other==0?"":"    ·    "+ActionLabel(other)+"    "+KeyText(map[other]));
            if(chord==800)note.Text+="    ·    可能與輸入法衝突";
            if(chord==891)note.Text+="    ·    請從標題列右鍵切換遠端優先";
            refresh();
            if(list.SelectedItem!=null){list.ScrollIntoView(list.SelectedItem);((ListBoxItem)list.SelectedItem).Focus();}
        };
        foot.Children.Add(PeekAction("還原選取",delegate{
            if(list.SelectedItem==null){note.Text="請先選取一項功能。";return;}
            int action=(int)((ListBoxItem)list.SelectedItem).Tag;assign(action,Chords("")[action]);
        }));
        list.PreviewKeyDown+=(o,e)=>{
            if(list.SelectedItem==null||e.Key==Key.Escape||e.Key==Key.Up||e.Key==Key.Down)return;
            if(e.Key==Key.Tab&&Keyboard.Modifiers==ModifierKeys.None)return;
            if(e.Key==Key.LeftCtrl||e.Key==Key.RightCtrl||e.Key==Key.LeftShift||e.Key==Key.RightShift)return;
            e.Handled=true;if(e.IsRepeat)return;
            int chord=Chord(e);if(!LegalKey(chord)){note.Text="此組合鍵已保留或無法指派。";return;}
            assign((int)((ListBoxItem)list.SelectedItem).Tag,chord);
        };
        Action<string> apply=spec=>{
            try{
                Chords(spec);
                if(global){
                    var original=options.KeyMap;
                    try{options.KeyMap=spec;Atomic(SettingsPath,Serialize(options));}catch{options.KeyMap=original;throw;}
                }else if(save){
                    var copy=site.Copy();copy.KeyMap=spec;db.Update(site,copy);
                    foreach(var v in windows)v.RefreshSites();
                }else site.KeyMap=spec;
                d.DialogResult=true;
            }catch(Exception ex){note.Text=ex.Message;}
        };
        if(!global)foot.Children.Add(PeekAction("沿用全域",()=>apply("")));
        foot.Children.Add(PeekAction("取消",()=>d.Close()));
        foot.Children.Add(Link("套用",()=>apply(String.Join(";",map.Select(p=>p.Key+"="+p.Value))),true));
        if(d.ShowDialog()==true&&!global&&save)owner.Close();
    }
    async void PassOnce(Session t){
        try{await ReadTool(t,36);if(active==t)Slot(t).Refocus();}
        catch(Exception ex){Warn(ex.Message);}
    }
 }
}
