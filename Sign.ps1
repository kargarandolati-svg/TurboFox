# Signs one file. Choose ONE method with environment variables:
#   CTF_CERT_THUMBPRINT              a certificate in your store (hardware token or cloud key)
#   CTF_SIGN_DLIB + CTF_SIGN_METADATA  Azure Artifact Signing (dlib and metadata.json)
param([Parameter(Mandatory)][string]$File)
$ErrorActionPreference = 'Stop'
$tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
if (-not $tool) { throw 'signtool.exe not found (install the Windows SDK)' }
if ($env:CTF_SIGN_DLIB) {
    & $tool.FullName sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib $env:CTF_SIGN_DLIB /dmdf $env:CTF_SIGN_METADATA $File
}
else {
    & $tool.FullName sign /sha1 $env:CTF_CERT_THUMBPRINT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $File
}
if ($LASTEXITCODE -ne 0) { throw "Signing failed: $File" }
$result = Get-AuthenticodeSignature -LiteralPath $File
if ($result.Status -ne 'Valid') { throw "Signature is not valid on ${File}: $($result.Status)" }
