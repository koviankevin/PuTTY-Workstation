// The native PuTTY entry point handles SSH sessions directly. Only the
// desktop process instantiates the managed WPF user interface.
#using <System.dll>
using namespace System;
using namespace System::IO;
using namespace System::Reflection;
using namespace System::Threading;

[assembly:AssemblyVersion("1.14.11.0")];

ref class DesktopHost abstract sealed {
public:
    static int result = 1;

    static void Run() {
        try {
            AppContext::SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext::SetSwitch("Switch.System.IO.BlockLongPaths", false);
            Assembly^ self = Assembly::GetExecutingAssembly();
            Stream^ stream = self->GetManifestResourceStream("Workstation.UI.dll");
            if (!stream || stream->Length < 1 || stream->Length > 16*1024*1024)
                throw gcnew InvalidDataException("Missing desktop component");
            BinaryReader reader(stream);
            Assembly^ ui = Assembly::Load(reader.ReadBytes((int)stream->Length));
            if (ui->GetName()->Version != self->GetName()->Version)
                throw gcnew InvalidDataException("Desktop version mismatch");
            MethodInfo^ start = ui->GetType("Workstation.Workspace", true)->GetMethod(
                "Main", BindingFlags::Public | BindingFlags::Static);
            result = safe_cast<int>(start->Invoke(nullptr, nullptr));
        } catch (Exception^ error) {
            Console::Error->WriteLine(error->GetBaseException()->Message);
#ifdef WS_DESKTOP_TEST
            File::WriteAllText("error.txt", error->ToString());
#endif
        }
    }
};

extern "C" int workstation_desktop(void) {
    Thread^ ui = gcnew Thread(gcnew ThreadStart(&DesktopHost::Run));
    ui->SetApartmentState(ApartmentState::STA);
    ui->Start();
    ui->Join();
    return DesktopHost::result;
}
