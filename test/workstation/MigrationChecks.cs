// Build separately. Runs only with an isolated synthetic settings folder.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections;
class MigrationChecks {
    static Type app;
    static object Use(Assembly binary,string dir){
        app=binary.GetType("Workstation.Workspace",true);
        var db=Activator.CreateInstance(binary.GetType("Workstation.Catalog"),dir);
        app.GetField("db",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,db);
        db.GetType().GetMethod("Load").Invoke(db,null);
        return db;
    }
    static object Call(string name,params object[] args){
        return app.GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,args);
    }
    static object Field(object obj,string name){return obj.GetType().GetField(name).GetValue(obj);}
    static int Main(string[] paths){
        try{Test(paths);return 0;}
        catch(Exception e){
            for(;e!=null;e=e.InnerException)Console.WriteLine(e.GetType().Name+" "+e.Message);
            return 1;
        }
    }
    static void Test(string[] paths){
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.FullName==e.Name);
        string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Migration-"+Guid.NewGuid().ToString("N"))).FullName;
        string list=Path.Combine(root,"sites.xml");
        const string site="<Site><Name>Lab</Name><User>fixture</User><Host>127.0.0.1</Host><Port>2222</Port><Launch>7</Launch><PaneMode>1</PaneMode><KeyMap>65=117;71=121;74=118;80=120</KeyMap><RemoteKeys>AGJE</RemoteKeys></Site>";
        File.WriteAllText(list,"<ArrayOfSite>"+site+"</ArrayOfSite>");
        File.WriteAllText(Path.Combine(root,"workspace.xml"),"<ArrayOfWindowLayout><WindowLayout><Tabs>"+site+"</Tabs><Width>960</Width><Height>600</Height><Ratio>0.5</Ratio></WindowLayout></ArrayOfWindowLayout>");
        var old=DesktopImage.Read(paths[0]);
        Use(old,root);
        var backup=(byte[])Call("BackupBytes");
        var latest=DesktopImage.Read(paths[1]);
        object db=Use(latest,root);
        var restored=Call("Recover",backup);
        var saved=((IList)Field(restored,"Windows"))[0];
        var items=Field(db,"All");
        foreach(var group in new[]{items,Field(restored,"Sites"),Field(saved,"Tabs")}){
            var first=((IList)group)[0];
            if((string)Field(first,"KeyMap")!="74=118;80=120"||(string)Field(first,"RemoteKeys")!="JE"||
               (int)first.GetType().GetProperty("PaneMode").GetValue(first,null)!=0||
               (int)Field(first,"LineGap")!=0||(string)first.GetType().GetProperty("Endpoint").GetValue(first,null)!="fixture@127.0.0.1:2222")
                throw new Exception("Migration lost a setting");
        }
        if(!File.ReadAllText(list).Contains("<Launch>"))throw new Exception("Changed original on load");
        db.GetType().GetMethod("Replace",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(db,new[]{items});
        if(File.ReadAllText(list).Contains("<Launch>")||File.ReadAllText(list).Contains("65=117")||File.ReadAllText(list).Contains("71=121")||File.ReadAllText(list).Contains("<PaneMode>1</PaneMode>"))
            throw new Exception("Retired action persisted");
        if(!File.ReadAllText(list).Contains("74=118;80=120"))throw new Exception("Notification shortcut missing after save");
        Console.WriteLine("PASS retained notification key and pass-through preferences");
        Console.WriteLine("PASS legacy DPAPI archive, site and workspace to single executable, read-only load, retired keys removed on save");
    }
}
