using System;
using System.IO;
using System.Reflection;

// Keep reflection-only reads of a mixed-mode executable out of the
// updater's AppDomain. It independently verifies the signed ZIP.
public sealed class DesktopImage : MarshalByRefObject {
    public byte[] ReadUi(string path) {
        var exe=Assembly.ReflectionOnlyLoadFrom(Path.GetFullPath(path));
        using(var resource=exe.GetManifestResourceStream("Workstation.UI.dll")){
            if(resource==null){
                if(exe.GetName().Version>=new Version(1,10))throw new InvalidDataException();
                return File.ReadAllBytes(path);
            }
            using(var reader=new BinaryReader(resource)){
                var bytes=reader.ReadBytes(checked((int)resource.Length));
                if(Assembly.ReflectionOnlyLoad(bytes).GetName().Version!=exe.GetName().Version)
                    throw new InvalidDataException();
                return bytes;
            }
        }
    }
    internal static Assembly Read(string path){
        var domain=AppDomain.CreateDomain("Read test application");
        try{
            var type=typeof(DesktopImage);
            var image=(DesktopImage)domain.CreateInstanceAndUnwrap(type.Assembly.FullName,type.FullName);
            return Assembly.Load(image.ReadUi(path));
        }finally{AppDomain.Unload(domain);}
    }
}
