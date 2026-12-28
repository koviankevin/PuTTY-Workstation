# Build a local TFLite-only viewer from the exact upstream MIT distribution.
# No external dependencies are downloaded when the application runs.
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
$sha='85a812f9cd2d9fc0393c790883074b480259a25fca3d635207d42b2ff1fe0086'
$uri='https://files.pythonhosted.org/packages/64/4d/17058ffec607b32b835c091bb5af6152cc0a0bd5b8f0f5ff1883f2743b5a/netron-9.4.2-py3-none-any.whl'
$wheel=Join-Path (Split-Path $Output) 'netron-9.4.2-py3-none-any.whl'
if(!(Test-Path -LiteralPath $wheel)){
    Invoke-WebRequest -Uri $uri -OutFile "$wheel.part"
    if((Get-FileHash -LiteralPath "$wheel.part").Hash -ne $sha){throw 'Unexpected Netron download'}
    Move-Item -LiteralPath "$wheel.part" -Destination $wheel
}
if((Get-FileHash -LiteralPath $wheel).Hash -ne $sha){throw 'Unexpected Netron wheel hash'}
$files='index.html index.js icon.png favicon.ico grapher.css grapher.js dagre.js worker.js browser.js base.js view.js text.js flatbuffers.js flexbuffers.js zip.js tar.js python.js json.js xml.js protobuf.js hdf5.js tflite.js tflite-schema.js tflite-metadata.json'
$src=[IO.Compression.ZipFile]::OpenRead($wheel)
$dest=[IO.Compression.ZipArchive]::new([IO.File]::Create("$Output.tmp"),[IO.Compression.ZipArchiveMode]::Create)
try{
    foreach($file in $files.Split(' ')){
        $inputStream=$src.GetEntry("netron/$file").Open()
        $entry=$dest.CreateEntry($file)
        $entry.LastWriteTime=[DateTimeOffset]::new(2026,12,25,0,0,0,[TimeSpan]::Zero)
        $out=$entry.Open()
        try{
            if($file -in 'index.html','browser.js','view.js'){
                $text=[IO.StreamReader]::new($inputStream).ReadToEnd().Replace([string][char]13,'')
                if($file -eq 'index.html'){
                    $text=$text.Replace('<title>Netron</title>','<title>Netron</title><meta name="file" content="model.tflite"><meta name="type" content="Browser">')
                }elseif($file -eq 'browser.js'){
                    # Offline host. Remove the remote update, consent and analytics startup paths.
                    $start=$text.IndexOf('        const age = async () => {')
                    $end=$text.IndexOf('    async start() {',$start)
                    $text=$text.Substring(0,$start)+"    }"+[char]10+$text.Substring($end)
                    $text=$text.Replace('new base.Telemetry(this._window)','{ set() {}, send() {} }')
                    $text=$text.Replace('window.location = url;','return;')
                }else{
                    $text=$text.Replace("const modules = ['./message', './onnx', './pytorch', './tflite', './mlnet', './onnx-proto', './onnx-schema', './tflite-schema'];","const modules = ['./tflite', './tflite-schema'];")
                    $text=$text.Replace("const assets = ['onnx-metadata.json', 'pytorch-metadata.json', 'tflite-metadata.json'];","const assets = ['tflite-metadata.json'];")
                }
                $bytes=[Text.Encoding]::UTF8.GetBytes($text)
                $out.Write($bytes,0,$bytes.Length)
            }else{$inputStream.CopyTo($out)}
        }finally{$inputStream.Dispose();$out.Dispose()}
    }
    $entry=$dest.CreateEntry('LICENSE.txt')
    $entry.LastWriteTime=[DateTimeOffset]::new(2026,12,25,0,0,0,[TimeSpan]::Zero)
    $outputStream=$entry.Open()
    try{
        $bytes=[IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'Netron-LICENSE.txt'))
        $outputStream.Write($bytes,0,$bytes.Length)
    }finally{$outputStream.Dispose()}
}finally{$dest.Dispose();$src.Dispose()}
[IO.File]::Move("$Output.tmp",$Output,$true)
