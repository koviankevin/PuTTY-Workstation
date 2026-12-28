using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;

// Independent driver, compiled separately from the shipped executable.
class DistributionChecks {
    static Type app;
    static object Call(string name,params object[] args) {
        return app.GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,args);
    }
    static int Main(string[] args){
        try{Run(args);return 0;}
        catch(Exception e){
            for(;e!=null;e=e.InnerException)Console.WriteLine(e.GetType().Name+": "+e.Message);
            return 1;
        }
    }
    static void Run(string[] args){
        var assembly=DesktopImage.Read(args[0]);
        app=assembly.GetType("Workstation.Workspace",true);
        if(args.Length>1&&args[1]=="--upgrade"){
            var zip=File.ReadAllBytes(args[2]);
            if(!(bool)Call("ValidRelease",zip,File.ReadAllBytes(args[2]+".sig")))throw new Exception("Upgrade signature rejected");
            var work=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WorkstationUpgrade-"+Guid.NewGuid().ToString("N")));
            var dbOld=Activator.CreateInstance(assembly.GetType("Workstation.Catalog"),work.FullName);
            app.GetField("db",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,dbOld);
            var target=(string)Call("StagePackage",zip,new Version(args[3]));
            if(!target.StartsWith(work.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new Exception("Expected a new staging directory");
            if(Directory.GetFiles(target,"*.exe").Length!=1)throw new Exception("Expected just one executable");
            foreach(var name in new[]{"PuTTY-Workstation.exe","LICENCE"})
                if(!File.ReadAllBytes(Path.Combine(target,name)).SequenceEqual(File.ReadAllBytes(Path.Combine(args[4],name))))
                    throw new Exception("Unexpected staged bytes "+name);
            Console.WriteLine("PASS previous release validates ZIP and stages single binary and license");
            return;
        }
        if(args.Length>1&&args[1]=="--online"){
            var version=(Version)Call("Latest");
            Console.WriteLine("PASS online release discovery "+version);
            if(version==assembly.GetName().Version){
                var catalog=Activator.CreateInstance(assembly.GetType("Workstation.Catalog"),Path.GetTempPath());
                app.GetField("db",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,catalog);
                string result=(string)Call("FetchSigned",version);
                if(String.IsNullOrEmpty(result)||result.Contains(Path.GetTempPath()))throw new Exception("Unexpected install");
                Console.WriteLine("PASS HTTPS release download, pinned signature and same-version refusal");
            }
            return;
        }
        if(args.Length>1){
            var data=File.ReadAllBytes(args[1]);var signature=File.ReadAllBytes(args[1]+".sig");
            if(!(bool)Call("ValidRelease",data,signature))throw new Exception("App rejected release");
            var db=Activator.CreateInstance(assembly.GetType("Workstation.Catalog"),Path.GetTempPath());
            app.GetField("db",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,db);
            var check=(string)Call("StagePackage",data,assembly.GetName().Version);
            if(String.IsNullOrEmpty(check)||check.Contains(Path.GetTempPath()))throw new Exception("Same version staged");
            if((string)Call("StagePackage",data,assembly.GetName().Version)!=check)throw new Exception("Repeat check mismatch");
            try{
                Call("StagePackage",data,new Version(0,0,0,1));
                throw new Exception("Wrong expected version accepted");
            }catch(TargetInvocationException e){if(!(e.InnerException is InvalidDataException))throw;}
            data[45]^=1;
            if((bool)Call("ValidRelease",data,signature))throw new Exception("Tampered ZIP accepted");
            Console.WriteLine("PASS actual release signature, repeat validation, wrong version, tampering and same-version refusal");
            return;
        }
        var sample=Encoding.UTF8.GetBytes("synthetic settings");
        string pass=Guid.NewGuid().ToString("N");
        byte[] encrypted=(byte[])Call("PortableCrypt",sample,pass,true);
        if(!sample.SequenceEqual((byte[])Call("PortableCrypt",encrypted,pass,false)))throw new Exception("Backup failed");
        Console.WriteLine("PASS password backup round trip");
        foreach(bool wrong in new[]{true,false}){
            if(!wrong)encrypted[36]^=1;
            try{Call("PortableCrypt",encrypted,wrong?pass+"x":pass,false);throw new Exception("Bad archive accepted");}
            catch(TargetInvocationException e){if(!(e.InnerException is InvalidDataException))throw;}
        }
        Console.WriteLine("PASS wrong password and tampered ciphertext refused");
    }
}
