# Compares TurboFox with Edge, Chrome and Firefox on the same local test page.
# Every run uses a new, empty profile. Close other browsers first and keep the PC on mains power.
#   powershell -ExecutionPolicy Bypass -File tools\Measure-Browsers.ps1 -TurboFoxPath publish\caffero-TurboFox.exe
param(
    [string]$TurboFoxPath = "$PSScriptRoot\..\publish\caffero-TurboFox.exe",
    [int]$Runs = 5,
    [int]$IdleSeconds = 15,
    [int]$Port = 8765
)
$ErrorActionPreference = 'Stop'

function Find-Exe([string[]]$paths) { $paths | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1 }

$browsers = [ordered]@{
    TurboFox = Find-Exe @($TurboFoxPath, "$env:ProgramFiles\caffero TurboFox\caffero-TurboFox.exe")
    Edge     = Find-Exe @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe")
    Chrome   = Find-Exe @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe", "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe")
    Firefox  = Find-Exe @("$env:ProgramFiles\Mozilla Firefox\firefox.exe", "${env:ProgramFiles(x86)}\Mozilla Firefox\firefox.exe")
}

# The test page: 40 scripts, 40 images and some layout work. It reports its own load time.
$page = @'
<!doctype html><meta charset="utf-8"><title>bench</title><div id="box"></div>
<script>
const box = document.getElementById('box');
for (let i = 0; i < 3000; i++) { const d = document.createElement('div'); d.textContent = 'row ' + i; box.appendChild(d); }
document.body.offsetHeight;
addEventListener('load', () => setTimeout(() => {
  const nav = performance.getEntriesByType('navigation')[0];
  fetch('/report?run=RUNID&load=' + Math.round(nav.loadEventEnd));
}, 0));
</script>
'@ + (-join (1..40 | ForEach-Object { "<script src=`"/s$_.js`"></script><img src=`"/i$_.svg`" width=`"20`">" }))

function Send-Response($context, [string]$type, [string]$text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $context.Response.ContentType = $type
    $context.Response.Headers.Add('Cache-Control', 'no-store')
    $context.Response.ContentLength64 = $bytes.Length
    $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
    $context.Response.Close()
}

# Serves requests for the given time. With -UntilReport it returns as soon as the page reports.
function Invoke-Server($listener, [string]$runId, [double]$seconds, [switch]$UntilReport) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if (-not $script:pending) { $script:pending = $listener.GetContextAsync() }
        if (-not $script:pending.Wait(100)) { continue }
        $context = $script:pending.Result
        $script:pending = $null
        $path = $context.Request.Url.AbsolutePath
        try {
            if ($path -eq '/') { Send-Response $context 'text/html' $page.Replace('RUNID', $context.Request.QueryString['run']) }
            elseif ($path -like '*.js') { Send-Response $context 'text/javascript' ('window.x=(window.x||0)+1;' + ('/*pad*/' * 500)) }
            elseif ($path -like '*.svg') { Send-Response $context 'image/svg+xml' '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><circle cx="10" cy="10" r="9"/></svg>' }
            elseif ($path -eq '/report') {
                $load = [int]$context.Request.QueryString['load']
                $from = $context.Request.QueryString['run']
                Send-Response $context 'text/plain' 'ok'
                if ($UntilReport -and $from -eq $runId) { return $load }
            }
            else { $context.Response.StatusCode = 404; $context.Response.Close() }
        }
        catch { } # the browser dropped the connection
    }
}

# The launched process, its children, and anything started with this run's profile.
function Get-BrowserProcesses([int]$rootId, [string]$token) {
    $all = Get-CimInstance Win32_Process
    $ids = @{ $rootId = $true }
    do {
        $added = $false
        foreach ($p in $all) {
            if (-not $ids.ContainsKey([int]$p.ProcessId) -and ($ids.ContainsKey([int]$p.ParentProcessId) -or $p.CommandLine -like "*$token*")) {
                $ids[[int]$p.ProcessId] = $true
                $added = $true
            }
        }
    } while ($added)
    $all | Where-Object { $ids.ContainsKey([int]$_.ProcessId) }
}

function Measure-Run([string]$name, [string]$exe, $listener) {
    $token = 'bench-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    $url = "http://localhost:$Port/?run=$token"
    if ($name -eq 'TurboFox') {
        $folder = "$env:LOCALAPPDATA\caffero\TurboFox\Profiles\$token"
        $arguments = @('--profile', $token, $url)
    }
    else {
        $folder = Join-Path $env:TEMP $token
        New-Item -ItemType Directory $folder | Out-Null
        if ($name -eq 'Firefox') {
            @(
                'user_pref("browser.shell.checkDefaultBrowser", false);'
                'user_pref("browser.aboutwelcome.enabled", false);'
                'user_pref("datareporting.policy.dataSubmissionPolicyBypassNotification", true);'
            ) | Set-Content (Join-Path $folder 'user.js') -Encoding ascii
            $arguments = @('-no-remote', '-profile', "`"$folder`"", $url)
        }
        else { $arguments = @("--user-data-dir=`"$folder`"", '--no-first-run', '--no-default-browser-check', $url) }
    }

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process $exe -ArgumentList $arguments -PassThru
    try {
        $load = Invoke-Server $listener $token 60 -UntilReport
        if ($null -eq $load) { Write-Warning "$name did not load the page within 60 seconds"; return }
        $toLoaded = $clock.ElapsedMilliseconds
        Invoke-Server $listener $token $IdleSeconds

        $running = @(Get-BrowserProcesses $process.Id $token)
        $ids = @($running | ForEach-Object { [int]$_.ProcessId })
        $memory = (Get-CimInstance Win32_PerfFormattedData_PerfProc_Process |
            Where-Object { $ids -contains [int]$_.IDProcess } | Measure-Object WorkingSetPrivate -Sum).Sum
        $cpu = ($running | ForEach-Object { $_.KernelModeTime + $_.UserModeTime } | Measure-Object -Sum).Sum / 1e7

        [pscustomobject]@{
            Browser = $name; PageLoadMs = $load; LaunchToLoadedMs = $toLoaded
            MemoryMB = [math]::Round($memory / 1MB); CpuSeconds = [math]::Round($cpu, 2); Processes = $ids.Count
        }
    }
    finally {
        Get-BrowserProcesses $process.Id $token | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 2
        Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Get-Median($values) {
    $sorted = @($values | Sort-Object)
    $middle = [int][math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { $sorted[$middle] } else { ($sorted[$middle - 1] + $sorted[$middle]) / 2 }
}

if (-not $browsers.TurboFox) { throw 'TurboFox was not found. Build it first or pass -TurboFoxPath.' }
if (Get-Process msedge, chrome, firefox, caffero-TurboFox -ErrorAction SilentlyContinue) {
    Write-Warning 'A browser is already running; results will be less reliable.'
}

$listener = New-Object Net.HttpListener
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
$script:pending = $null
try {
    # Browsers take turns in each round, so a slow moment on the PC does not hit only one of them.
    $results = foreach ($run in 1..$Runs) {
        foreach ($name in $browsers.Keys) {
            if (-not $browsers[$name]) { if ($run -eq 1) { Write-Host "$name is not installed; skipped." }; continue }
            Write-Host "Round $run of ${Runs}: $name"
            Measure-Run $name $browsers[$name] $listener
        }
    }
}
finally { $listener.Stop() }

$summary = $results | Group-Object Browser | ForEach-Object {
    [pscustomobject]@{
        Browser = $_.Name; Runs = $_.Count
        PageLoadMs = Get-Median $_.Group.PageLoadMs
        LaunchToLoadedMs = Get-Median $_.Group.LaunchToLoadedMs
        MemoryMB = Get-Median $_.Group.MemoryMB
        CpuSeconds = Get-Median $_.Group.CpuSeconds
    }
}
$summary | Format-Table -AutoSize | Out-String -Width 120 | Write-Host
$results | Export-Csv (Join-Path (Get-Location) 'benchmark-results.csv') -NoTypeInformation
Write-Host 'Medians are shown above; every run is in benchmark-results.csv. Lower is better.'
