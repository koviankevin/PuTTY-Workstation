# Run manually as the publisher. No certificate is generated, imported or trusted here.
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$Thumbprint
)
$ErrorActionPreference='Stop'
if ($PSVersionTable.PSEdition -eq 'Core') {
    Add-Type -AssemblyName System.Security.Cryptography.Pkcs
} else {
    Add-Type -AssemblyName System.Security
}
$zip=(Resolve-Path -LiteralPath $Package).ProviderPath
if ([System.IO.Path]::GetExtension($zip) -ne '.zip') {throw 'Select a ZIP release.'}
$cert=Get-Item -LiteralPath "Cert:\CurrentUser\My\$Thumbprint"
if (!$cert.HasPrivateKey -or !$cert.Verify()) {throw 'A valid signing key with a trusted chain is required.'}
$chain=[System.Security.Cryptography.X509Certificates.X509Chain]::new()
try {
    $null=$chain.ChainPolicy.ApplicationPolicy.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    if (!$chain.Build($cert)) { throw 'The certificate must support code signing.' }
} finally {$chain.Dispose()}
$content=[System.Security.Cryptography.Pkcs.ContentInfo]::new([System.IO.File]::ReadAllBytes($zip))
$cms=[System.Security.Cryptography.Pkcs.SignedCms]::new($content,$true)
$signer=[System.Security.Cryptography.Pkcs.CmsSigner]::new($cert)
$signer.DigestAlgorithm=[System.Security.Cryptography.Oid]::new('2.16.840.1.101.3.4.2.1')
$cms.ComputeSignature($signer)
$cms.CheckSignature($false)
$bytes=$cms.Encode()
$out=[System.IO.File]::Open($zip+'.p7s',[System.IO.FileMode]::CreateNew)
try {$out.Write($bytes,0,$bytes.Length)} finally {$out.Dispose()}
$hash=[System.Security.Cryptography.SHA256]::Create()
try {
    [PSCustomObject]@{Signature=$zip+'.p7s';PublisherSHA256=[BitConverter]::ToString($hash.ComputeHash($cert.RawData)).Replace('-','')}
} finally {$hash.Dispose()}
