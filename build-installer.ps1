# Builds the app, the installer and latest.json.
#   $env:CTF_REPO = 'owner/name'    enables update checks through that repository's GitHub releases
#   signing: see tools\Sign.ps1. -RequireSignature stops if signing is not configured.
param([switch]$RequireSignature)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = "$(([xml](Get-Content cafferoTurboFox.csproj)).Project.PropertyGroup.Version)".Trim()
$signing = [bool]($env:CTF_CERT_THUMBPRINT -or $env:CTF_SIGN_DLIB)
if ($RequireSignature -and -not $signing) { throw 'Signing is not configured.' }

function Assert-Ok($step) { if ($LASTEXITCODE -ne 0) { throw "$step failed" } }

$manifest = ''; $download = ''
if ($env:CTF_REPO) {
    $manifest = "https://github.com/$env:CTF_REPO/releases/latest/download/latest.json"
    $download = "https://github.com/$env:CTF_REPO/releases/download/v$version/caffero-TurboFox-Setup-$version.exe"
}

Remove-Item publish, dist, redist -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish cafferoTurboFox.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:UpdateManifestUrl=$manifest" -o publish
Assert-Ok 'Build'
if ($signing) { & .\tools\Sign.ps1 publish\caffero-TurboFox.exe } else { Write-Warning 'The build is NOT signed.' }

# Microsoft's WebView2 installer, run by setup only on PCs without the runtime.
New-Item -ItemType Directory redist | Out-Null
$bootstrapper = 'redist\MicrosoftEdgeWebview2Setup.exe'
Invoke-WebRequest 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $bootstrapper -UseBasicParsing
$check = Get-AuthenticodeSignature -LiteralPath $bootstrapper
if ($check.Status -ne 'Valid' -or $check.SignerCertificate.Subject -notlike '*O=Microsoft Corporation*') { throw 'The WebView2 installer is not signed by Microsoft.' }

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
          "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup not found (https://jrsoftware.org/isdl.php)' }
$arguments = @("/DAppVersion=$version")
if ($signing) {
    # Inno Setup signs the uninstaller and the setup file itself. $q is a quote, $f the file.
    $arguments += '/DSigned', ('/Sctfsign=powershell.exe -NoProfile -ExecutionPolicy Bypass -File $q' + "$PSScriptRoot\tools\Sign.ps1" + '$q $f')
}
& $iscc @arguments installer\TurboFox.iss
Assert-Ok 'Installer'

$setup = "dist\caffero-TurboFox-Setup-$version.exe"
[ordered]@{ Version = $version; Url = $download; Sha256 = (Get-FileHash $setup -Algorithm SHA256).Hash } |
    ConvertTo-Json | Set-Content dist\latest.json -Encoding ascii
Write-Host "Done: $setup"
