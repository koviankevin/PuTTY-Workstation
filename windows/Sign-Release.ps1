# Verify by default. Signing requires an existing non-exportable current-user key.
param(
    [Parameter(Mandatory)][string]$Package,
    [switch]$Sign,
    [string]$KeyName='PuTTY-Workstation-Release-1512207090-v1'
)
$ErrorActionPreference='Stop'
$zip=(Resolve-Path -LiteralPath $Package).Path
if([IO.Path]::GetFileName($zip) -notmatch '^PuTTY-Workstation-\d+\.\d+\.\d+(-preview)?-win64\.zip$'){
    throw "Expected a versioned Windows release ZIP."
}
$file=$zip+'.sig'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'workspace/Distribution.cs'))
$public=[regex]::Match($source,'const string ReleasePublic="(<RSAKeyValue>[^"]+</RSAKeyValue>)";').Groups[1].Value
if(!$public){throw 'No pinned release key'}
$bytes=[IO.File]::ReadAllBytes($zip)
$alg=[Security.Cryptography.HashAlgorithmName]::SHA256
$padding=[Security.Cryptography.RSASignaturePadding]::Pkcs1
if($Sign){
    $key=[Security.Cryptography.CngKey]::Open($KeyName)
    try{
        $rsa=[Security.Cryptography.RSACng]::new($key)
        try{
            if($rsa.ToXmlString($false) -cne $public){throw 'Signing key does not match pinned key'}
            $sig=$rsa.SignData($bytes,$alg,$padding)
            $out=[IO.File]::Open($file,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
            try{$out.Write($sig,0,$sig.Length)}finally{$out.Dispose()}
        }finally{$rsa.Dispose()}
    }finally{$key.Dispose()}
}
$verifier=[Security.Cryptography.RSACng]::new()
try{
    $verifier.FromXmlString($public)
    if(!$verifier.VerifyData($bytes,[IO.File]::ReadAllBytes($file),$alg,$padding)){
        throw 'ZIP signature verification failed'
    }
    Write-Output 'PASS pinned release signature'
}finally{$verifier.Dispose()}
