using System;
using System.IO;
using System.Reflection;

// Read either the old standalone managed host or the new embedded UI.
// Reflection-only loading does not invoke the native SSH entry point.
internal static class DesktopImage {
    internal static Assembly Read(string path){
        var bytes=File.ReadAllBytes(path);
        var exe=Assembly.ReflectionOnlyLoad(bytes);
        using(var resource=exe.GetManifestResourceStream("Workstation.UI.dll")){
            if(resource==null){
                if(exe.GetName().Version>=new Version(1,10))throw new InvalidDataException();
                return Assembly.Load(bytes);
            }
            using(var reader=new BinaryReader(resource)){
                var ui=Assembly.Load(reader.ReadBytes(checked((int)resource.Length)));
                if(ui.GetName().Version!=exe.GetName().Version)throw new InvalidDataException();
                return ui;
            }
        }
    }
}
