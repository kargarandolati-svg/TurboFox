# Installs the setup file, starts TurboFox on a local page, and uninstalls it. Run as administrator
# on a clean Windows 10 or 11 PC (or VM) that has no TurboFox installed.
#   powershell -ExecutionPolicy Bypass -File tools\Test-Release.ps1 -Setup dist\caffero-TurboFox-Setup-1.0.0.exe
param([Parameter(Mandatory)][string]$Setup, [switch]$RequireSignature, [int]$Port = 8766)
$ErrorActionPreference = 'Stop'
$app = "$env:ProgramFiles\caffero TurboFox"
$exe = "$app\caffero-TurboFox.exe"
if (Test-Path $exe) { throw 'TurboFox is already installed. This test would uninstall it; use a clean PC or VM.' }
$failed = 0
function Check([bool]$ok, [string]$name) {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name"; $script:failed++ }
}
$os = Get-CimInstance Win32_OperatingSystem
Write-Host "$($os.Caption) build $($os.BuildNumber)"
if ($RequireSignature) { Check ((Get-AuthenticodeSignature -LiteralPath $Setup).Status -eq 'Valid') 'setup file is signed' }

$install = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
Check ($install.ExitCode -eq 0) 'silent install'
Check (Test-Path $exe) 'program file installed'
if (-not (Test-Path $exe)) { exit 1 }
if ($RequireSignature) {
    Check ((Get-AuthenticodeSignature -LiteralPath $exe).Status -eq 'Valid') 'program is signed'
    Check ((Get-AuthenticodeSignature -LiteralPath "$app\unins000.exe").Status -eq 'Valid') 'uninstaller is signed'
}

$profileName = 'smoke-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$data = "$env:LOCALAPPDATA\caffero\TurboFox\Profiles\$profileName"
$listener = New-Object Net.HttpListener
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
$process = $null
try {
    $process = Start-Process $exe -ArgumentList '--profile', $profileName, "http://localhost:$Port/" -PassThru
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $ran = $false
    $pending = $listener.GetContextAsync()
    while (-not $ran -and $clock.Elapsed.TotalSeconds -lt 90) {
        if (-not $pending.Wait(200)) { continue }
        $context = $pending.Result
        if ($context.Request.Url.AbsolutePath -eq '/ran') { $ran = $true }
        $bytes = [Text.Encoding]::UTF8.GetBytes('<!doctype html><title>smoke</title><script>fetch("/ran")</script>')
        $context.Response.ContentType = 'text/html'
        $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
        $context.Response.Close()
        $pending = $listener.GetContextAsync()
    }
    Check $ran 'starts, loads a page and runs its script'
    Start-Sleep -Seconds 5
    Check (-not $process.HasExited) 'still running after 5 seconds'
    Check ($process.CloseMainWindow()) 'accepts a close request'
    Check ($process.WaitForExit(20000)) 'closes normally'
    Check (-not (Test-Path "$data\errors.log")) 'no errors logged'
    if (Test-Path "$data\errors.log") { Get-Content "$data\errors.log" | Select-Object -First 20 }
}
finally {
    $listener.Stop()
    if ($process -and -not $process.HasExited) { $process.Kill() }
    Start-Sleep -Seconds 3
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
    Start-Process "$app\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
    Start-Sleep -Seconds 5 # the uninstaller finishes in a child process
    Check (-not (Test-Path $exe)) 'uninstall removes the program'
}
if ($failed) { Write-Host "$failed check(s) failed."; exit 1 }
Write-Host 'All checks passed.'
