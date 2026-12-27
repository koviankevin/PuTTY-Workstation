param(
    [Parameter(Mandatory)][string]$Core,
    [Parameter(Mandatory)][string]$Output,
    [switch]$TestBuild
)
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$dest=[System.IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)).FullName
$exe=Join-Path $dest 'PuTTY-Workstation.exe'
$coreOut=Join-Path $dest 'PuTTY-Core.exe'
Copy-Item -LiteralPath $Core -Destination $coreOut -Force
$hash=(Get-FileHash -Algorithm SHA256 -LiteralPath $coreOut).Hash
$stamp=Join-Path ([System.IO.Path]::GetTempPath()) ("Workstation-"+[guid]::NewGuid().ToString('N')+".cs")
try {
    Set-Content -LiteralPath $stamp -Encoding ascii -Value ('namespace Workstation { internal static class Build { public const string CoreHash="'+$hash+'"; }}')
    $options=@('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',"/out:$exe","/resource:$PSScriptRoot\Workspace.xaml,Workspace.xaml", "/win32icon:$PSScriptRoot\..\putty.ico")
    foreach($ref in 'WindowsBase','PresentationCore','PresentationFramework'){
        $options+="/reference:$framework\WPF\$ref.dll"
    }
    $options+="/reference:$framework\System.Xaml.dll"
    foreach($ref in 'System.Runtime.Serialization','System.Security','System.Drawing','System.Windows.Forms','System.IO.Compression','System.IO.Compression.FileSystem'){
        $options+="/reference:$framework\$ref.dll"
    }
    $sdk=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
    $metadata=Get-ChildItem -Directory -LiteralPath $sdk | Where-Object { $_.Name -match '^10\.\d+\.\d+\.\d+$' } |
        Sort-Object {[version]$_.Name} -Descending | ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if(!$metadata){throw 'Install Windows 10 or 11 SDK (Windows.winmd).'}
    $options+="/reference:$metadata"
    foreach($ref in 'System.Runtime','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime'){
        $options+="/reference:$framework\$ref.dll"
    }
    if($TestBuild){
        $options+='/define:TEST_BUILD'
        $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\WorkspaceChecks.cs')
        $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\PreviewChecks.cs')
        $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\AiChecks.cs')
    }
    & "$framework\csc.exe" @options $stamp "$PSScriptRoot\Terminal.cs" "$PSScriptRoot\Sites.cs" "$PSScriptRoot\Workspace.cs" "$PSScriptRoot\Layout.cs" "$PSScriptRoot\Files.cs" "$PSScriptRoot\FileDrag.cs" "$PSScriptRoot\Controls.cs" "$PSScriptRoot\Tools.cs" "$PSScriptRoot\Pictures.cs" "$PSScriptRoot\Folders.cs" "$PSScriptRoot\Security.cs" "$PSScriptRoot\Extras.cs" "$PSScriptRoot\Tmux.cs" "$PSScriptRoot\QuickPeek.cs" "$PSScriptRoot\PdfPreview.cs" "$PSScriptRoot\PreviewData.cs" "$PSScriptRoot\PreviewFormats.cs" "$PSScriptRoot\TextPreview.cs" "$PSScriptRoot\AiPanel.cs" "$PSScriptRoot\AgentStatus.cs" "$PSScriptRoot\Changes.cs" "$PSScriptRoot\Jump.cs" "$PSScriptRoot\Bindings.cs" "$PSScriptRoot\Overview.cs" "$PSScriptRoot\Inbox.cs" "$PSScriptRoot\Smart.cs" "$PSScriptRoot\Studio.cs" "$PSScriptRoot\Activity.cs" "$PSScriptRoot\RemoteEdit.cs" "$PSScriptRoot\Projects.cs" "$PSScriptRoot\Diagnostics.cs" "$PSScriptRoot\Continuity.cs" "$PSScriptRoot\Review.cs" "$PSScriptRoot\Discovery.cs" "$PSScriptRoot\Queue.cs" "$PSScriptRoot\Routing.cs" "$PSScriptRoot\Integration.cs" "$PSScriptRoot\Results.cs" "$PSScriptRoot\Formats.cs" "$PSScriptRoot\Distribution.cs"
    if($LASTEXITCODE -ne 0){throw 'Workspace compilation failed'}
    Copy-Item -LiteralPath "$PSScriptRoot\..\..\LICENCE" -Destination $dest -Force
    Get-FileHash -LiteralPath $exe,$coreOut | Select-Object Hash,Path
} finally {
    if(Test-Path -LiteralPath $stamp){Remove-Item -LiteralPath $stamp}
}
