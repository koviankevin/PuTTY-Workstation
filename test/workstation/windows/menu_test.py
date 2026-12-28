"""Exercise the release EXE's real WPF menu on an isolated desktop."""
from native import *
from tempfile import TemporaryDirectory
framework=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
source=ROOT/'test/workstation'
if not (source/'MenuChecks.cs').exists():source=ROOT/'source/test/workstation'
with TemporaryDirectory(dir=ROOT/'qa',prefix='theme-') as temp:
    work=Path(temp)
    exe=work/'QA-test.exe'
    subprocess.check_call([framework/'csc.exe','/nologo','/platform:x64','/codepage:65001','/out:'+str(exe),
        '/reference:'+str(framework/'System.Xaml.dll'),
        *['/reference:'+str(framework/'WPF'/(dll+'.dll')) for dll in ['WindowsBase','PresentationCore','PresentationFramework']],
        source/'DesktopImage.cs',source/'MenuChecks.cs'])
    with App(exe,str(CORE),*(sys.argv[1:] or ['Header','Default','Aero2','Aero'])) as proc:
        wait(proc.done,15,'menu theme render')
    log=(work/'menu.log').read_text(encoding='utf8')
    print(log[:1100])
    if os.environ.get("MENU_CAPTURES"):
        import shutil
        dest=ROOT/'qa'/('menu-'+nonce)
        dest.mkdir()
        for png in work.glob("*.png"):shutil.copy2(png,dest)
        print(dest.name)
    if not log.endswith('PASS\n'):sys.exit(1)
