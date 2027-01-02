param(
[Parameter(Mandatory)][string]$Output,
[Parameter(Mandatory)][string]$Viewer,
[switch]$TestBuild
)
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$dest=[System.IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)).FullName
$exe=Join-Path $dest 'Workstation.UI.dll'
$options=@('/nologo','/target:library','/platform:x64','/optimize+','/codepage:65001',"/out:$exe","/resource:$PSScriptRoot\Workspace.xaml,Workspace.xaml","/resource:$Viewer,Netron.zip", "/win32icon:$PSScriptRoot\..\putty.ico")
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
$options+=(Join-Path $PSScriptRoot 'MultiPick.cs')
$options+=(Join-Path $PSScriptRoot 'PaneCopy.cs')
$options+=(Join-Path $PSScriptRoot 'PaneRelay.cs')
$options+=(Join-Path $PSScriptRoot 'PaneMenu.cs')
$options+=(Join-Path $PSScriptRoot 'LiveEdit.cs')
$options+=(Join-Path $PSScriptRoot 'Recovery.cs')
$options+=(Join-Path $PSScriptRoot 'WorkspaceReturn.cs')
foreach($unit in 'Activity','BuildHistory','ProjectRules','ModelCompare','LogCompare','LogColors','BuildTools','Artifacts','QueuePages','Reading','DeveloperTools','RestoreState','DraftRecovery','RemoteSearch','PreviewTabs','CompareHosts',
                  'FileClipboard','EditHistory','LogAlerts','SelectiveSync'){
    $options+=(Join-Path $PSScriptRoot "$unit.cs")
}
if($TestBuild){
    $options+='/define:TEST_BUILD'
    $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\WorkspaceChecks.cs')
    $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\PreviewChecks.cs')
    $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\FeatureChecks.cs')
    $options+=(Join-Path $PSScriptRoot '..\..\test\workstation\PaneChecks.cs')
}
& "$framework\csc.exe" @options "$PSScriptRoot\Netron.cs" "$PSScriptRoot\Profiles.cs" "$PSScriptRoot\Configured.cs" "$PSScriptRoot\Pane.cs" "$PSScriptRoot\Connections.cs" "$PSScriptRoot\Switcher.cs" "$PSScriptRoot\Terminal.cs" "$PSScriptRoot\Sites.cs" "$PSScriptRoot\Workspace.cs" "$PSScriptRoot\Layout.cs" "$PSScriptRoot\Files.cs" "$PSScriptRoot\FileDrag.cs" "$PSScriptRoot\Controls.cs" "$PSScriptRoot\Tools.cs" "$PSScriptRoot\Pictures.cs" "$PSScriptRoot\Folders.cs" "$PSScriptRoot\Security.cs" "$PSScriptRoot\Extras.cs" "$PSScriptRoot\SessionTools.cs" "$PSScriptRoot\QuickPeek.cs" "$PSScriptRoot\PdfPreview.cs" "$PSScriptRoot\PreviewData.cs" "$PSScriptRoot\TextSearch.cs" "$PSScriptRoot\PreviewFormats.cs" "$PSScriptRoot\TextPreview.cs" "$PSScriptRoot\Jump.cs" "$PSScriptRoot\Overview.cs" "$PSScriptRoot\Inbox.cs" "$PSScriptRoot\Smart.cs" "$PSScriptRoot\Studio.cs" "$PSScriptRoot\RemoteEdit.cs" "$PSScriptRoot\Projects.cs" "$PSScriptRoot\Diagnostics.cs" "$PSScriptRoot\Continuity.cs" "$PSScriptRoot\Discovery.cs" "$PSScriptRoot\Queue.cs" "$PSScriptRoot\Sync.cs" "$PSScriptRoot\Routing.cs" "$PSScriptRoot\Integration.cs" "$PSScriptRoot\Formats.cs" "$PSScriptRoot\Distribution.cs"
if($LASTEXITCODE -ne 0){throw 'Workspace compilation failed'}
