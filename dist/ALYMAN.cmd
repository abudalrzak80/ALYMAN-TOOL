@echo off
setlocal
title ALYMAN TECH
set "ALY_SELF=%~f0"
set "ALY_ROOT=%~dp0"
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath $env:ALY_SELF -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$m='#==ALYMAN'+'-PS1=='; $r=$env:ALY_ROOT.TrimEnd('\'); if($r.Length -eq 2){$r+='\'}; $t=[IO.File]::ReadAllText($env:ALY_SELF,[Text.Encoding]::UTF8); $i=$t.IndexOf($m); if($i -lt 0){exit 3}; $b=$t.Substring($t.IndexOf([char]10,$i)+1); $d=Join-Path $env:LOCALAPPDATA 'ALYMAN'; [void][IO.Directory]::CreateDirectory($d); $f=Join-Path $d 'ALYMAN.ps1'; $u=New-Object Text.UTF8Encoding $true; $o=''; if(Test-Path -LiteralPath $f){$o=[IO.File]::ReadAllText($f,[Text.Encoding]::UTF8)}; if($o -ne $b){[IO.File]::WriteAllText($f,$b,$u)}; [IO.File]::WriteAllText((Join-Path $d 'ALYMAN-Station.cfg'),('path = '+$r),$u)"
if errorlevel 1 (
  echo.
  echo   [ FAIL ] Could not prepare ALYMAN. Run this file as administrator.
  pause
  exit /b 1
)
start "" powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\ALYMAN\ALYMAN.ps1"
exit /b
#==ALYMAN-PS1==
<#
======================================================================
  ALYMAN TECH  -  محطة فني السوفتوير   v10.10
  اليمان للاتصالات - نزيب

  تطبيق واحد: محرك PowerShell بالخلفية + واجهة حديثة بنافذة مستقلة
    الطبيب الذكي : درجة صحة الجهاز + قائمة مشاكل مرتّبة مع زر إصلاح لكل بند
    الكمبيوتر    : فحص · إصلاح · حلّال التعاريف · الحماية والفيروسات · تحسين · برامج
    الجوال       : بطاقة الجهاز · كاشف وضع الفلاش الدائم · تعاريف · مرجع الأعطال
    المحل        : سجل الزبائن (لوحة · إيصال · واتساب · ضمان)

  تشغيل   : ALYMAN.cmd  (ملف واحد — انسخه لأي كمبيوتر وشغّله)
  داخلي   : -Watch   حارس MTP بالخلفية (تشغّله مهمة مجدولة)
            -Dev -NoWindow -Port N -Key K   للاختبار فقط
======================================================================
#>
param([switch]$Watch, [switch]$NoWindow, [switch]$Dev, [int]$Port = 0, [string]$Key = '')

$ErrorActionPreference = 'SilentlyContinue'
$AppVer = '10.11'

# ---------------------------------------------------------------- where am I
# works the same as ALYMAN.ps1 and as the compiled ALYMAN.exe
$AppPath = $PSCommandPath
$IsExe   = $false
if (-not $AppPath) {
    try { $AppPath = [System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName } catch { $AppPath = '' }
}
if ($AppPath -match '\.exe$' -and $AppPath -notmatch '\\(powershell|powershell_ise|pwsh)\.exe$') { $IsExe = $true }
$AppDir = if ($AppPath) { Split-Path $AppPath -Parent } else { (Get-Location).Path }

# ---------------------------------------------------------------- station root
# 1) "path = ..." in ALYMAN-Station.cfg   2) the folder above Tools   3) here
$Root = ''
$CfgFile = Join-Path $AppDir 'ALYMAN-Station.cfg'
try {
    if (Test-Path $CfgFile) {
        foreach ($ln in (Get-Content $CfgFile -Encoding UTF8)) {
            if ($ln -match '^\s*path\s*=\s*(\S.*?)\s*$' -and (Test-Path $matches[1])) { $Root = $matches[1] }
        }
    }
} catch { }
if (-not $Root -and (Split-Path $AppDir -Leaf) -eq 'Tools') { $Root = Split-Path $AppDir -Parent }
if (-not $Root) { $Root = $AppDir }

$Ctx = @{
    Ver     = $AppVer
    Root    = $Root
    AppPath = $AppPath
    AppDir  = $AppDir
    IsExe   = $IsExe
    LogDir  = (Join-Path $Root 'Logs')
    ToolDir = (Join-Path $Root 'Tools')
    DrvDir  = (Join-Path $Root 'Drivers')
    BkRoot  = (Join-Path $Root 'Backups\Customer')
    DocDir  = (Join-Path $Root 'Docs')
}
foreach ($d in @($Ctx.LogDir, $Ctx.DrvDir, $Ctx.BkRoot)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }

# one queue between the background worker and the window
$Sync = [hashtable]::Synchronized(@{
    Q    = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'
    Stop = $false
    Proc = $null
})

# ======================================================================
#  ENGINE  - every action lives here. It runs in a background runspace so
#  the window never freezes; everything it says streams into the console
#  at the bottom of the window.
# ======================================================================
$Engine = {
$ErrorActionPreference = 'Continue'
$ProgressPreference    = 'SilentlyContinue'
$Root    = $Ctx.Root
$LogDir  = $Ctx.LogDir
$ToolDir = $Ctx.ToolDir
$DrvDir  = $Ctx.DrvDir
$BkRoot  = $Ctx.BkRoot
$MainLog   = Join-Path $LogDir 'ALYMAN.log'
$WatchLog  = Join-Path $LogDir 'MTP-Watcher.log'
$WatchTask = 'ALYMAN TECH - MTP AutoFix'
$UpdTask   = 'ALYMAN TECH - weekly software update'

# ------------------------------------------------------------ output
function Write-MainLog([string]$m, [string]$lvl = 'INFO') {
    try {
        $line = "{0}  [{1,-4}]  {2}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $lvl, $m
        [System.IO.File]::AppendAllText($MainLog, $line + "`r`n", [System.Text.Encoding]::UTF8)
    } catch { }
}
$script:Rep  = $null
$script:Todo = 0
function Say([string]$t = '', [string]$l = 'i') {
    if ($null -ne $script:Rep) { [void]$script:Rep.Add($t) }
    if ($Sync) { $Sync.Q.Enqueue(@{ k = 'line'; t = $t; l = $l }) }
}
function Head([string]$t) { Say ''; Say ([string][char]0x25A0 + ' ' + $t) 'h' }
function OK([string]$t)   { Say ('  ' + [char]0x2714 + '  ' + $t) 'ok' }
function WARN([string]$t) { $script:Todo++; Say ('  ' + [char]0x26A0 + '  ' + $t) 'warn' }
function BAD([string]$t)  { $script:Todo++; Say ('  ' + [char]0x2716 + '  ' + $t) 'err' }
function NOTE([string]$t) { Say ('      ' + $t) 'dim' }
function Emit([string]$k, $d) { if ($Sync) { $Sync.Q.Enqueue(@{ k = $k; d = $d }) } }
function Prog([string]$t) { Emit 'prog' $t }
function Stopping { return [bool]($Sync -and $Sync.Stop) }

function Start-Report([string]$title) {
    $script:Rep = New-Object System.Collections.Generic.List[string]
    $script:Todo = 0
    [void]$script:Rep.Add("ALYMAN TECH  -  $title   $(Get-Date -Format 'yyyy-MM-dd HH:mm')   $env:COMPUTERNAME")
    [void]$script:Rep.Add('')
}
function Save-Report([string]$file) {
    if ($null -eq $script:Rep) { return }
    $p = Join-Path $LogDir $file
    $lines = $script:Rep; $script:Rep = $null
    try {
        [System.IO.File]::WriteAllLines($p, $lines, (New-Object System.Text.UTF8Encoding $true))
        Say ''; Say ("  التقرير محفوظ: " + $p) 'ok'
        Emit 'report' $p
    } catch { BAD ("تعذّر حفظ التقرير: " + $_.Exception.Message) }
}
function Summary {
    Say ''
    if ($script:Todo -eq 0) { OK 'النتيجة: كل ما فُحص سليم' }
    else { Say ("  النتيجة: " + $script:Todo + " بند يحتاج انتباه (مُعلَّم بـ ⚠ أو ✖ أعلاه)") 'warn' }
}

function SetReg([string]$P, [string]$N, $V, [string]$T = 'DWord') {
    try {
        if (-not (Test-Path $P)) { New-Item -Path $P -Force | Out-Null }
        New-ItemProperty -Path $P -Name $N -Value $V -PropertyType $T -Force -ErrorAction Stop | Out-Null
        return $true
    } catch { return $false }
}

# ------------------------------------------------------------ run a program hidden, stream its output
function Is-ProgLine([string]$s) {
    if ($s -match '^\s*[-\\|/]\s*$') { return $true }
    if ($s -match '[\u2580-\u259F]') { return $true }
    if ($s -match '^\s*\[[= ]*\d{1,3}(\.\d+)?%[= ]*\]\s*$') { return $true }
    if ($s -match '^\s*(Verification|Beginning verification).*\d+%') { return $true }
    if ($s -match '^\s*\d{1,3}(\.\d+)?\s?%\s*(complete)?\.?\s*$') { return $true }
    if ($s -match '^\s*[\d\.]+\s*(KB|MB|GB)\s*/\s*[\d\.]+\s*(KB|MB|GB)\s*$') { return $true }
    return $false
}
function Run-Exe {
    param([string]$File, [string]$Arguments = '', [int]$TimeoutSec = 0, [switch]$Quiet, [switch]$Unicode)
    $res = [pscustomobject]@{ Code = -1; Lines = (New-Object System.Collections.Generic.List[string]); TimedOut = $false; Stopped = $false }
    if (-not $File) { return $res }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $enc = if ($Unicode) { [System.Text.Encoding]::Unicode } else { [System.Text.Encoding]::UTF8 }
    $psi.StandardOutputEncoding = $enc
    $psi.StandardErrorEncoding  = $enc
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    try { [void]$p.Start() } catch {
        if (-not $Quiet) { BAD ("تعذّر تشغيل " + (Split-Path $File -Leaf) + " : " + $_.Exception.Message) }
        return $res
    }
    if ($Sync) { $Sync.Proc = $p }
    $errTask = $p.StandardError.ReadToEndAsync()
    $t0 = Get-Date
    $pending = $p.StandardOutput.ReadLineAsync()
    while ($true) {
        if ($pending.Wait(300)) {
            $line = $pending.Result
            if ($null -eq $line) { break }
            $line = $line -replace "`0", ''
            if (Is-ProgLine $line) { Prog $line.Trim() }
            elseif ($line.Trim()) {
                $res.Lines.Add($line)
                if (-not $Quiet) { Say ('    ' + $line.TrimEnd()) 'dim' }
            }
            $pending = $p.StandardOutput.ReadLineAsync()
        }
        if (Stopping) { try { $p.Kill() } catch { }; $res.Stopped = $true; Say '  أُوقف بطلب منك' 'warn'; break }
        if ($TimeoutSec -gt 0 -and ((Get-Date) - $t0).TotalSeconds -gt $TimeoutSec) {
            try { $p.Kill() } catch { }
            $res.TimedOut = $true
            WARN ("تجاوز المهلة (" + [math]::Round($TimeoutSec / 60, 1) + " دقيقة) فأُوقف تلقائياً")
            break
        }
    }
    try { [void]$p.WaitForExit(5000) } catch { }
    try { $res.Code = $p.ExitCode } catch { }
    try {
        if ($errTask.Wait(3000)) {
            foreach ($e in ($errTask.Result -split "`r?`n")) {
                $e = $e -replace "`0", ''
                if ($e.Trim() -and -not (Is-ProgLine $e)) { $res.Lines.Add($e); if (-not $Quiet) { Say ('    ' + $e.TrimEnd()) 'dim' } }
            }
        }
    } catch { }
    if ($Sync) { $Sync.Proc = $null }
    Prog ''
    return $res
}

# ------------------------------------------------------------ locate tools

# the PATH often holds an OLD adb (e.g. C:\Windows\adb.exe, v1.0.x) that cannot "adb pair".
# adb is therefore chosen by RELEASE VERSION, never by PATH order.
function Get-AdbMajor([string]$p) {
    try { $v = (& $p version 2>&1 | Out-String); if ($v -cmatch '(?m)^Version (\d+)\.') { return [int]$Matches[1] } } catch { }
    return 0
}
function Find-Newest-Adb {
    if ($script:AdbCache -and (Test-Path -LiteralPath $script:AdbCache)) { return $script:AdbCache }
    $c = New-Object System.Collections.Generic.List[string]
    foreach ($p in @((Join-Path $ToolDir 'platform-tools\adb.exe'), (Join-Path $ToolDir 'Modules\ADB-WIFI\platform-tools\adb.exe'),
                     (Join-Path $Root 'Portable\platform-tools\adb.exe'), 'C:\platform-tools\adb.exe',
                     (Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'))) { $c.Add($p) }
    foreach ($pkgRoot in @((Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages'), (Join-Path $env:ProgramFiles 'WinGet\Packages'))) {
        Get-ChildItem $pkgRoot -Directory -Filter 'Google.PlatformTools*' -ErrorAction SilentlyContinue | ForEach-Object { $c.Add((Join-Path $_.FullName 'platform-tools\adb.exe')) }
    }
    Get-Command 'adb.exe' -All -ErrorAction SilentlyContinue | ForEach-Object { if ($_.Source) { $c.Add($_.Source) } }
    $best = $null; $bv = 0
    foreach ($p in ($c | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        $v = Get-AdbMajor $p
        if ($v -gt $bv) { $best = $p; $bv = $v }
    }
    if ($best) { $script:AdbCache = $best }
    return $best
}
function Find-Cli([string]$exe) {
    if ($exe -eq 'adb') { $n = Find-Newest-Adb; if ($n) { return $n } }
    if ($exe -eq 'fastboot') { $n = Find-Newest-Adb; if ($n) { $fb = Join-Path (Split-Path $n -Parent) 'fastboot.exe'; if (Test-Path -LiteralPath $fb) { return $fb } } }
    $c = Get-Command "$exe.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($c) { return $c.Source }
    $cands = @(
        (Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Links\$exe.exe"),
        (Join-Path $env:LOCALAPPDATA "Android\Sdk\platform-tools\$exe.exe"),
        (Join-Path $ToolDir "platform-tools\$exe.exe"),
        (Join-Path $Root "Portable\platform-tools\$exe.exe"),
        "C:\platform-tools\$exe.exe", "C:\adb\$exe.exe")
    foreach ($p in $cands) { if ($p -and (Test-Path $p)) { return $p } }
    foreach ($pkgRoot in @((Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages'), (Join-Path $env:ProgramFiles 'WinGet\Packages'))) {
        $pk = Get-ChildItem $pkgRoot -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'Google.PlatformTools*' -or ($exe -eq 'scrcpy' -and $_.Name -like 'Genymobile.scrcpy*') } | Select-Object -First 1
        if ($pk) { $f = Get-ChildItem $pk.FullName -Recurse -Filter "$exe.exe" -ErrorAction SilentlyContinue | Select-Object -First 1; if ($f) { return $f.FullName } }
    }
    return $null
}
function Get-Winget {
    $c = Get-Command winget.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($c) { return $c.Source }
    if (-not $env:LOCALAPPDATA) { return $null }
    $p = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\winget.exe'
    if (Test-Path $p) { return $p }
    return $null
}
function WG-Install([string]$id, [string]$name) {
    $wg = Get-Winget
    if (-not $wg) { BAD 'winget غير موجود — ثبّت App Installer من متجر مايكروسوفت'; return 'fail' }
    if (Stopping) { return 'stop' }
    Prog ("تثبيت: " + $name)
    $r = Run-Exe $wg ("install --id $id -e --silent --no-upgrade --accept-package-agreements --accept-source-agreements --disable-interactivity") -Quiet -TimeoutSec 1500
    $txt = ($r.Lines -join ' ')
    if ($r.Code -eq 0) { OK $name; return 'ok' }
    if ($r.Code -eq -1978335189 -or $r.Code -eq -1978335135 -or $txt -match 'already installed|existing package|No newer package|No available upgrade') { NOTE ("مثبّت مسبقاً  —  " + $name); return 'have' }
    WARN ($name + "   (رمز winget " + $r.Code + ")")
    return 'fail'
}

# ------------------------------------------------------------ MTP driver forcing (shared by the fix and the watcher)
if (-not ('AlymanNewDev' -as [type])) {
    try {
        Add-Type -ErrorAction Stop -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class AlymanNewDev {
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwndParent, string HardwareId, string FullInfPath, uint InstallFlags, out bool bRebootRequired);
}
"@
    } catch { }
}
function WLog([string]$m) {
    try {
        [System.IO.File]::AppendAllText($WatchLog, "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  $m`r`n", [System.Text.Encoding]::UTF8)
        if ((Get-Item $WatchLog -ErrorAction SilentlyContinue).Length -gt 512KB) { (Get-Content $WatchLog -Tail 400) | Set-Content $WatchLog -Encoding UTF8 }
    } catch { }
}
function Get-BrokenMtp {
    Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object {
        $_.Status -ne 'OK' -and $_.Status -ne 'Unknown' -and $_.Class -ne 'AndroidUsbDeviceClass' -and
        ($_.Class -eq 'WPD' -or $_.FriendlyName -match 'MTP' -or $_.InstanceId -match 'MS_COMP_MTP')
    }
}
function Find-MtpInf {
    $infDir = Join-Path $env:SystemRoot 'INF'
    $hits = @()
    foreach ($f in (Get-ChildItem "$infDir\wpd*.inf" -ErrorAction SilentlyContinue)) {
        if (Select-String -Path $f.FullName -Pattern 'MTP USB Device' -Quiet -ErrorAction SilentlyContinue) { $hits += $f.FullName }
    }
    if ($hits.Count -eq 0) { foreach ($n in 'wpdmtphw.inf', 'wpdmtp.inf') { $p = Join-Path $infDir $n; if (Test-Path $p) { $hits += $p } } }
    return $hits
}
function Invoke-MtpForce([string[]]$Infs, [hashtable]$Cool) {
    $bad = @(Get-BrokenMtp)
    if ($bad.Count -eq 0) { return 0 }
    $fixed = 0
    foreach ($d in $bad) {
        $key = $d.InstanceId
        if ($Cool -and $Cool.ContainsKey($key) -and ((Get-Date) - $Cool[$key]).TotalMinutes -lt 10) { continue }
        if ($Cool) { $Cool[$key] = Get-Date }
        $hw = @()
        foreach ($k in 'DEVPKEY_Device_HardwareIds', 'DEVPKEY_Device_CompatibleIds') {
            try { $pp = Get-PnpDeviceProperty -InstanceId $d.InstanceId -KeyName $k -ErrorAction Stop; if ($pp.Data) { $hw += @($pp.Data) } } catch { }
        }
        $hw = @($hw | Where-Object { $_ } | Select-Object -Unique)
        $done = $false
        foreach ($inf in $Infs) {
            foreach ($h in $hw) {
                $rb = $false; $ok = $false
                try { $ok = [AlymanNewDev]::UpdateDriverForPlugAndPlayDevicesW([IntPtr]::Zero, $h, $inf, [uint32]1, [ref]$rb) } catch { }
                if ($ok) { WLog "FIXED: $($d.FriendlyName) | $h"; $done = $true; $fixed++; break }
            }
            if ($done) { break }
        }
        if (-not $done) { WLog "could not force-install: $($d.FriendlyName)" }
    }
    return $fixed
}
function Start-MtpWatch {
    WLog "watcher started (pid $PID)"
    try { foreach ($x in (Repair-MtpFilters)) { WLog ("ROOT: removed " + $x) } } catch { }
    $infs = Find-MtpInf
    if ($infs.Count -eq 0) { WLog 'FATAL: no MTP INF found'; return }
    $cool = @{}
    $instant = $false
    try { Register-WmiEvent -Query "SELECT * FROM Win32_DeviceChangeEvent WHERE EventType = 2" -SourceIdentifier ALYMAN_W -ErrorAction Stop; $instant = $true } catch { }
    while ($true) {
        if ($instant) {
            $e = Wait-Event -SourceIdentifier ALYMAN_W -Timeout 120
            if ($e) { Get-Event -SourceIdentifier ALYMAN_W -ErrorAction SilentlyContinue | Remove-Event -ErrorAction SilentlyContinue; Start-Sleep -Seconds 4 }
        } else { Start-Sleep -Seconds 15 }
        if (@(Get-BrokenMtp).Count) {
            try { foreach ($x in (Repair-MtpFilters)) { WLog ("ROOT: removed " + $x) } } catch { }
        }
        [void](Invoke-MtpForce -Infs $infs -Cool $cool)
    }
}
function Watcher-Action {
    if ($Ctx.IsExe) { return (New-ScheduledTaskAction -Execute $Ctx.AppPath -Argument '-Watch') }
    return (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ("-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"" + $Ctx.AppPath + "`" -Watch"))
}

# ------------------------------------------------------------ phone helpers
function Adb-Path {
    $a = Find-Cli 'adb'
    if (-not $a) { BAD 'adb غير موجود — ثبّته من: الكمبيوتر ← البرامج والتعاريف ← «برامج الجوال»' }
    return $a
}
function Adb-Run([string]$a, [switch]$Quiet, [int]$TimeoutSec = 120) {
    $x = Adb-Path; if (-not $x) { return $null }
    if ($script:AdbSerial -and $a -notmatch '^\s*(devices|kill-server|start-server|version|-s\s)') { $a = '-s ' + $script:AdbSerial + ' ' + $a }
    return (Run-Exe $x $a -Quiet:$Quiet -TimeoutSec $TimeoutSec)
}
function Fb-Run([string]$a, [switch]$Quiet, [int]$TimeoutSec = 60) {
    $x = Find-Cli 'fastboot'
    if (-not $x) { BAD 'fastboot غير موجود — يأتي مع Platform Tools'; return $null }
    return (Run-Exe $x $a -Quiet:$Quiet -TimeoutSec $TimeoutSec)
}
function Adb-State {
    $r = Adb-Run 'devices' -Quiet -TimeoutSec 30
    if (-not $r) { return 'noadb' }
    $l = @($r.Lines | Where-Object { $_ -match '^\S+\s+(device|unauthorized|offline|recovery|sideload)\s*$' })
    if ($l.Count -eq 0) { $script:AdbSerial = ''; return 'none' }
    # several phones on one PC: work on the first ready one, and say which
    $first = @($l | Where-Object { $_ -match '\sdevice\s*$' } | Select-Object -First 1)
    $one = if ($first.Count) { $first[0] } else { $l[0] }
    if ($l.Count -gt 1) {
        $ser = ($one -split '\s+')[0]
        if ($script:AdbSerial -ne $ser) { NOTE ('موصول ' + $l.Count + ' أجهزة ADB — عم اشتغل على: ' + $ser + '  (افصل الباقي لتختار غيره)') }
        $script:AdbSerial = $ser
    } else { $script:AdbSerial = '' }
    if ($one -match 'unauthorized') { return 'unauthorized' }
    if ($one -match 'offline') { return 'offline' }
    if ($one -match 'recovery') { return 'recovery' }
    if ($one -match 'sideload') { return 'sideload' }
    return 'ok'
}
function Need-Adb {
    $s = Adb-State
    switch ($s) {
        'ok'           { return $true }
        'recovery'     { NOTE 'الجهاز بوضع Recovery'; return $true }
        'noadb'        { return $false }
        'none'         { WARN 'لا يوجد جوال متصل عبر ADB — وصّله وفعّل «تصحيح USB» من خيارات المطوّر' }
        'unauthorized' { WARN 'الجوال غير مُصرَّح — وافق على رسالة «السماح بتصحيح USB» على شاشة الجوال' }
        'offline'      { WARN 'الجوال offline — بدّل الكابل أو اضغط «إعادة تشغيل ADB»' }
        default        { NOTE ("وضع الجهاز: " + $s); return $true }
    }
    return $false
}
# USB ID -> brand / mode. The most specific line wins, so keep exact PIDs above the bare VID.
$PhoneModes = @(
    @('VID_0E8D&PID_0003', 'MediaTek BROM  (وضع الإقلاع الخام)'),
    @('VID_0E8D&PID_2000', 'MediaTek Preloader'),
    @('VID_0E8D&PID_2001', 'MediaTek DA  (أثناء الفلاش)'),
    @('VID_0E8D&PID_200[67]', 'MediaTek META'),
    @('VID_0E8D',          'MediaTek  (VCOM / ADB)'),
    @('VID_05C6&PID_9008', 'Qualcomm EDL 9008'),
    @('VID_05C6&PID_900E', 'Qualcomm Dump 900E'),
    @('VID_05C6&PID_(9091|901D)', 'Qualcomm Diag'),
    @('VID_05C6',          'Qualcomm  (Diag / ADB)'),
    @('VID_04E8&PID_685D', 'Samsung Download Mode  (Odin)'),
    @('VID_04E8',          'Samsung  (MTP / ADB / Modem)'),
    @('VID_1782&PID_4D00', 'Unisoc/SPD Download'),
    @('VID_1782',          'Unisoc/SPD'),
    @('VID_18D1&PID_(D00D|4EE0)', 'Fastboot'),
    @('VID_18D1&PID_D001', 'Google ADB Sideload / Recovery'),
    @('VID_18D1',          'Google / ADB عام'),
    @('VID_05AC&PID_1227', 'Apple DFU'),
    @('VID_05AC&PID_1281', 'Apple Recovery'),
    @('VID_05AC',          'Apple iPhone / iPad'),
    @('VID_2717',          'Xiaomi  (MTP / ADB)'),
    @('VID_12D1',          'Huawei  (HDB / MTP)'),
    @('VID_339B',          'Honor  (HDB / MTP)'),
    @('VID_22D9',          'Oppo / Realme'),
    @('VID_2A70',          'OnePlus'),
    @('VID_2D95',          'Vivo'),
    @('VID_22B8',          'Motorola'),
    @('VID_1004',          'LG'),
    @('VID_0FCE',          'Sony'),
    @('VID_19D2',          'ZTE'),
    @('VID_17EF',          'Lenovo'),
    @('VID_0BB4',          'HTC'),
    @('VID_0B05',          'Asus'),
    @('VID_2E04',          'Nokia (HMD)'),
    @('VID_2207',          'Rockchip  (Loader / MaskROM)'),
    @('VID_1F3A',          'Allwinner FEL'),
    @('VID_2B23|USBDK',    'UsbDk (Chimera)')
)
function Phone-Mode([string]$id) {
    $u = "$id".ToUpper()
    foreach ($m in $PhoneModes) { if ($u -match $m[0]) { return $m[1] } }
    return $null
}

# ==================================================================
#  PC  -  DIAGNOSTICS
# ==================================================================
function T-FullCheck {
    Start-Report 'FULL SYSTEM CHECK'
    Head 'ويندوز'
    try {
        $os = Get-CimInstance Win32_OperatingSystem
        Say ("  edition   : " + $os.Caption.Trim())
        Say ("  version   : " + $os.Version + "   build " + $os.BuildNumber)
        Say ("  installed : " + $os.InstallDate)
        Say ("  uptime    : " + [math]::Round(((Get-Date) - $os.LastBootUpTime).TotalHours, 1) + " hours")
    } catch { BAD ("تعذّرت قراءة معلومات ويندوز: " + $_.Exception.Message) }
    try {
        $lic = Get-CimInstance SoftwareLicensingProduct -Filter "ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL" -ErrorAction Stop | Select-Object -First 1
        if ($lic -and $lic.LicenseStatus -eq 1) { OK ("ويندوز مفعّل  (" + $lic.Name + ")") }
        else { WARN 'ويندوز غير مفعّل' }
    } catch { NOTE 'التفعيل: تعذّرت القراءة' }

    if (Stopping) { return }
    Head 'العتاد'
    try {
        $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
        Say ("  CPU  : " + $cpu.Name.Trim() + "   " + $cpu.NumberOfCores + "C/" + $cpu.NumberOfLogicalProcessors + "T")
        $mem = @(Get-CimInstance Win32_PhysicalMemory); $tot = 0; foreach ($m in $mem) { $tot += $m.Capacity }
        Say ("  RAM  : " + [math]::Round($tot / 1GB) + " GB  in " + $mem.Count + " stick(s)")
        foreach ($m in $mem) { Say ("         " + [math]::Round($m.Capacity / 1GB) + " GB @ " + $m.ConfiguredClockSpeed + " MHz (rated " + $m.Speed + ")  " + $m.BankLabel + " " + $m.DeviceLocator) }
        if ($mem.Count -lt 2) { WARN 'الرام قناة واحدة (Single channel) — شريحة ثانية مطابقة أكبر تحسين للسرعة' } else { OK 'الرام Dual channel' }
        $free = [math]::Round(((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory) / 1MB, 1)
        Say ("  free RAM now : " + $free + " GB")
        if ($free -lt 1.5) { WARN 'الذاكرة الحرّة أقل من 1.5 GB — الجهاز مضغوط الآن' }
        foreach ($g in @(Get-CimInstance Win32_VideoController)) {
            $d = $g.DriverDate; if ($d) { $d = ([datetime]$d).ToString('yyyy-MM-dd') }
            Say ("  GPU  : " + $g.Name + "   driver " + $g.DriverVersion + "   dated " + $d)
        }
    } catch { BAD ("قراءة العتاد فشلت: " + $_.Exception.Message) }

    if (Stopping) { return }
    Head 'الأقراص'
    try {
        foreach ($d in (Get-CimInstance Win32_LogicalDisk -Filter "DriveType=3")) {
            $gbF = [math]::Round($d.FreeSpace / 1GB, 1); $gbT = [math]::Round($d.Size / 1GB, 1)
            $pct = if ($gbT -gt 0) { [math]::Round(100 * $gbF / $gbT) } else { 0 }
            $lbl = if ($d.VolumeName) { $d.VolumeName } else { '(no label)' }
            Say ("  " + $d.DeviceID + "  " + $lbl.PadRight(14) + "  " + $gbF + " GB free of " + $gbT + " GB  (" + $pct + "%)")
            if ($pct -lt 12) { WARN ("القرص " + $d.DeviceID + " شبه ممتلئ (" + $pct + "% فارغ)") }
        }
        foreach ($p in (Get-PhysicalDisk -ErrorAction Stop)) {
            Say ("  " + $p.FriendlyName + "   " + [math]::Round($p.Size / 1GB) + " GB   " + $p.MediaType + "   health: " + $p.HealthStatus)
            if ($p.HealthStatus -ne 'Healthy') { BAD ("القرص " + $p.FriendlyName + " حالته " + $p.HealthStatus + " — خذ نسخة احتياطية فوراً") }
        }
        foreach ($r in (Get-PhysicalDisk -ErrorAction Stop | Get-StorageReliabilityCounter -ErrorAction Stop)) {
            Say ("  SMART: temp " + $r.Temperature + "C   power-on hours " + $r.PowerOnHours + "   read errors " + $r.ReadErrorsTotal + "   wear " + $r.Wear)
            if ($r.Temperature -gt 70) { WARN ("قرص حرارته عالية (" + $r.Temperature + "C)") }
        }
    } catch { NOTE 'معلومات SMART غير متاحة' }

    if (Stopping) { return }
    Head 'أجهزة بعلامة صفراء'
    try {
        $bad = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.ConfigManagerErrorCode -ne 0 })
        if ($bad.Count -eq 0) { OK 'لا يوجد أي جهاز فيه خطأ — مدير الأجهزة نظيف' }
        else {
            WARN ($bad.Count.ToString() + " جهاز فيه خطأ:")
            foreach ($b in $bad) {
                Say ("           - " + $b.Name + "   [code " + $b.ConfigManagerErrorCode + "]")
                Say ("             id: " + $b.DeviceID) 'dim'
            }
        }
    } catch { BAD ("فحص الأجهزة فشل: " + $_.Exception.Message) }

    if (Stopping) { return }
    Head 'التعاريف الأساسية  (المثبّت مقابل آخر إصدار رسمي)'
    $want = @(
        @{ match = 'AMD PCI|SMBus|AMD Chipset'; name = 'AMD chipset'; latest = '8.08.12.551  (AMD, 2026-08-14)'; where = 'amd.com > A320 chipset' },
        @{ match = 'Radeon|RX 580|AMD Radeon'; name = 'Radeon graphics'; latest = 'Adrenalin 26.5.2 (Polaris/Vega legacy branch, May 2026)'; where = 'amd.com > RX 580' },
        @{ match = 'Realtek.*Audio|High Definition A'; name = 'Realtek audio'; latest = '6.0.9054.1  (Gigabyte, 2020-11-26)'; where = 'gigabyte.com board support' },
        @{ match = 'Realtek.*(PCIe|Ethernet|GBE|Family Controller)'; name = 'Realtek LAN'; latest = '10.038.1118.2019  (Gigabyte, 2020-05-12)'; where = 'gigabyte.com board support' })
    try {
        $drv = @(Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceName })
        foreach ($w in $want) {
            $hit = $drv | Where-Object { $_.DeviceName -match $w.match } | Sort-Object DriverVersion -Descending | Select-Object -First 1
            if ($hit) {
                $dd = $hit.DriverDate; if ($dd) { try { $dd = ([datetime]$dd).ToString('yyyy-MM-dd') } catch { } }
                Say ("  " + $w.name.PadRight(16) + " installed : " + $hit.DriverVersion + "   dated " + $dd)
            } else { Say ("  " + $w.name.PadRight(16) + " installed : NOT FOUND") }
            Say ("  " + ''.PadRight(16) + " latest    : " + $w.latest) 'dim'
        }
    } catch { NOTE 'تعذّرت قراءة التعاريف' }

    if (Stopping) { return }
    Head 'أخطاء النظام آخر 7 أيام'
    try {
        $ev = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2; StartTime = (Get-Date).AddDays(-7) } -ErrorAction Stop)
        if ($ev.Count -eq 0) { OK 'لا أخطاء حرجة بسجل النظام هذا الأسبوع' }
        else {
            Say ("  " + $ev.Count + " خطأ هذا الأسبوع. الأكثر تكراراً:")
            foreach ($g in ($ev | Group-Object ProviderName, Id | Sort-Object Count -Descending | Select-Object -First 8)) {
                $s = $g.Group | Select-Object -First 1
                $msg = ''; if ($s.Message) { $msg = ($s.Message -split "`n")[0]; if ($msg.Length -gt 90) { $msg = $msg.Substring(0, 90) + '...' } }
                Say ("           x" + $g.Count.ToString().PadRight(4) + " " + $s.ProviderName + "  id " + $s.Id)
                Say ("                  " + $msg) 'dim'
            }
            $noise = @($ev | Where-Object { $_.ProviderName -match 'WPDClassInstaller|Smartcard-Server' }).Count
            if (($ev.Count - $noise) -gt 60) { WARN 'عدد كبير من أخطاء النظام هذا الأسبوع' }
            elseif ($noise -gt 0) { NOTE ("منها " + $noise + " من محاولات تعريف الجوالات/الدونغلات — غالباً غير مؤثرة") }
        }
    } catch { NOTE 'سجل الأحداث: تعذّرت القراءة' }
    try {
        $bs = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 41, 1001, 6008; StartTime = (Get-Date).AddDays(-14) } -ErrorAction Stop)
        if ($bs.Count -gt 0) {
            Say '  انطفاء مفاجئ / شاشة زرقاء خلال 14 يوم:'
            foreach ($b in ($bs | Select-Object -First 5)) { Say ("           " + $b.TimeCreated.ToString('yyyy-MM-dd HH:mm') + "  id " + $b.Id + "  " + $b.ProviderName) }
            if ($bs.Count -gt 2) { WARN 'الانطفاء المفاجئ متكرر — افحص مزوّد الطاقة والرام' } else { NOTE 'مرة أو مرتين: غالباً انقطاع كهرباء' }
        }
    } catch { }

    if (Stopping) { return }
    Head 'خدمات الدونغلات والجوالات'
    foreach ($s in @(@{ n = 'SCardSvr'; d = 'smart card - dongles'; must = $true }, @{ n = 'ScDeviceEnum'; d = 'smart card device enum'; must = $false }, @{ n = 'WpdBusEnum'; d = 'portable devices (MTP)'; must = $false })) {
        try {
            $sv = Get-Service -Name $s.n -ErrorAction Stop
            if ($sv.Status -eq 'Running') { OK ($s.n.PadRight(14) + $s.d + "  - running") }
            elseif ($sv.StartType -eq 'Disabled') { WARN ($s.n.PadRight(14) + $s.d + "  - DISABLED") }
            elseif (-not $s.must) { OK ($s.n.PadRight(14) + $s.d + "  - idle (تشتغل لحالها عند التوصيل)") }
            else { WARN ($s.n.PadRight(14) + $s.d + "  - " + $sv.Status) }
        } catch { WARN ($s.n + ' غير موجودة') }
    }

    Head 'USB'
    try {
        $n = 0; $tot = 0
        Get-CimInstance MSPower_DeviceEnable -Namespace root\wmi -ErrorAction SilentlyContinue | ForEach-Object { if ($_.InstanceName -match 'USB') { $tot++; if ($_.Enable -eq $false) { $n++ } } }
        if ($tot -gt 0) { if ($n -eq $tot) { OK ("توفير الطاقة مطفي على كل الهابات (" + $tot + ")") } else { WARN ("توفير الطاقة شغّال على " + ($tot - $n) + " من " + $tot + " هاب — ممكن يقطع الجوال بنص التفليش") } }
        $ss = (Run-Exe 'powercfg.exe' '/q SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226' -Quiet -TimeoutSec 30).Lines -join ' '
        if ($ss -match 'Current AC Power Setting Index:\s*0x00000000') { OK 'USB selective suspend مطفي' } else { WARN 'USB selective suspend ربما شغّال' }
    } catch { }

    Head 'الأمان'
    try {
        $mp = Get-MpComputerStatus -ErrorAction Stop
        if ($mp.RealTimeProtectionEnabled) { OK 'حماية Defender الفورية شغّالة (صح — لا تطفيها)' } else { BAD 'حماية Defender الفورية مطفية' }
        Say ("  definitions age : " + $mp.AntivirusSignatureAge + " day(s)")
        if ($mp.AntivirusSignatureAge -gt 7) { WARN 'تعريفات الفيروسات أقدم من أسبوع' }
        $ex = @((Get-MpPreference -ErrorAction Stop).ExclusionPath)
        Say ("  folder exclusions : " + $ex.Count)
        foreach ($e in $ex) { Say ("           " + $e) 'dim' }
        foreach ($b in @($ex | Where-Object { $_ -match '^[A-Za-z]:\\?$' -or $_ -match '^[A-Za-z]:\\Program Files( \(x86\))?\\?$' -or $_ -match '^[A-Za-z]:\\Windows\\?$' -or $_ -match '\\Users\\?$' })) {
            BAD ("استثناء واسع جداً: " + $b + "  — يخفي كل البرامج فيه عن Defender")
        }
    } catch { NOTE 'Defender: تعذّرت القراءة' }

    Head 'برامج بدء التشغيل'
    try {
        $st = @(Get-CimInstance Win32_StartupCommand)
        Say ("  " + $st.Count + " startup entries")
        foreach ($s in $st) { Say ("           " + $s.Name + "   [" + $s.Location + "]") 'dim' }
        if ($st.Count -gt 14) { WARN 'برامج بدء تشغيل كثيرة' }
    } catch { }

    Head 'إعدادات الفلاش والسرعة'
    $hv = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' -Name Enabled -ErrorAction SilentlyContinue).Enabled
    $fs = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -ErrorAction SilentlyContinue).HiberbootEnabled
    $so = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig
    $wu = (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -Name ExcludeWUDriversInQualityUpdate -ErrorAction SilentlyContinue).ExcludeWUDriversInQualityUpdate
    if ($hv -eq 0) { OK 'Memory Integrity مطفي' } else { WARN 'Memory Integrity غير مطفي' }
    if ($fs -eq 0) { OK 'Fast Startup مطفي' } else { WARN 'Fast Startup شغّال — يترك الـ USB نص نايم' }
    if ($so -eq 0 -and $wu -eq 1) { OK 'ويندوز أبديت ممنوع من استبدال التعاريف' } else { WARN 'منع استبدال التعاريف غير مكتمل — شغّل «إعدادات الفلاش»' }
    $plan = (Run-Exe 'powercfg.exe' '/getactivescheme' -Quiet -TimeoutSec 30).Lines -join ''
    Say ("  power plan : " + $plan.Trim()) 'dim'
    if ($plan -notmatch '8c5e7fda') { WARN 'خطة الطاقة ليست High performance' }

    Head 'المحطة'
    OK ("مكان المحطة: " + $Root)
    if ($Ctx.IsExe) { OK ("تعمل كنسخة EXE: " + $Ctx.AppPath) } else { OK ("تعمل كسكربت: " + $Ctx.AppPath) }
    $wt = Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue
    if ($wt) {
        $arg = ($wt.Actions | Select-Object -First 1)
        $wtt = Get-WatcherTarget
        if (-not $wtt.Exists) { WARN ('حارس MTP مربوط بمكان غير موجود (' + $wtt.Path + ') — الأداة بتعيد ربطه تلقائياً عند الفتح') }
        elseif ($wtt.State -ne 'Running') { WARN ('حارس MTP مركّب لكنه متوقف (' + $wtt.State + ')') }
        else { OK 'حارس MTP شغّال' }
    } else { NOTE 'حارس MTP غير مركّب' }

    Head 'تحديثات البرامج المنتظرة'
    $wg = Get-Winget
    if ($wg) {
        $r = Run-Exe $wg 'upgrade --include-unknown --disable-interactivity --accept-source-agreements' -Quiet -TimeoutSec 180
        foreach ($l in ($r.Lines | Select-Object -Last 25)) { Say ("           " + $l) 'dim' }
    } else { WARN 'winget غير مثبّت' }

    Summary
    Save-Report 'FULL-CHECK-REPORT.txt'
}

function Get-HardwareProfile {
    $p = [ordered]@{}
    try { $bb = Get-CimInstance Win32_BaseBoard -ErrorAction Stop; $p.BoardVendor = "$($bb.Manufacturer)"; $p.BoardModel = "$($bb.Product)"; $p.BoardRev = "$($bb.Version)" } catch { }
    try { $p.Bios = (Get-CimInstance Win32_BIOS -ErrorAction Stop).SMBIOSBIOSVersion } catch { }
    try { $p.Cpu = (Get-CimInstance Win32_Processor -ErrorAction Stop | Select-Object -First 1).Name.Trim() } catch { }
    try { $p.Gpus = @(Get-CimInstance Win32_VideoController -ErrorAction Stop | Select-Object Name, DriverVersion) } catch { $p.Gpus = @() }
    return $p
}
function Get-DriverAdvice($P) {
    $a = New-Object System.Collections.Generic.List[string]
    $vendor = "$($P.BoardVendor)"; $model = "$($P.BoardModel)" -replace '-CF$', ''
    if ($vendor -match 'Gigabyte') { $a.Add("اللوحة الأم : gigabyte.com ← ابحث '$model' (BIOS '$($P.Bios)')") }
    elseif ($vendor -match 'ASUS') { $a.Add("اللوحة الأم : asus.com ← $model") }
    elseif ($vendor -match 'MSI') { $a.Add("اللوحة الأم : msi.com ← $model") }
    elseif ($vendor -match 'ASRock') { $a.Add("اللوحة الأم : asrock.com ← $model") }
    else { $a.Add("اللوحة الأم : موقع $vendor ← $model") }
    if ("$($P.Cpu)" -match 'Ryzen|Athlon|AMD') { $a.Add('الشيبست    : amd.com ← chipset drivers حسب السوكيت') }
    elseif ("$($P.Cpu)" -match 'Intel') { $a.Add('الشيبست    : intel.com ← Chipset Device Software') }
    foreach ($g in $P.Gpus) {
        $n = "$($g.Name)"
        if ($n -match 'RX 4\d\d|RX 5\d\d|Polaris|Vega|R9 3\d\d') { $a.Add("كرت الشاشة : '$n' من فئة Polaris/Vega — استعمل فرع Adrenalin الخاص بـ Polaris and Vega فقط") }
        elseif ($n -match 'RX 6\d\d\d|RX 7\d\d\d|RX 9\d\d\d') { $a.Add("كرت الشاشة : '$n' على فرع Adrenalin الحالي") }
        elseif ($n -match 'GeForce|NVIDIA|RTX|GTX') { $a.Add("كرت الشاشة : '$n' — تعريف nvidia.com") }
    }
    $a.Add("BIOS        : '$($P.Bios)' — لا تحدّثه بدون سبب")
    return $a
}
function T-Hardware {
    Start-Report 'HARDWARE REPORT'
    Head 'تقرير العتاد والتعاريف'
    $P = Get-HardwareProfile
    Say ("  Board   : " + $P.BoardVendor + " " + $P.BoardModel + "   rev '" + $P.BoardRev + "'")
    Say ("  BIOS    : " + $P.Bios)
    Say ("  CPU     : " + $P.Cpu)
    foreach ($g in $P.Gpus) { Say ("  GPU     : " + $g.Name + "   driver " + $g.DriverVersion) }
    try { $cs = Get-CimInstance Win32_ComputerSystem; Say ("  RAM     : " + [math]::Round($cs.TotalPhysicalMemory / 1GB, 1) + " GB") } catch { }
    Head 'توصيات مبنية على العتاد المكتشف'
    foreach ($line in (Get-DriverAdvice $P)) { Say ("  " + $line) }
    Save-Report 'Hardware-Report.txt'
}

function T-Yellow {
    Start-Report 'YELLOW MARK SCAN'
    Head 'فحص الأجهزة بعلامة صفراء'
    try {
        $bad = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.ConfigManagerErrorCode -ne 0 })
        if ($bad.Count -eq 0) { OK 'لا يوجد أي جهاز فيه مشكلة — مدير الأجهزة نظيف'; Save-Report 'YELLOW-REPORT.txt'; return }
        WARN ($bad.Count.ToString() + " جهاز فيه مشكلة:")
        foreach ($b in $bad) {
            $c = $b.ConfigManagerErrorCode
            $m = switch ($c) { 1 { 'غير مضبوط' } 10 { 'لا يقلع' } 18 { 'أعد تثبيت التعريف' } 19 { 'إعدادات الريجستري تالفة' } 22 { 'معطّل' } 28 { 'لا يوجد تعريف' } 31 { 'ويندوز لا يستطيع تحميل التعريف' } 37 { 'التعريف فشل' } 43 { 'ويندوز أوقفه — عطل تعريف/عتاد' } 45 { 'غير موصول الآن' } default { "code $c" } }
            $fix = switch ($c) { 28 { 'ثبّت تعريف الشركة (صفحة: الجوال ← التعاريف والاتصال)' } 19 { 'استعمل «إصلاح MTP والحارس» أو احذف الجهاز مع التعريف وأعد التوصيل' } 43 { 'بدّل الكابل/المنفذ، ثم أعد تثبيت التعريف' } 10 { 'أعد تثبيت التعريف أو بدّل المنفذ' } default { '' } }
            $mode = Phone-Mode $b.DeviceID
            Say ''
            Say ("   - " + $b.Name) 'warn'
            Say ("     الحالة : [" + $c + "] " + $m)
            if ($mode) { Say ("     الجهاز : " + $mode) }
            Say ("     id     : " + $b.DeviceID) 'dim'
            if ($fix) { Say ("     الحل   : " + $fix) 'ok' }
        }
    } catch { BAD $_.Exception.Message }
    Save-Report 'YELLOW-REPORT.txt'
}

function T-Usb {
    Start-Report 'USB REPORT'
    Head 'تشخيص USB'
    Say 'المتحكمات:'
    foreach ($c in (Get-PnpDevice -Class USB -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'Host Controller' })) { Say ("  [" + $c.Status + "] " + $c.FriendlyName) }
    Say ''; Say 'الهابات:'
    foreach ($h in (Get-PnpDevice -Class USB -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'Hub' })) {
        if ($h.InstanceId -match 'VID_') { Say ("  [" + $h.Status + "] " + $h.FriendlyName + "   <-- هاب خارجي " + $h.InstanceId) 'warn' } else { Say ("  [" + $h.Status + "] " + $h.FriendlyName) }
    }
    Say ''; Say 'توفير الطاقة لكل هاب (False = ممتاز):'
    Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction SilentlyContinue | ForEach-Object { if ($_.InstanceName -match 'USB') { Say ("  " + $_.Enable + "   " + $_.InstanceName) $(if ($_.Enable) { 'warn' } else { 'dim' }) } }
    Say ''; Say 'قارئات البطاقات الذكية (الدونغلات):'
    $sc = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.Class -match 'SmartCard' })
    if ($sc.Count) { foreach ($s in $sc) { Say ("  [" + $s.Status + "] " + $s.FriendlyName) } } else { NOTE 'لا يوجد دونغل موصول الآن' }
    $ghosts = @(Get-PnpDevice -Class USB -ErrorAction SilentlyContinue | Where-Object { $_.Present -eq $false })
    Say ''; Say ("مداخل USB وهمية (أجهزة مفصولة): " + $ghosts.Count)
    if ($ghosts.Count -gt 0) {
        foreach ($g in $ghosts) { [void](Run-Exe 'pnputil.exe' ("/remove-device `"" + $g.InstanceId + "`"") -Quiet -TimeoutSec 30) }
        OK 'انمسحت — أعد توصيل أجهزتك ويندوز بيبنيها نظيفة'
    }
    [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 60)
    Save-Report 'USB-Report.txt'
}

function T-Ports {
    Head 'مراقب المنافذ الحي — 3 دقائق'
    Say '  1) وصّل فلاشة/جوال بمنفذ أمامي، انتظر 4 ثواني، افصله'
    Say '  2) نفس الشي بمنفذ خلفي'
    Say '  لا شي ظهر = لا تماس  ·  ظهر واختفى = هبوط طاقة  ·  ظهر وضلّ = المنفذ سليم' 'dim'
    function Snap { $h = @{}; Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -match '^USB\\|^USBSTOR\\' } | ForEach-Object { $h[$_.DeviceID] = $_.Name }; return $h }
    $prev = Snap; $end = (Get-Date).AddMinutes(3); $seen = 0
    while ((Get-Date) -lt $end -and -not (Stopping)) {
        Start-Sleep -Milliseconds 800
        $now = Snap
        foreach ($k in $now.Keys) { if (-not $prev.ContainsKey($k)) { $m = Phone-Mode $k; Say ("  " + (Get-Date -Format 'HH:mm:ss') + "  + وصل    " + $now[$k] + $(if ($m) { "   [" + $m + "]" } else { '' })) 'ok'; $seen++ } }
        foreach ($k in $prev.Keys) { if (-not $now.ContainsKey($k)) { Say ("  " + (Get-Date -Format 'HH:mm:ss') + "  - انفصل  " + $prev[$k]) 'warn'; $seen++ } }
        $prev = $now
        Prog ("المراقبة شغّالة… باقي " + [math]::Max(0, [math]::Round(($end - (Get-Date)).TotalSeconds)) + " ثانية")
    }
    if ($seen -eq 0) { WARN 'ما انكشف ولا حدث USB — إذا وصّلت شي بالمنفذ الأمامي فهو بدون تماس (كابل/دبابيس)' }
    Prog ''
}

function T-Security {
    Start-Report 'SECURITY REPORT'
    Head 'فحص أمني'
    $st = Get-MpComputerStatus -ErrorAction SilentlyContinue
    if ($st) {
        if ($st.RealTimeProtectionEnabled) { OK 'الحماية الفورية شغّالة' } else { BAD 'الحماية الفورية مطفية' }
        Say ("  signatures : " + $st.AntivirusSignatureVersion + "   age " + $st.AntivirusSignatureAge + " day(s)")
        Say ("  last quick : " + $st.QuickScanEndTime)
    } else { WARN 'Defender غير متاح (في برنامج حماية تاني؟)' }
    Say ''; Say 'تحديث التعريفات...' 'h'
    try { Update-MpSignature -ErrorAction Stop; OK 'التعريفات تحدّثت' } catch { WARN 'تعذّر التحديث (انترنت؟)' }
    if (Stopping) { return }
    Say 'فحص سريع (Quick Scan) — ممكن ياخد دقائق...' 'h'
    try { Start-MpScan -ScanType QuickScan -ErrorAction Stop; OK 'انتهى الفحص' } catch { WARN 'خطأ بالفحص' }
    Say ''; Say 'سجل التهديدات:' 'h'
    $th = Get-MpThreatDetection -ErrorAction SilentlyContinue | Sort-Object InitialDetectionTime -Descending | Select-Object -First 15
    if ($th) { foreach ($t in $th) { Say ("  [" + $t.InitialDetectionTime + "] " + ($t.Resources -join '; ')) 'warn' } } else { OK 'لا تهديدات مسجّلة' }
    Say ''; Say 'مداخل بدء التشغيل المشبوهة:' 'h'
    $hit = 0
    foreach ($k in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run')) {
        $pp = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue
        if ($pp) { $pp.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' } | ForEach-Object {
            if ("$($_.Value)" -match '\\Temp\\|\\Users\\Public\\|\.vbs|\.js"?$') { BAD ($_.Name + " = " + $_.Value + "   ← مكان مشبوه"); $hit++ } } }
    }
    if ($hit -eq 0) { OK 'لا شي مشبوه' }
    Say ''; Say 'مهام مجدولة من مجلدات قابلة للكتابة:' 'h'
    $h2 = 0
    Get-ScheduledTask -ErrorAction SilentlyContinue | ForEach-Object { $tk = $_; foreach ($a in $tk.Actions) { if ("$($a.Execute)" -match '\\Temp\\|\\AppData\\|\\Users\\Public\\|\\Downloads\\') { WARN ($tk.TaskName + "  ->  " + $a.Execute); $h2++ } } }
    if ($h2 -eq 0) { OK 'لا يوجد' }
    Say ''; Say 'ملف hosts:' 'h'
    $hf = Get-Content "$env:SystemRoot\System32\drivers\etc\hosts" -ErrorAction SilentlyContinue | Where-Object { $_ -match '^\s*[0-9]' }
    if ($hf) { foreach ($l in $hf) { WARN $l }; NOTE 'مداخل hosts ممكن تحوّل سيرفرات التراخيص' } else { OK 'نظيف' }
    Summary
    Save-Report 'Security-Report.txt'
}

function T-Disk {
    Start-Report 'DISK HEALTH'
    Head 'صحة الأقراص'
    try {
        foreach ($p in (Get-PhysicalDisk -ErrorAction Stop)) {
            $c = $p | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue
            $line = "  " + $p.FriendlyName + "  |  " + $p.MediaType + "  |  " + [math]::Round($p.Size / 1GB) + " GB  |  " + $p.HealthStatus
            if ($p.HealthStatus -eq 'Healthy') { OK $line } else { BAD $line }
            if ($c) { NOTE ("temp " + $c.Temperature + "C · power-on " + $c.PowerOnHours + " h · read errors " + $c.ReadErrorsTotal + " · wear " + $c.Wear + "%") }
        }
    } catch { WARN 'تعذّرت قراءة الأقراص' }
    if (Stopping) { return }
    Head ("فحص نظام الملفات على " + $env:SystemDrive + " (قراءة فقط، بدون ريستارت)")
    $r = Run-Exe 'chkdsk.exe' ($env:SystemDrive + ' /scan') -TimeoutSec 2400
    if (($r.Lines -join ' ') -match 'no problems|found no problems|No further action') { OK 'نظام الملفات سليم' } elseif (-not $r.Stopped) { WARN 'chkdsk أبلغ عن ملاحظات — راجع السطور أعلاه' }
    Save-Report 'Disk-Report.txt'
}

function T-Battery {
    Head 'تقرير البطارية'
    $b = @(Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue)
    if ($b.Count -eq 0) { OK 'جهاز مكتبي — لا يوجد بطارية'; return }
    $f = Join-Path $LogDir ("Battery-Report_" + (Get-Date -Format 'yyyy-MM-dd') + ".html")
    $r = Run-Exe 'powercfg.exe' ("/batteryreport /output `"" + $f + "`"") -Quiet -TimeoutSec 60
    if (Test-Path $f) { OK ("التقرير جاهز: " + $f); NOTE 'قارن Design Capacity مع Full Charge Capacity لتعرف نسبة الاهتراء'; Emit 'open' $f } else { BAD 'تعذّر إنشاء التقرير' }
}

function T-Net {
    Start-Report 'NETWORK CHECK'
    Head 'فحص الشبكة والانترنت'
    try {
        foreach ($a in (Get-NetAdapter -ErrorAction Stop | Where-Object { $_.Status -eq 'Up' })) { OK ($a.Name + "  —  " + $a.InterfaceDescription + "  (" + $a.LinkSpeed + ")") }
        $cfg = Get-NetIPConfiguration -ErrorAction Stop | Where-Object { $_.IPv4DefaultGateway } | Select-Object -First 1
        if ($cfg) {
            Say ("  IP      : " + ($cfg.IPv4Address.IPAddress -join ', '))
            Say ("  Gateway : " + $cfg.IPv4DefaultGateway.NextHop)
            Say ("  DNS     : " + ($cfg.DNSServer.ServerAddresses -join ', '))
            if (Test-Connection $cfg.IPv4DefaultGateway.NextHop -Count 2 -Quiet) { OK 'الراوتر يرد' } else { BAD 'الراوتر لا يرد — مشكلة كابل/واي فاي' }
        } else { BAD 'لا يوجد Gateway — الجهاز غير متصل بشبكة' }
    } catch { WARN $_.Exception.Message }
    if (Test-Connection 8.8.8.8 -Count 2 -Quiet) { OK 'الانترنت واصل (8.8.8.8)' } else { BAD 'لا انترنت (8.8.8.8 لا يرد)' }
    try { [void][System.Net.Dns]::GetHostAddresses('www.google.com'); OK 'DNS شغّال' } catch { BAD 'DNS لا يحل الأسماء — جرّب «إصلاح الشبكة»' }
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
        $w = Invoke-WebRequest 'https://www.microsoft.com' -UseBasicParsing -Method Head -TimeoutSec 10 -ErrorAction Stop
        OK ('HTTPS شغّال (' + $w.StatusCode + ')')
        $srv = [datetime]::Parse($w.Headers['Date']).ToUniversalTime()
        $diff = [math]::Round(((Get-Date).ToUniversalTime() - $srv).TotalSeconds)
        if ([math]::Abs($diff) -lt 120) { OK ("ساعة الجهاز مضبوطة (فرق " + $diff + " ثانية)") } else { BAD ("ساعة الجهاز منحرفة " + $diff + " ثانية — أشهر سبب لفشل تراخيص الأدوات ← «ضبط الوقت»") }
    } catch { WARN ('HTTPS: ' + $_.Exception.Message) }
    Summary
    Save-Report 'Network-Report.txt'
}

# ==================================================================
#  PC  -  REPAIR
# ==================================================================
function T-FixNow {
    Head 'إصلاح المشاكل الشائعة'
    Say '[1] قفل تعريف TR Tools (libusb) كي لا يستبدله أي تحديث' 'h'
    $wg = Get-Winget
    if ($wg) {
        $r = Run-Exe $wg 'pin add --id mcuee.libusb-win32 --blocking --disable-interactivity --accept-source-agreements' -Quiet -TimeoutSec 120
        if ($r.Code -eq 0 -or ($r.Lines -join ' ') -match 'already|exists') { OK 'mcuee.libusb-win32 مقفول' } elseif (($r.Lines -join ' ') -match 'No package|not installed|No installed') { NOTE 'libusb غير مثبّت عبر winget' } else { WARN ('winget pin: ' + ($r.Lines -join ' ')) }
    } else { BAD 'winget غير موجود' }

    Say '[2] إطفاء توفير الطاقة على كل هابات USB' 'h'
    try {
        $n = 0; $tot = 0
        Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction Stop | ForEach-Object { if ($_.InstanceName -match 'USB') { $tot++; if ($_.Enable -ne $false) { try { Set-CimInstance -InputObject $_ -Property @{ Enable = $false } -ErrorAction Stop; $n++ } catch { } } } }
        OK ("انطفى على " + $n + " هاب (من " + $tot + ")")
    } catch { BAD $_.Exception.Message }

    Say '[3] خدمات الدونغلات والجوالات' 'h'
    foreach ($s in 'SCardSvr', 'ScDeviceEnum', 'WpdBusEnum') {
        $sv = Get-Service -Name $s -ErrorAction SilentlyContinue
        if ($sv) { Set-Service -Name $s -StartupType Automatic -ErrorAction SilentlyContinue; if ($sv.Status -ne 'Running') { Start-Service -Name $s -ErrorAction SilentlyContinue }; OK ($s + ' : ' + (Get-Service -Name $s).Status) }
    }

    Say '[4] مسح تعاريف الجوالات العالقة (أجهزة غير موصولة فقط)' 'h'
    $removed = 0
    foreach ($d in @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VID_(2717|04E8|12D1|22D9|2D95|0E8D|05C6|1782)' -and $_.Status -ne 'OK' -and $_.Present -eq $false })) {
        $r = Run-Exe 'pnputil.exe' ("/remove-device `"" + $d.InstanceId + "`"") -Quiet -TimeoutSec 30
        if ($r.Code -eq 0) { $removed++ }
    }
    OK ("انمسح " + $removed + " مدخل عالق")

    Say '[5] تحديث خدمة Apple Mobile Device' 'h'
    if ($wg) {
        $r = Run-Exe $wg 'upgrade --id Apple.AppleMobileDeviceSupport --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity' -Quiet -TimeoutSec 900
        if ($r.Code -eq 0) { OK 'تحدّثت' } elseif (($r.Lines -join ' ') -match 'No available upgrade|No applicable|No installed') { OK 'محدّثة أصلاً (أو غير مثبّتة)' } else { NOTE ('winget: ' + (($r.Lines | Select-Object -Last 1) -join '')) }
    }
    Say ''; OK 'تم. شغّل «فحص شامل» للتأكد.'
}

function T-Repair {
    Head 'إصلاح ملفات ويندوز  (DISM + SFC)'
    Say '  DISM بيتوقف تلقائياً إذا تجاوز 30 دقيقة (ما رح يعلّق متل قبل)' 'dim'
    Say '[1/3] DISM /RestoreHealth' 'h'
    $d = Run-Exe 'dism.exe' '/Online /Cleanup-Image /RestoreHealth' -TimeoutSec 1800
    if (($d.Lines -join ' ') -match 'completed successfully|operation completed') { OK 'DISM انتهى بنجاح' }
    elseif ($d.TimedOut) { WARN 'DISM علّق — غالباً ويندوز أبديت خربان: شغّل «تصفير ويندوز أبديت» ثم أعد المحاولة' }
    elseif (-not $d.Stopped) { WARN 'DISM انتهى بملاحظات' }
    if (Stopping) { return }
    Say '[2/3] SFC /scannow' 'h'
    $s = Run-Exe 'sfc.exe' '/scannow' -Unicode -TimeoutSec 2700
    $txt = $s.Lines -join ' '
    if ($txt -match 'did not find any integrity violations') { OK 'ملفات النظام سليمة' }
    elseif ($txt -match 'successfully repaired') { OK 'انصلحت ملفات تالفة — أعد التشغيل' }
    elseif ($txt -match 'unable to fix') { WARN 'في ملفات ما انصلحت — راجع CBS.log' }
    if (Stopping) { return }
    Say '[3/3] فحص القرص (قراءة فقط)' 'h'
    $c = Run-Exe 'chkdsk.exe' ($env:SystemDrive + ' /scan') -Quiet -TimeoutSec 2400
    if (($c.Lines -join ' ') -match 'no problems|No further action') { OK 'نظام الملفات سليم' } else { NOTE (($c.Lines | Select-Object -Last 3) -join ' | ') }
}

function T-WUReset {
    Head 'تصفير ويندوز أبديت  (سريع وآمن)'
    $svc = 'wuauserv', 'bits', 'cryptsvc', 'msiserver'
    foreach ($s in $svc) { try { Stop-Service $s -Force -ErrorAction Stop; OK ("أوقف " + $s) } catch { NOTE ("كانت واقفة: " + $s) } }
    foreach ($p in "$env:SystemRoot\SoftwareDistribution", "$env:SystemRoot\System32\catroot2") {
        $bak = $p + '.alyman-old'
        try {
            if (Test-Path $bak) { Remove-Item $bak -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path $p) { Rename-Item $p $bak -ErrorAction Stop; OK ((Split-Path $p -Leaf) + " ← ويندوز بيبنيه من جديد") }
        } catch { BAD ((Split-Path $p -Leaf) + " : " + $_.Exception.Message) }
    }
    foreach ($s in $svc) { try { Start-Service $s -ErrorAction Stop; OK ("شغّل " + $s) } catch { } }
    Say ''; Say '  أعد تشغيل الكمبيوتر ثم: الإعدادات ← Windows Update ← Check for updates' 'warn'
}

function T-NetReset {
    Head 'إصلاح الشبكة'
    foreach ($c in @(@('ipconfig.exe', '/flushdns', 'مسح كاش DNS'), @('netsh.exe', 'winsock reset', 'Winsock'), @('netsh.exe', 'int ip reset', 'TCP/IP'), @('netsh.exe', 'winhttp reset proxy', 'البروكسي'))) {
        $r = Run-Exe $c[0] $c[1] -Quiet -TimeoutSec 60
        if ($r.Code -eq 0) { OK $c[2] } else { WARN ($c[2] + ' (رمز ' + $r.Code + ')') }
    }
    Say ''; Say '  أعد تشغيل الكمبيوتر ليكتمل الإصلاح' 'warn'
}

function T-TimeSync {
    Head 'ضبط الوقت والتاريخ'
    Say ("  الوقت الحالي: " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + "   المنطقة: " + (Get-TimeZone).Id)
    Set-Service w32time -StartupType Automatic -ErrorAction SilentlyContinue
    Start-Service w32time -ErrorAction SilentlyContinue
    [void](Run-Exe 'w32tm.exe' '/config /manualpeerlist:"time.windows.com,0x9 pool.ntp.org,0x9" /syncfromflags:manual /update' -Quiet -TimeoutSec 60)
    $r = Run-Exe 'w32tm.exe' '/resync /force' -Quiet -TimeoutSec 60
    if ($r.Code -eq 0) { OK ("تمت المزامنة — الوقت الآن " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) } else { WARN ('المزامنة فشلت: ' + ($r.Lines -join ' ')) }
    NOTE 'تراخيص Chimera/DFT/EFT تفشل إذا الوقت منحرف دقائق'
}

function T-Spooler {
    Head 'تصفير طابور الطباعة'
    Stop-Service Spooler -Force -ErrorAction SilentlyContinue
    $n = @(Get-ChildItem "$env:SystemRoot\System32\spool\PRINTERS" -ErrorAction SilentlyContinue).Count
    Remove-Item "$env:SystemRoot\System32\spool\PRINTERS\*" -Force -ErrorAction SilentlyContinue
    Start-Service Spooler -ErrorAction SilentlyContinue
    OK ("انمسح " + $n + " ملف عالق — الطابعة جاهزة")
}

function T-IconCache {
    Head 'إعادة بناء كاش الأيقونات والصور المصغّرة'
    Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    $n = 0
    foreach ($f in @(Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Explorer') -Filter '*cache_*.db' -Force -ErrorAction SilentlyContinue) + @(Get-Item (Join-Path $env:LOCALAPPDATA 'IconCache.db') -Force -ErrorAction SilentlyContinue)) {
        if ($f) { Remove-Item $f.FullName -Force -ErrorAction SilentlyContinue; $n++ }
    }
    Start-Process explorer.exe
    OK ("انمسح " + $n + " ملف كاش — الأيقونات رح تنبني من جديد")
}

# ==================================================================
#  PC  -  OPTIMISE
# ==================================================================
function T-Flash {
    Head 'إعدادات ويندوز الخاصة بالتفليش'
    [void](SetReg 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' 'SearchOrderConfig' 0)
    [void](SetReg 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' 'ExcludeWUDriversInQualityUpdate' 1)
    OK 'ويندوز أبديت ممنوع من استبدال تعاريف الجوالات'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' 'HiberbootEnabled' 0); OK 'Fast Startup مطفي'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' 'Enabled' 0); OK 'Memory Integrity مطفي'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' 'LongPathsEnabled' 1)
    [void](SetReg 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'HideFileExt' 0)
    [void](SetReg 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'Hidden' 1)
    OK 'المسارات الطويلة + إظهار الامتدادات والملفات المخفية'
    foreach ($a in @('-setactive SCHEME_MIN', '-change -standby-timeout-ac 0', '-change -disk-timeout-ac 0', '/SETACVALUEINDEX SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0', '/SETACTIVE SCHEME_CURRENT')) { [void](Run-Exe 'powercfg.exe' $a -Quiet -TimeoutSec 30) }
    OK 'خطة High performance + USB Selective Suspend مطفي'
    $n = 0; $tot = 0
    Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction SilentlyContinue | ForEach-Object { if ($_.InstanceName -match 'USB') { $tot++; if ($_.Enable -ne $false) { try { Set-CimInstance -InputObject $_ -Property @{ Enable = $false } -ErrorAction Stop; $n++ } catch { } } } }
    OK ("توفير طاقة USB مطفي على " + $n + " من " + $tot + " هاب")
    try {
        $net35 = Get-WindowsOptionalFeature -Online -FeatureName NetFx3 -ErrorAction Stop
        if ($net35.State -ne 'Enabled') { Say '  تفعيل .NET 3.5 (ممكن ياخد دقائق)...' 'dim'; Enable-WindowsOptionalFeature -Online -FeatureName NetFx3 -All -NoRestart -ErrorAction Stop | Out-Null }
        OK '.NET Framework 3.5 مفعّل'
    } catch { WARN '.NET 3.5 — فعّله يدوياً من Windows Features' }
    foreach ($s in 'SCardSvr', 'ScDeviceEnum', 'WpdBusEnum') { if (Get-Service -Name $s -ErrorAction SilentlyContinue) { Set-Service -Name $s -StartupType Automatic -ErrorAction SilentlyContinue; Start-Service -Name $s -ErrorAction SilentlyContinue } }
    OK 'خدمات الدونغلات والجوالات شغّالة'
    $added = 0
    foreach ($p in @($Root, "${env:ProgramFiles}\ChimeraTool", "${env:ProgramFiles(x86)}\ChimeraTool", "${env:ProgramFiles(x86)}\DFT Pro", "${env:ProgramFiles(x86)}\EFT Dongle", "${env:ProgramFiles(x86)}\TR Tools")) {
        if (Test-Path $p) { try { Add-MpPreference -ExclusionPath $p -ErrorAction Stop; $added++ } catch { } }
    }
    OK ("استثناءات Defender لمجلدات الأدوات فقط: " + $added + "  (الحماية نفسها شغّالة)")
    foreach ($f in 'Drivers\Qualcomm', 'Drivers\MediaTek', 'Drivers\Unisoc-SPD', 'Drivers\Samsung', 'Drivers\Xiaomi', 'Drivers\Google-ADB', 'Drivers\Apple', 'Drivers\Dongle', 'Firmware\Samsung', 'Firmware\Xiaomi', 'Firmware\MTK', 'Firmware\Other', 'Backups\IMEI-NVRAM', 'Backups\EFS', 'Backups\Customer', 'Backups\Drivers', 'Logs', 'Portable', 'Docs') {
        New-Item -ItemType Directory -Path (Join-Path $Root $f) -Force | Out-Null
    }
    OK ("شجرة مجلدات المحطة جاهزة: " + $Root)
    NOTE 'بعض الإعدادات تحتاج إعادة تشغيل'
}

function T-Win11 {
    Head 'تحسين ويندوز 11'
    Say '[1/5] VBS / عزل النواة' 'h'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard' 'EnableVirtualizationBasedSecurity' 0)
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard' 'RequirePlatformSecurityFeatures' 0)
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' 'Enabled' 0)
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\CredentialGuard' 'Enabled' 0)
    [void](Run-Exe 'bcdedit.exe' '/set hypervisorlaunchtype off' -Quiet -TimeoutSec 30)
    OK 'VBS + Memory Integrity + Credential Guard مطفية (تحتاج ريستارت)'
    Say '[2/5] إضافات ويندوز 11' 'h'
    [void](SetReg 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' 'AllowNewsAndInterests' 0)
    [void](SetReg 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' 'TurnOffWindowsCopilot' 1)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' 'EnableTransparency' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'TaskbarDa' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'TaskbarMn' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager' 'SubscribedContent-338388Enabled' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager' 'SilentInstalledAppsEnabled' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' 'VisualFXSetting' 2)
    OK 'Widgets، Copilot، Chat، الشفافية، التطبيقات المقترحة: مطفية'
    Say '[3/5] خدمات التتبع' 'h'
    foreach ($sv in 'DiagTrack', 'dmwappushservice', 'RetailDemo', 'MapsBroker', 'WalletService') {
        if (Get-Service -Name $sv -ErrorAction SilentlyContinue) { Stop-Service $sv -Force -ErrorAction SilentlyContinue; Set-Service $sv -StartupType Disabled -ErrorAction SilentlyContinue }
    }
    OK 'التتبع/العرض/الخرائط مطفية  (Defender، Update، الطباعة، الصوت، USB بدون لمس)'
    Say '[4/5] تنظيف مخزن المكوّنات' 'h'
    [void](Run-Exe 'dism.exe' '/Online /Cleanup-Image /StartComponentCleanup /Quiet' -Quiet -TimeoutSec 1800)
    OK 'انتهى'
    if (Test-Path (Join-Path $env:SystemDrive 'Windows.old')) { NOTE 'يوجد Windows.old — احذفه من «حذف Windows.old» إذا ما بدك ترجع لويندوز القديم' }
    Say '[5/5] إعادة تطبيق إعدادات التفليش' 'h'
    T-Flash
    Say ''; Say '  أعد تشغيل الكمبيوتر الآن' 'warn'
}

function T-WinOld {
    Head 'حذف Windows.old'
    $w = Join-Path $env:SystemDrive 'Windows.old'
    if (-not (Test-Path $w)) { OK 'لا يوجد Windows.old'; return }
    [void](Run-Exe 'takeown.exe' ("/F `"" + $w + "`" /R /A /D Y") -Quiet -TimeoutSec 1200)
    [void](Run-Exe 'icacls.exe' ("`"" + $w + "`" /grant Administrators:F /T /C /Q") -Quiet -TimeoutSec 1200)
    Remove-Item $w -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $w) { WARN 'انحذف جزئياً — كمّله من الإعدادات ← التخزين ← الملفات المؤقتة' } else { OK 'انحذف' }
}

function T-Perf {
    Start-Report 'PERFORMANCE'
    Head 'تنظيف وتحسين الأداء'
    $freed = 0
    foreach ($d in @($env:TEMP, (Join-Path $env:SystemRoot 'Temp'))) {
        if (Test-Path $d) {
            $b = (Get-ChildItem $d -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
            Get-ChildItem $d -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            $a = (Get-ChildItem $d -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
            $freed += [math]::Max([int64]0, [int64]($b - $a))
        }
    }
    try {
        Stop-Service wuauserv -Force -ErrorAction SilentlyContinue
        $wu = Join-Path $env:SystemRoot 'SoftwareDistribution\Download'
        if (Test-Path $wu) { $b = (Get-ChildItem $wu -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum; Get-ChildItem $wu -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue; $freed += $b }
        Start-Service wuauserv -ErrorAction SilentlyContinue
    } catch { }
    NOTE 'سلة المحذوفات ما انلمست — بتفرّغها إنت لما تقرر'
    OK ("تحرّر تقريباً " + [math]::Round($freed / 1MB) + " MB")
    [void](SetReg 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' 'VisualFXSetting' 2); OK 'المؤثرات البصرية على أفضل أداء'
    [void](Run-Exe 'fsutil.exe' 'behavior set DisableDeleteNotify 0' -Quiet -TimeoutSec 30); OK 'TRIM مفعّل للـ SSD'
    foreach ($f in 'Firmware', 'Backups') { $fp = Join-Path $Root $f; if (Test-Path $fp) { [void](Run-Exe 'attrib.exe' ("+I `"" + $fp + "`" /S /D") -Quiet -TimeoutSec 300) } }
    OK 'مجلدات الفيرموير والنسخ مستثناة من فهرسة البحث'
    Head 'أكثر البرامج استهلاكاً للذاكرة'
    Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 8 | ForEach-Object { Say ("  " + ([math]::Round($_.WorkingSet64 / 1MB)).ToString().PadLeft(6) + " MB   " + $_.ProcessName) }
    $os = Get-CimInstance Win32_OperatingSystem
    Say ("  RAM free: " + [math]::Round($os.FreePhysicalMemory / 1MB, 1) + " GB of " + [math]::Round($os.TotalVisibleMemorySize / 1MB, 1) + " GB")
    NOTE 'لا تثبّت برامج "تسريع" أو "تحديث تعاريف" — بتخرب ربط تعاريف الفلاش'
    Save-Report 'Performance-Report.txt'
}


# ==================================================================
#  PC  -  SOFTWARE AND DRIVERS
# ==================================================================
$AppSets = [ordered]@{
    runtime = @(
        @('Microsoft.VCRedist.2005.x86', 'VC++ 2005 x86'), @('Microsoft.VCRedist.2005.x64', 'VC++ 2005 x64'),
        @('Microsoft.VCRedist.2008.x86', 'VC++ 2008 x86'), @('Microsoft.VCRedist.2008.x64', 'VC++ 2008 x64'),
        @('Microsoft.VCRedist.2010.x86', 'VC++ 2010 x86'), @('Microsoft.VCRedist.2010.x64', 'VC++ 2010 x64'),
        @('Microsoft.VCRedist.2012.x86', 'VC++ 2012 x86'), @('Microsoft.VCRedist.2012.x64', 'VC++ 2012 x64'),
        @('Microsoft.VCRedist.2013.x86', 'VC++ 2013 x86'), @('Microsoft.VCRedist.2013.x64', 'VC++ 2013 x64'),
        @('Microsoft.VCRedist.2015+.x86', 'VC++ 2015-2022 x86'), @('Microsoft.VCRedist.2015+.x64', 'VC++ 2015-2022 x64'),
        @('Microsoft.DotNet.DesktopRuntime.8', '.NET Desktop Runtime 8'), @('Microsoft.DotNet.DesktopRuntime.6', '.NET Desktop Runtime 6'),
        @('Oracle.JavaRuntimeEnvironment', 'Java Runtime'), @('Python.Python.3.12', 'Python 3.12'), @('Git.Git', 'Git'))
    phone = @(
        @('Google.PlatformTools', 'ADB و Fastboot'), @('Genymobile.scrcpy', 'Scrcpy — مرآة شاشة الجوال'),
        @('Samsung.SmartSwitch', 'Samsung Smart Switch + تعريف سامسونج'), @('Huawei.HiSuite', 'Huawei HiSuite + تعريف HDB'),
        @('ClockworkMod.UniversalADBDriver', 'Universal ADB Driver'), @('Apple.iTunes', 'iTunes — تعاريف آيفون'),
        @('Apple.iCloud', 'iCloud'))
    tools = @(
        @('7zip.7zip', '7-Zip'), @('RARLab.WinRAR', 'WinRAR'), @('Notepad++.Notepad++', 'Notepad++'), @('MHNexus.HxD', 'HxD — محرر Hex'),
        @('Google.Chrome', 'Google Chrome'), @('Mozilla.Firefox', 'Firefox'), @('AnyDesk.AnyDesk', 'AnyDesk'), @('TeamViewer.TeamViewer', 'TeamViewer'),
        @('Telegram.TelegramDesktop', 'Telegram'), @('Rufus.Rufus', 'Rufus'), @('Ventoy.Ventoy', 'Ventoy'), @('Balena.Etcher', 'Balena Etcher'),
        @('voidtools.Everything', 'Everything — بحث فوري'), @('WinMerge.WinMerge', 'WinMerge'), @('SoftDeluxe.FreeDownloadManager', 'Free Download Manager'),
        @('Tonec.InternetDownloadManager', 'Internet Download Manager'), @('VideoLAN.VLC', 'VLC'), @('ShareX.ShareX', 'ShareX — تصوير الشاشة'),
        @('Microsoft.PowerToys', 'PowerToys'))
    pc = @(
        @('REALiX.HWiNFO', 'HWiNFO'), @('CrystalDewWorld.CrystalDiskInfo', 'CrystalDiskInfo'), @('CPUID.CPU-Z', 'CPU-Z'), @('TechPowerUp.GPU-Z', 'GPU-Z'),
        @('Microsoft.Sysinternals.Suite', 'Sysinternals Suite'), @('ChuyuTeam.DISM++', 'Dism++'), @('Malwarebytes.Malwarebytes', 'Malwarebytes'),
        @('RevoUninstaller.RevoUninstaller', 'Revo Uninstaller'), @('Klocman.BulkCrapUninstaller', 'Bulk Crap Uninstaller'), @('BleachBit.BleachBit', 'BleachBit'),
        @('MiniTool.PartitionWizard.Free', 'MiniTool Partition Wizard'), @('AOMEI.Backupper.Standard', 'AOMEI Backupper'),
        @('OO-Software.ShutUp10', 'O&O ShutUp10'), @('PatchMyPC.PatchMyPC', 'Patch My PC'))
}
$AppSetNames = @{ runtime = 'مكتبات التشغيل'; phone = 'برامج الجوال'; tools = 'أدوات عامة'; pc = 'صيانة وتشخيص الكمبيوتر' }
$PinIds = @('mcuee.libusb-win32', 'Google.PlatformTools', 'Apple.iTunes', 'Apple.iCloud', 'Oracle.JavaRuntimeEnvironment')

function T-Install {
    $sets = if ($TaskArg -and $TaskArg -ne 'all') { @("$TaskArg") } else { @($AppSets.Keys) }
    Head 'تثبيت البرامج (winget — معرّفات موثّقة)'
    $wg = Get-Winget
    if (-not $wg) { BAD 'winget غير موجود — ثبّت App Installer من متجر مايكروسوفت'; return }
    [void](Run-Exe $wg 'source update --disable-interactivity' -Quiet -TimeoutSec 300)
    $cnt = @{ ok = 0; have = 0; fail = 0 }
    foreach ($s in $sets) {
        Say ''; Say ("[ " + $AppSetNames[$s] + " ]") 'h'
        foreach ($a in $AppSets[$s]) {
            if (Stopping) { return }
            $r = WG-Install $a[0] $a[1]
            if ($cnt.ContainsKey($r)) { $cnt[$r]++ }
        }
    }
    Say ''
    OK ("جديد: " + $cnt.ok + "   ·   موجود مسبقاً: " + $cnt.have + "   ·   فشل: " + $cnt.fail)
    try {
        $man = Join-Path $LogDir ("Installed-Versions_" + (Get-Date -Format 'yyyyMMdd') + ".txt")
        $l = Run-Exe $wg 'list --disable-interactivity --accept-source-agreements' -Quiet -TimeoutSec 180
        [System.IO.File]::WriteAllLines($man, $l.Lines, (New-Object System.Text.UTF8Encoding $true))
        NOTE ("لقطة بالإصدارات المثبّتة (للرجوع لإصدار شغّال): " + $man)
    } catch { }
}

function T-Upgrade {
    Head 'تحديث كل البرامج (الحزم المقفولة لا تُلمس)'
    $wg = Get-Winget; if (-not $wg) { BAD 'winget غير موجود'; return }
    $r = Run-Exe $wg 'upgrade --all --include-unknown --silent --accept-package-agreements --accept-source-agreements --disable-interactivity' -TimeoutSec 5400
    if ($r.Code -eq 0) { OK 'انتهى التحديث' } elseif (-not $r.Stopped) { WARN ("انتهى مع ملاحظات (رمز " + $r.Code + ")") }
}

function T-Pins {
    Head 'قفل الحزم الحسّاسة للتفليش'
    $wg = Get-Winget; if (-not $wg) { BAD 'winget غير موجود'; return }
    foreach ($id in $PinIds) {
        $r = Run-Exe $wg ("pin add --id $id --blocking --disable-interactivity --accept-source-agreements") -Quiet -TimeoutSec 120
        $t = $r.Lines -join ' '
        if ($r.Code -eq 0 -or $t -match 'already|exists') { OK ("مقفول: " + $id) } elseif ($t -match 'No package|not installed|No installed') { NOTE ("غير مثبّت: " + $id) } else { WARN $id }
    }
}

function T-AutoUpd {
    T-Pins
    Head 'مهمة تحديث أسبوعية (الجمعة 03:00)'
    try {
        $me = "$env:USERDOMAIN\$env:USERNAME"
        $act = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -WindowStyle Hidden -Command "winget upgrade --all --silent --accept-package-agreements --accept-source-agreements --disable-interactivity"'
        $trg = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Friday -At '03:00'
        $set = New-ScheduledTaskSettingsSet -StartWhenAvailable -RunOnlyIfNetworkAvailable -DontStopIfGoingOnBatteries
        $prn = New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Highest
        Unregister-ScheduledTask -TaskName $UpdTask -Confirm:$false -ErrorAction SilentlyContinue
        Register-ScheduledTask -TaskName $UpdTask -Action $act -Trigger $trg -Settings $set -Principal $prn -Force -ErrorAction Stop | Out-Null
        OK ("المهمة مسجّلة باسم " + $me)
        NOTE 'التعاريف لا تتحدّث تلقائياً (قرارك)'
    } catch { BAD $_.Exception.Message }
}

function T-Drivers {
    $install = ($TaskArg -eq 'install')
    Head $(if ($install) { 'تحديث التعاريف (مفلتر — تعاريف الجوالات محمية)' } else { 'البحث عن تحديثات التعاريف' })
    $block = 'Qualcomm|MediaTek|MTK|Spreadtrum|Unisoc|Android|ADB|Samsung Mobile|Xiaomi|Huawei|Portable|MTP|UsbDk|libusb|Smart ?card|Composite|Radeon|AMD Graphics|Display'
    $dsPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching'
    $old = (Get-ItemProperty -Path $dsPath -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig
    Set-ItemProperty -Path $dsPath -Name SearchOrderConfig -Value 1 -Force -ErrorAction SilentlyContinue
    try {
        Prog 'البحث في Windows Update…'
        $ses = New-Object -ComObject Microsoft.Update.Session
        $res = $ses.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'")
        if ($res.Updates.Count -eq 0) { OK 'لا يوجد تحديثات تعاريف — تعاريفك محدّثة' }
        else {
            $wanted = New-Object -ComObject Microsoft.Update.UpdateColl
            for ($i = 0; $i -lt $res.Updates.Count; $i++) {
                $u = $res.Updates.Item($i)
                if ($u.Title -match $block) { Say ("  [محمي]  " + $u.Title) 'warn' } else { Say ("  [مناسب] " + $u.Title) 'ok'; [void]$wanted.Add($u) }
            }
            if ($install -and $wanted.Count -gt 0) {
                Prog 'تنزيل…'; $dl = $ses.CreateUpdateDownloader(); $dl.Updates = $wanted; [void]$dl.Download()
                Prog 'تثبيت…'; $in = $ses.CreateUpdateInstaller(); $in.Updates = $wanted; $r = $in.Install()
                if ($r.ResultCode -eq 2) { OK 'انتهى التثبيت' } else { WARN ("النتيجة " + $r.ResultCode) }
                if ($r.RebootRequired) { WARN 'يحتاج إعادة تشغيل' }
            } elseif ($wanted.Count -gt 0) { NOTE ("" + $wanted.Count + " تعريف مناسب — اضغط «تثبيت تحديثات التعاريف» لتثبيتها") }
        }
    } catch { BAD ("فشل البحث: " + $_.Exception.Message) }
    finally {
        $v = if ($null -ne $old) { $old } else { 0 }
        Set-ItemProperty -Path $dsPath -Name SearchOrderConfig -Value $v -Force -ErrorAction SilentlyContinue
        OK 'رجع المنع — ويندوز أبديت لا يلمس تعاريف الجوالات'
        Prog ''
    }
}

function Drv-EssentialClass([string]$cls) { return ("$cls" -in 'Net', 'SCSIAdapter', 'HDC', 'System', 'USB', 'HIDClass', 'Keyboard', 'Mouse') }
# A signed driver file that was modified (a file infector appends itself) fails its
# hash check. That is exactly how an infected .sys/.dll is caught here.
function Drv-Tampered([string]$path) {
    try {
        $s = Get-AuthenticodeSignature -LiteralPath $path -ErrorAction Stop
        return ("$($s.Status)" -eq 'HashMismatch')
    } catch { return $false }
}
function T-DrvBackup {
    Start-Report 'DRIVER BACKUP'
    Head 'نسخ احتياطي لكل تعاريف هذا الجهاز'
    $dst = Join-Path $Root ("Backups\Drivers\" + $env:COMPUTERNAME + "_" + (Get-Date -Format 'yyyy-MM-dd_HHmm'))
    New-Item -ItemType Directory -Path $dst -Force | Out-Null
    Prog 'تصدير التعاريف من مخزن ويندوز…'
    $r = @()
    try { $r = @(Export-WindowsDriver -Online -Destination $dst -ErrorAction Stop) }
    catch { BAD ('تعذّر التصدير: ' + $_.Exception.Message); NOTE 'شغّل الأداة كمسؤول'; Prog ''; return }
    OK ("انحفظ " + $r.Count + " تعريف من تعاريف الشركات")

    # manifest + essentials
    $man = New-Object System.Collections.Generic.List[string]
    $man.Add('ALYMAN TECH - DRIVER BACKUP   ' + (Get-Date -Format 'yyyy-MM-dd HH:mm') + '   ' + $env:COMPUTERNAME)
    $man.Add('')
    $ess = Join-Path $dst '01-ESSENTIAL'
    $essN = 0
    foreach ($d in ($r | Sort-Object ClassName, ProviderName)) {
        $man.Add(("$($d.ClassName)").PadRight(16) + ("$($d.ProviderName)").PadRight(34) + ("$($d.Version)").PadRight(20) + "$($d.OriginalFileName)")
        if (Drv-EssentialClass "$($d.ClassName)") {
            try {
                $pkg = Split-Path "$($d.OriginalFileName)" -Parent
                $to = Join-Path $ess (Split-Path $pkg -Leaf)
                if (-not (Test-Path -LiteralPath $to)) { Copy-Item -LiteralPath $pkg -Destination $to -Recurse -Force -ErrorAction Stop; $essN++ }
            } catch { }
        }
    }
    try { [System.IO.File]::WriteAllLines((Join-Path $dst 'DRIVERS-MANIFEST.txt'), $man, (New-Object System.Text.UTF8Encoding $true)) } catch { }
    if ($essN) { OK ("منها " + $essN + " تعريف أساسي (شبكة · تخزين · شيبست · USB) بمجلد 01-ESSENTIAL — هدول بينصبّوا أول") }

    # integrity audit: catches a file infector hiding inside a signed driver
    Prog 'فحص سلامة ملفات التعاريف…'
    $bad = New-Object System.Collections.Generic.List[string]
    $n = 0
    foreach ($f in @(Get-ChildItem -LiteralPath $dst -Recurse -File -Include '*.sys', '*.dll', '*.exe' -ErrorAction SilentlyContinue)) {
        if (Stopping) { break }
        $n++
        if (Drv-Tampered $f.FullName) { $bad.Add($f.FullName) }
    }
    Say ''
    if ($bad.Count) {
        BAD ($bad.Count.ToString() + ' ملف تعريف توقيعه لا يطابق محتواه — علامة إصابة')
        $q = Join-Path $dst '_SUSPECT'
        New-Item -ItemType Directory -Path $q -Force | Out-Null
        foreach ($b in $bad) {
            Say ('      ' + $b) 'err'
            try { Move-Item -LiteralPath (Split-Path $b -Parent) -Destination $q -Force -ErrorAction Stop } catch { }
        }
        NOTE 'انعزلوا بمجلد _SUSPECT ومنهم ما بينصبّ عند الاسترجاع — نزّل بدالهم من موقع الشركة'
    } else { OK ($n.ToString() + ' ملف تعريف — كلها سليمة، ما في أثر عبث') }

    $readme = @('ALYMAN TECH - نسخة التعاريف', '',
        'بعد الفورمات:', '  1) شغّل ALYMAN.cmd', '  2) الجوال ← التعاريف ← «استرجاع التعاريف (آخر نسخة)»', '',
        'المجلدات:', '  01-ESSENTIAL  : شبكة وتخزين وشيبست و USB — بينصبّوا أول لتصير على الانترنت',
        '  _SUSPECT      : ملفات توقيعها مكسور — ما بتنصبّ، نزّل بدالها من موقع الشركة',
        '  DRIVERS-MANIFEST.txt : قائمة كل تعريف وشركته وإصداره')
    try { [System.IO.File]::WriteAllLines((Join-Path $dst 'READ-ME.txt'), $readme, (New-Object System.Text.UTF8Encoding $true)) } catch { }
    Prog ''
    OK ('المجلد: ' + $dst)
    Summary
    Save-Report 'Driver-Backup.txt'
    Emit 'open' $dst
}

function Drv-NewestBackup {
    $root = Join-Path $Root 'Backups\Drivers'
    if (-not (Test-Path -LiteralPath $root)) { return '' }
    foreach ($d in @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)) {
        if (@(Get-ChildItem -LiteralPath $d.FullName -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1).Count) { return $d.FullName }
    }
    return ''
}
function Drv-AddFolder([string]$folder, [string]$label) {
    if (-not (Test-Path -LiteralPath $folder)) { return @{ added = 0; total = 0 } }
    $infs = @(Get-ChildItem -LiteralPath $folder -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)
    if ($infs.Count -eq 0) { return @{ added = 0; total = 0 } }
    Prog ($label + '…')
    $r = Run-Exe 'pnputil.exe' ("/add-driver `"" + (Join-Path $folder '*.inf') + "`" /subdirs /install") -Quiet -TimeoutSec 3600
    $t = $r.Lines -join ' '
    $tot = 0; $add = 0
    if ($t -match 'Total driver packages:\s*(\d+)') { $tot = [int]$matches[1] }
    if ($t -match 'Added driver packages:\s*(\d+)') { $add = [int]$matches[1] }
    if ($tot -eq 0) { $tot = $infs.Count }
    return @{ added = $add; total = $tot }
}
function T-DrvRestore {
    $src = "$TaskArg"
    if (-not $src) { $src = Drv-NewestBackup }        # one button: newest backup, no dialog
    Head 'استرجاع التعاريف'
    if (-not $src -or -not (Test-Path -LiteralPath $src)) {
        BAD 'ما في نسخة تعاريف محفوظة'
        NOTE ('حطّ مجلد النسخة تحت: ' + (Join-Path $Root 'Backups\Drivers') + '  أو استعمل «اختر مجلد النسخة»')
        return
    }
    Say ('  المصدر: ' + $src) 'dim'
    $sus = Join-Path $src '_SUSPECT'
    if (Test-Path -LiteralPath $sus) { WARN 'في مجلد _SUSPECT بهالنسخة — رح يُتخطّى (ملفات توقيعها مكسور)' }

    $ess = Join-Path $src '01-ESSENTIAL'
    $a = @{ added = 0; total = 0 }
    if (Test-Path -LiteralPath $ess) {
        $a = Drv-AddFolder $ess 'تعاريف الشبكة والتخزين والشيبست'
        OK ('الأساسية: ثُبّت ' + $a.added + ' من ' + $a.total)
    }
    if (Stopping) { Prog ''; return }

    # the rest: everything except the essentials (already done) and the suspects
    $others = @(Get-ChildItem -LiteralPath $src -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin '01-ESSENTIAL', '_SUSPECT' })
    $ok = 0; $fail = 0; $i = 0
    foreach ($d in $others) {
        if (Stopping) { break }
        $i++
        Prog ('باقي التعاريف ' + $i + ' / ' + $others.Count)
        $r = Run-Exe 'pnputil.exe' ("/add-driver `"" + (Join-Path $d.FullName '*.inf') + "`" /subdirs /install") -Quiet -TimeoutSec 600
        if ($r.Code -eq 0 -or $r.Code -eq 259 -or $r.Code -eq 3010) { $ok++ } else { $fail++ }
    }
    Prog ''
    Say ''
    OK ('باقي التعاريف: نجح ' + $ok + ' · فشل ' + $fail)
    [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 120)
    try {
        $left = @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 -and $_.ConfigManagerErrorCode -notin 22, 45 })
        if ($left.Count -eq 0) { OK 'ما ضل أي جهاز بلا تعريف' } else { WARN ($left.Count.ToString() + ' جهاز لسا بدون تعريف — افتح «حلّال التعاريف»') }
        Emit 'devprob' (Get-ProblemDevices).ToArray()
    } catch { }
    NOTE 'أعد تشغيل الكمبيوتر بعد الانتهاء'
}

function T-DrvPacks {
    Head 'تثبيت كل ملفات INF من مجلد التعاريف'
    $infs = @(Get-ChildItem -Path $DrvDir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)
    if ($infs.Count -eq 0) { WARN ("لا يوجد ملفات INF في " + $DrvDir); NOTE 'حمّل مجلد التعريف (MTK VCOM / Qualcomm 9008 / SPD) وفكّ ضغطه هناك'; Emit 'open' $DrvDir; return }
    $ok = 0; $fail = 0
    foreach ($i in $infs) {
        if (Stopping) { return }
        $r = Run-Exe 'pnputil.exe' ("/add-driver `"" + $i.FullName + "`" /install") -Quiet -TimeoutSec 180
        if ($r.Code -eq 0 -or $r.Code -eq 259) { $ok++; OK $i.Name } else { $fail++; WARN ($i.Name + "  ← " + (($r.Lines | Select-Object -Last 1) -join '')) }
    }
    Say ''; Say ("  نجح " + $ok + "   ·   فشل " + $fail) $(if ($fail) { 'warn' } else { 'ok' })
    if ($fail) { NOTE 'التعاريف غير الموقّعة: أدوات ويندوز ← «إعادة تشغيل متقدمة» ← خيار 7' }
}

function T-CleanOld {
    Head 'نقل السكربتات القديمة إلى _OLD'
    $dest = Join-Path $ToolDir ("_OLD\" + (Get-Date -Format 'yyyy-MM-dd_HHmm'))
    $names = @('ALYMAN-GUI.ps1', 'ALYMAN-TOOLBOX.ps1', 'ALYMAN-Maintenance.ps1', 'ALYMAN-صيانة.bat', 'FULL-CHECK.ps1', 'FULL-CHECK.bat', 'FIX-NOW.ps1', 'FIX-NOW.bat',
               'FIX-MTP.ps1', 'FIX-MTP.bat', 'FIX-WU.ps1', 'FIX-WU.bat', 'SCAN-YELLOW.ps1', 'SCAN-YELLOW.bat', 'AUTO-UPDATE.ps1', 'SETUP-AUTO-UPDATE.bat',
               'تنظيف-القديم.bat', 'مساعد-الأعطال.html', 'ALYMAN-CONSOLE.html', 'ALYMAN-KB.json', 'ALYMAN-Backup.ps1', 'RUN-GUI.bat', 'RUN-TOOLBOX.bat',
               'FULL-CHECK-REPORT.txt', 'YELLOW-REPORT.txt')
    $n = 0
    foreach ($f in $names) {
        foreach ($dir in @($ToolDir, $Root)) {
            $p = Join-Path $dir $f
            if ((Test-Path -LiteralPath $p) -and ($p -ne $Ctx.AppPath)) {
                New-Item -ItemType Directory -Path $dest -Force | Out-Null
                try { Move-Item -LiteralPath $p -Destination $dest -Force -ErrorAction Stop; OK $f; $n++ } catch { WARN ($f + ' : ' + $_.Exception.Message) }
            }
        }
    }
    if ($n -eq 0) { OK 'ما في ملفات قديمة — المجلد نظيف' } else { OK ("انتقل " + $n + " ملف إلى: " + $dest) }
    $wt = Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue
    if ($wt -and ("$(($wt.Actions | Select-Object -First 1).Arguments)" -match 'ALYMAN-TOOLBOX')) {
        Say 'تحويل حارس MTP للأداة الجديدة…' 'h'
        T-InstallWatcher
    }
    Say ''; Say 'الباقي في مجلد Tools:' 'h'
    Get-ChildItem -LiteralPath $ToolDir -File -ErrorAction SilentlyContinue | ForEach-Object { NOTE $_.Name }
}

# ==================================================================
#  PHONE
# ==================================================================
function Get-Imei {
    foreach ($k in @('ril.gsm.imei', 'persist.radio.imei', 'gsm.imei', 'ro.ril.oem.imei', 'persist.sys.imei1')) {
        $r = Adb-Run ("shell getprop " + $k) -Quiet -TimeoutSec 15
        if ($r) { $v = (($r.Lines -join '') -replace '[^0-9,]', '').Split(',')[0]; if ($v.Length -ge 14) { return $v } }
    }
    foreach ($tx in 1, 3, 4) {
        $r = Adb-Run ("shell service call iphonesubinfo " + $tx) -Quiet -TimeoutSec 15
        if (-not $r) { continue }
        $s = ''
        foreach ($m in [regex]::Matches(($r.Lines -join "`n"), "'([^']*)'")) { $s += $m.Groups[1].Value }
        $s = $s -replace '[^0-9]', ''
        if ($s.Length -ge 14) { return $s.Substring(0, [Math]::Min(15, $s.Length)) }
    }
    return ''
}
function Detect-Plat([string]$plat, [string]$chip) {
    $s = "$plat $chip"
    if ($s -match 'gs\d{3}|zuma|tensor') { return 'tensor' }
    if ($s -match 'mt\d|mediatek|dimensity|helio') { return 'mtk' }
    if ($s -match 'sm\d|msm|sdm|qcom|snapdrag|kona|lahaina|taro|kalama|pineapple|bengal|holi|lito') { return 'qc' }
    if ($s -match 'sp\d|ums\d|unisoc|spreadtrum') { return 'spd' }
    if ($s -match 'kirin|hi\d') { return 'kirin' }
    if ($s -match 'exynos|universal\d|s5e') { return 'exynos' }
    return 'other'
}
function T-ReadDevice {
    Head 'قراءة الجوال'
    $st = Adb-State
    if ($st -eq 'noadb') { Emit 'devcard' @{ state = 'noadb' }; return }
    if ($st -ne 'ok' -and $st -ne 'recovery') {
        $fb = Find-Cli 'fastboot'
        if ($fb) {
            $f = Run-Exe $fb 'devices' -Quiet -TimeoutSec 20
            if (@($f.Lines | Where-Object { $_ -match '\S+\s+fastboot' }).Count -gt 0) { OK 'الجوال بوضع Fastboot'; T-FbInfo; return }
        }
        Emit 'devcard' @{ state = $st }
        [void](Need-Adb)
        return
    }
    Prog 'قراءة خصائص الجهاز…'
    $r = Adb-Run 'shell getprop' -Quiet -TimeoutSec 40
    $all = ($r.Lines -join "`n")
    function P([string]$n) { if ($all -match ("\[" + [regex]::Escape($n) + "\]:\s*\[([^\]]*)\]")) { return $matches[1].Trim() }; return '' }
    $brand = P 'ro.product.brand'; if (-not $brand) { $brand = P 'ro.product.manufacturer' }
    $model = P 'ro.product.model'
    $mkt = P 'ro.product.marketname'
    $dev = P 'ro.product.device'
    $andr = P 'ro.build.version.release'
    $sdk = P 'ro.build.version.sdk'
    $build = P 'ro.build.display.id'; if (-not $build) { $build = P 'ro.build.id' }
    $patch = P 'ro.build.version.security_patch'
    $plat = P 'ro.board.platform'; if (-not $plat) { $plat = P 'ro.hardware' }
    $chip = P 'ro.soc.model'
    $ser = P 'ro.serialno'; if (-not $ser) { $ser = P 'ro.boot.serialno' }
    $vbs = P 'ro.boot.verifiedbootstate'
    $lock = P 'ro.boot.flash.locked'
    $region = P 'ro.miui.region'; foreach ($rk in 'ro.csc.sales_code', 'ro.boot.sales_code', 'persist.omc.sales_code', 'ro.oem.key1') { if (-not $region) { $region = P $rk } }
    Prog 'قراءة IMEI…'
    $imei = Get-Imei
    $lockTxt = 'غير معروف'
    if ($lock -eq '0' -or $vbs -eq 'orange' -or $vbs -eq 'red') { $lockTxt = 'مفتوح (unlocked)' }
    elseif ($lock -eq '1' -or $vbs -eq 'green') { $lockTxt = 'مقفل (locked)' }
    Prog 'فحص الروت…'
    $rootTxt = 'لا'
    $rr = Adb-Run 'shell su -c id' -Quiet -TimeoutSec 12
    if ($rr -and (($rr.Lines -join ' ') -match 'uid=0')) { $rootTxt = 'نعم' }
    $bat = ''; $b = Adb-Run 'shell dumpsys battery' -Quiet -TimeoutSec 15
    if ($b -and (($b.Lines -join "`n") -match '(?m)^\s*level:\s*(\d+)')) { $bat = "$($matches[1])%" }
    $platType = Detect-Plat $plat $chip
    $name = ($brand + ' ' + $model).Trim()
    Emit 'devcard' @{
        state = 'ok'; brand = $brand; model = $model; market = $mkt; dev = $dev; android = $andr; sdk = $sdk
        build = $build; patch = $patch; plat = $plat; chip = $chip; platType = $platType; serial = $ser
        imei = $imei; lock = $lockTxt; root = $rootTxt; battery = $bat; region = $region; name = $name
    }
    OK ("قُرئ: " + $name + "  ·  أندرويد " + $andr + "  ·  " + $platType.ToUpper())
    if (-not $imei) { NOTE 'تعذّرت قراءة IMEI عبر ADB (أندرويد 10+ يمنعها) — اقرأه من ‎*#06#‎ أو من أداتك المدفوعة' }
    Emit 'devout' $all
}
function T-FbInfo {
    Head 'معلومات Fastboot'
    $fb = Find-Cli 'fastboot'; if (-not $fb) { BAD 'fastboot غير موجود'; return }
    $r = Run-Exe $fb 'getvar all' -Quiet -TimeoutSec 30
    $card = @{ state = 'fastboot' }
    foreach ($l in $r.Lines) {
        if ($l -match 'product:\s*(\S+)') { $card.model = $matches[1]; Say ("  product   : " + $matches[1]) }
        elseif ($l -match 'unlocked:\s*(\S+)') { $card.lock = $(if ($matches[1] -match 'yes') { 'مفتوح' } else { 'مقفل' }); Say ("  unlocked  : " + $matches[1]) }
        elseif ($l -match 'anti:\s*(\S+)') { Say ("  anti (ARB): " + $matches[1]) 'warn' }
        elseif ($l -match 'current-slot:\s*(\S+)') { Say ("  slot      : " + $matches[1]) }
        elseif ($l -match '(serialno|hw-revision|battery-voltage|is-userspace):\s*(\S+)') { Say ("  " + $matches[1] + " : " + $matches[2]) 'dim' }
    }
    Emit 'devcard' $card
}
function T-AdbCmd {
    $c = "$TaskArg"
    switch ($c) {
        'devices'   { Head 'adb devices'; $r = Adb-Run 'devices -l' -TimeoutSec 30 }
        'reboot'    { Head 'إعادة تشغيل الجوال'; if (Need-Adb) { [void](Adb-Run 'reboot' -TimeoutSec 20); OK 'أُرسل أمر إعادة التشغيل' } }
        'recovery'  { Head 'الدخول إلى Recovery'; if (Need-Adb) { [void](Adb-Run 'reboot recovery' -TimeoutSec 20); OK 'الجوال يعيد الإقلاع إلى Recovery' } }
        'bootloader'{ Head 'الدخول إلى Bootloader/Fastboot'; if (Need-Adb) { [void](Adb-Run 'reboot bootloader' -TimeoutSec 20); OK 'الجوال يدخل وضع Fastboot' } }
        'fbreboot'  { Head 'الخروج من Fastboot'; $fb = Find-Cli 'fastboot'; if ($fb) { [void](Run-Exe $fb 'reboot' -TimeoutSec 20); OK 'أُرسل الأمر' } }
        'killserver'{ Head 'إعادة تشغيل خدمة ADB'; [void](Adb-Run 'kill-server' -Quiet -TimeoutSec 15); Start-Sleep 1; $r = Adb-Run 'devices -l' -TimeoutSec 30 }
        'screenshot'{ T-Screenshot }
        default     { Head 'ADB'; if (Need-Adb) { $r = Adb-Run $c -TimeoutSec 60 } }
    }
}
function T-FbFlash {
    # arg = "<partition>|<file>"   only boot / recovery are allowed on purpose
    $parts = "$TaskArg" -split '\|', 2
    $part = $parts[0]; $file = if ($parts.Count -gt 1) { $parts[1] } else { '' }
    Head ("تفليش " + $part + " عبر Fastboot")
    if ($part -notin @('boot', 'recovery')) { BAD 'مسموح فقط boot أو recovery'; return }
    if (-not (Test-Path -LiteralPath $file) -or $file -notmatch '\.img$') { BAD 'اختر ملف .img صحيح'; return }
    if ((Get-Item -LiteralPath $file).Length -lt 1MB) { BAD 'الملف صغير بشكل غير طبيعي — غالباً تالف'; return }
    $fb = Find-Cli 'fastboot'; if (-not $fb) { BAD 'fastboot غير موجود'; return }
    $d = Run-Exe $fb 'devices' -Quiet -TimeoutSec 20
    if (@($d.Lines | Where-Object { $_ -match '\S+\s+fastboot' }).Count -ne 1) { BAD 'لازم جهاز واحد فقط بوضع Fastboot'; return }
    $u = Run-Exe $fb 'getvar unlocked' -Quiet -TimeoutSec 20
    if (($u.Lines -join ' ') -match 'unlocked:\s*no') { BAD 'البوتلودر مقفل — التفليش سيُرفض. فكّه أولاً بالطريقة الرسمية'; return }
    NOTE ("الملف: " + $file)
    $r = Run-Exe $fb ("flash " + $part + " `"" + $file + "`"") -TimeoutSec 300
    if ($r.Code -eq 0 -and (($r.Lines -join ' ') -notmatch 'FAILED|error')) { OK ("تم تفليش " + $part + " — أعد تشغيل الجهاز من زر «الخروج من Fastboot»") }
    else { BAD ("فشل التفليش (رمز " + $r.Code + ") — راجع السطور أعلاه") }
}
function T-Screenshot {
    Head 'لقطة شاشة من الجوال'
    if (-not (Need-Adb)) { return }
    $a = Adb-Path; if (-not $a) { return }
    $dst = Join-Path $Root ("Backups\Customer\screenshot_" + (Get-Date -Format 'yyyy-MM-dd_HHmmss') + '.png')
    [void](Adb-Run 'shell screencap -p /sdcard/alyman_sc.png' -Quiet -TimeoutSec 30)
    [void](Adb-Run ("pull /sdcard/alyman_sc.png `"" + $dst + "`"") -Quiet -TimeoutSec 40)
    [void](Adb-Run 'shell rm /sdcard/alyman_sc.png' -Quiet -TimeoutSec 15)
    if (Test-Path $dst) { OK ("انحفظت: " + $dst); Emit 'open' $dst } else { WARN 'تعذّر أخذ اللقطة' }
}
function T-Scrcpy {
    Head 'مرآة شاشة الجوال (Scrcpy)'
    $s = Find-Cli 'scrcpy'
    if (-not $s) { BAD 'Scrcpy غير مثبّت — ثبّته من: الكمبيوتر ← البرامج ← «برامج الجوال»'; return }
    if (-not (Need-Adb)) { return }
    try { Start-Process -FilePath $s -WorkingDirectory (Split-Path $s -Parent); OK 'فُتحت نافذة المرآة' } catch { BAD $_.Exception.Message }
}
function T-DrvOpenPage {
    $u = "$TaskArg"
    $ok = $false; try { $ok = ([uri]$u).Scheme -eq 'https' } catch { }
    if (-not $ok) { WARN 'الرابط مرفوض — مسموح روابط https فقط'; return }
    try { Start-Process $u } catch { Emit 'open' $u }; OK ('فُتح: ' + $u)
}

# ------------------------------------------------------------ MTP fix + watcher
# ------------------------------------------------------------ MTP ROOT CAUSE  (v9.3)
# The yellow mark keeps coming back because the CAUSE is never removed, only the
# symptom (a forced driver on one device instance). The usual causes on a
# flashing bench, in order:
#   1) a foreign Upper/LowerFilter on the WPD class (Windows ships none there)
#      or a filter whose driver service no longer exists  -> Code 19 every phone
#   2) a broken third-party driver package registered for the WPD class that
#      Windows prefers over its own MTP driver, then fails to install -> 25088
#   3) a startup program that re-adds the filter after every reboot
# This section finds all three, fixes 1 and 2, and reports 3.
$WpdClass = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{EEC5AD98-8080-425F-922A-DABF3DE3F69A}'
$UsbClass = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}'
function Svc-Exists([string]$n) { return [bool](Test-Path ('HKLM:\SYSTEM\CurrentControlSet\Services\' + $n)) }

function Repair-MtpFilters {
    $done = New-Object System.Collections.Generic.List[string]
    # WPD class: any filter at all is foreign
    foreach ($f in 'UpperFilters', 'LowerFilters') {
        $v = @((Get-ItemProperty -Path $WpdClass -Name $f -ErrorAction SilentlyContinue).$f | Where-Object { $_ })
        if ($v.Count) {
            Remove-ItemProperty -Path $WpdClass -Name $f -Force -ErrorAction SilentlyContinue
            if (-not (Get-ItemProperty -Path $WpdClass -Name $f -ErrorAction SilentlyContinue)) { $done.Add("WPD class $f : " + ($v -join ', ')) }
        }
    }
    # USB class + phone device keys: remove ONLY names whose service is missing
    $keys = New-Object System.Collections.Generic.List[string]; $keys.Add($UsbClass)
    Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Enum\USB' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSChildName -match '^VID_(04E8|2717|0A9D|12D1|22D9|2D95|18D1|0E8D|05C6|1782|2A70)' } |
        ForEach-Object { Get-ChildItem $_.PSPath -ErrorAction SilentlyContinue | ForEach-Object { $keys.Add($_.PSPath) } }
    foreach ($k in $keys) {
        foreach ($f in 'UpperFilters', 'LowerFilters') {
            $v = @((Get-ItemProperty -Path $k -Name $f -ErrorAction SilentlyContinue).$f | Where-Object { $_ })
            if ($v.Count -eq 0) { continue }
            $drop = @($v | Where-Object { -not (Svc-Exists $_) })
            if ($drop.Count -eq 0) { continue }
            $keep = @($v | Where-Object { Svc-Exists $_ })
            try {
                if ($keep.Count) { Set-ItemProperty -Path $k -Name $f -Value ([string[]]$keep) -Type MultiString -ErrorAction Stop }
                else { Remove-ItemProperty -Path $k -Name $f -Force -ErrorAction Stop }
                $done.Add("dangling $f " + ($drop -join ', ') + "  @ " + ("$k" -replace '^.*::', ''))
            } catch { }
        }
    }
    return , $done
}

function Get-ForeignWpdPackages {
    $r = Run-Exe 'pnputil.exe' '/enum-drivers' -Quiet -TimeoutSec 120
    $list = New-Object System.Collections.Generic.List[object]
    $cur = @{}
    $flush = {
        if ($cur.Count -and (($cur.Values -join ' ') -match '(?i)eec5ad98-8080-425f-922a-dabf3de3f69a')) {
            $list.Add([pscustomobject]@{ Published = $cur['Published Name']; Original = $cur['Original Name']; Provider = $cur['Provider Name']; Version = $cur['Driver Version'] })
        }
    }
    foreach ($l in $r.Lines) {
        $i = $l.IndexOf(':')
        if ($i -lt 1) { continue }
        $key = $l.Substring(0, $i).Trim(); $val = $l.Substring($i + 1).Trim()
        if ($key -eq 'Published Name' -or $val -match '^oem\d+\.inf$') { & $flush; $cur = @{}; $key = 'Published Name' }
        $cur[$key] = $val
    }
    & $flush
    return $list
}

function Get-SetupApiFailures([string]$pattern = 'VID_04E8|MS_COMP_MTP', [int]$maxSections = 3) {
    $p = Join-Path $env:SystemRoot 'INF\setupapi.dev.log'
    $out = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $p)) { return $out }
    $lines = Get-Content -LiteralPath $p -Tail 80000 -ErrorAction SilentlyContinue
    $sections = New-Object System.Collections.Generic.List[object]
    $cur = $null
    foreach ($l in $lines) {
        if ($l -match '^>>>\s+\[') { $cur = New-Object System.Collections.Generic.List[string]; $cur.Add($l); continue }
        if ($null -ne $cur) {
            $cur.Add($l)
            if ($l -match '^<<<\s+\[') { if (($cur -join "`n") -match $pattern) { $sections.Add($cur) }; $cur = $null }
        }
    }
    foreach ($s in ($sections | Select-Object -Last $maxSections)) {
        $out.Add($s[0].Trim())
        $n = 0
        foreach ($l in $s) {
            if ($l -match '!!!|^\S*\s+!\s|Selected Driver|Inf Name|Driver Version|Exit status|Install Device|failed|Error') {
                $out.Add('   ' + $l.Trim()); $n++
                if ($n -ge 30) { $out.Add('   ...'); break }
            }
        }
        $out.Add('')
    }
    return $out
}

function Get-WatcherTarget {
    $wt = Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue
    if (-not $wt) { return $null }
    $a = $wt.Actions | Select-Object -First 1
    $t = "$($a.Execute)"
    if ($t -match '(?i)powershell') { if ("$($a.Arguments)" -match '-File\s+"([^"]+)"') { $t = $matches[1] } else { $t = '' } }
    return [pscustomobject]@{ Path = $t; State = "$($wt.State)"; Exists = [bool]($t -and (Test-Path -LiteralPath $t)) }
}

function T-SamsungFix {
    Start-Report 'SAMSUNG / MTP ROOT FIX'
    Head 'تشخيص سامسونج و MTP — البحث عن السبب الحقيقي'

    Say '[1] أجهزة سامسونج و MTP المسجّلة بالويندوز:' 'h'
    $devs = @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VID_04E8|MS_COMP_MTP' -or ($_.Class -eq 'WPD') })
    if ($devs.Count -eq 0) { NOTE 'لا يوجد' }
    foreach ($d in $devs) {
        $pc = ''; try { $pc = (Get-PnpDeviceProperty -InstanceId $d.InstanceId -KeyName 'DEVPKEY_Device_ProblemCode' -ErrorAction Stop).Data } catch { }
        $tag = "$($d.Status)" + $(if ($pc -and "$pc" -ne '0') { " code $pc" } else { '' })
        Say ("  [" + $tag + "] " + $d.Class + " : " + $d.FriendlyName) $(if ($d.Status -eq 'OK') { 'dim' } else { 'warn' })
        Say ("        " + $d.InstanceId) 'dim'
    }

    Say ''; Say '[2] آخر خطأ تثبيت سجّله ويندوز (WPDClassInstaller 25088):' 'h'
    try {
        $ev = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WPDClassInstaller'; Id = 25088 } -MaxEvents 1 -ErrorAction Stop
        Say ('  ' + $ev.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss'))
        foreach ($l in ($ev.Message -split "`r?`n")) { if ($l.Trim()) { Say ('  ' + $l.Trim()) } }
        $c24 = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WPDClassInstaller'; Id = 25088; StartTime = (Get-Date).AddDays(-1) } -ErrorAction SilentlyContinue).Count
        WARN ("تكرر " + $c24 + " مرة آخر 24 ساعة")
    } catch { OK 'لا يوجد أخطاء تثبيت MTP مسجّلة' }

    Say ''; Say '[3] سجل تثبيت التعاريف — شو اختار ويندوز وليش فشل:' 'h'
    $sa = Get-SetupApiFailures
    if ($sa.Count) { foreach ($l in $sa) { Say ('  ' + $l) 'dim' } } else { NOTE 'لا يوجد محاولات مسجّلة' }

    Say ''; Say '[4] فلاتر الريجستري:' 'h'
    $any = $false
    foreach ($k in @(@($WpdClass, 'WPD (الأجهزة المحمولة)'), @($UsbClass, 'USB'))) {
        foreach ($f in 'UpperFilters', 'LowerFilters') {
            foreach ($n in @((Get-ItemProperty -Path $k[0] -Name $f -ErrorAction SilentlyContinue).$f | Where-Object { $_ })) {
                $any = $true
                $ex = Svc-Exists $n
                $bad = ($k[1] -like 'WPD*') -or -not $ex
                Say ("  " + $k[1] + "  " + $f + " = " + $n + $(if (-not $ex) { '   ← خدمته غير موجودة (سبب Code 19)' } elseif ($k[1] -like 'WPD*') { '   ← فلتر غريب: ويندوز ما بيحط فلاتر هون' } else { '   (سليم)' })) $(if ($bad) { 'err' } else { 'dim' })
            }
        }
    }
    if (-not $any) { OK 'لا يوجد فلاتر غريبة' }

    Say ''; Say '[5] حزم تعاريف غير ويندوز مسجّلة لفئة MTP:' 'h'
    $pk = @(Get-ForeignWpdPackages)
    if ($pk.Count) { foreach ($p in $pk) { Say ("  " + $p.Published + "  ←  " + $p.Original + "   |  " + $p.Provider + "  |  " + $p.Version) 'warn' } }
    else { OK 'لا يوجد — ويندوز يستعمل تعريف MTP الأصلي' }

    Say ''; Say '[6] برامج بدء تشغيل لها علاقة بـ MTP:' 'h'
    $hit = $false
    foreach ($rk in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run') {
        $pp = Get-ItemProperty -Path $rk -ErrorAction SilentlyContinue
        if (-not $pp) { continue }
        foreach ($pr in ($pp.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' -and ("$($_.Name) $($_.Value)" -match '(?i)(^|[^a-z])(mtp|wpd)([^a-z]|$)') -and "$($_.Value)" -notmatch '(?i)minitool' })) {
            $hit = $true
            $exe = ("$($pr.Value)" -replace '^"([^"]+)".*$', '$1') -replace '^(\S+\.exe).*$', '$1'
            $info = ''
            if (Test-Path -LiteralPath $exe) { $vi = (Get-Item -LiteralPath $exe).VersionInfo; $info = ("  ·  " + $vi.CompanyName + " " + $vi.ProductName + " " + $vi.FileVersion).Trim() } else { $info = '  ·  الملف غير موجود' }
            WARN ($pr.Name + " = " + $pr.Value + $info)
        }
    }
    if (-not $hit) { OK 'لا يوجد' } else { NOTE 'إذا رجعت المشكلة بعد كل ريستارت، هذا البرنامج هو المشتبه الأول — الحارس الجديد بيمسح فلتره تلقائياً' }

    Say ''; Say '[7] تعريف سامسونج الرسمي:' 'h'
    $samDrv = (Get-Service -Name 'dg_ssudbus', 'ssudmdm' -ErrorAction SilentlyContinue | Measure-Object).Count -gt 0
    if ($samDrv) { OK 'مثبّت' } else { WARN 'غير مثبّت — بدونه تظهر واجهات SAMSUNG_Android بدون تعريف' }

    if (Stopping) { Save-Report 'SAMSUNG-MTP-REPORT.txt'; return }
    Head 'المعالجة'
    $bk = Join-Path $LogDir ('RegBackup_MTP_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
    [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\{EEC5AD98-8080-425F-922A-DABF3DE3F69A}`" `"" + $bk + "_WPD.reg`" /y") -Quiet -TimeoutSec 30)
    [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}`" `"" + $bk + "_USB.reg`" /y") -Quiet -TimeoutSec 30)
    NOTE ('نسخة احتياطية من الريجستري: ' + $bk + '_*.reg')

    $fx = Repair-MtpFilters
    if ($fx.Count) { foreach ($x in $fx) { OK ('أُزيل: ' + $x) } } else { OK 'الفلاتر سليمة' }

    foreach ($p in ($pk | Where-Object { "$($_.Provider)" -match '(?i)samsung' })) {
        $dst = Join-Path $Root ('Backups\Drivers\WPD-removed_' + (Get-Date -Format 'yyyy-MM-dd'))
        New-Item -ItemType Directory -Path $dst -Force | Out-Null
        [void](Run-Exe 'pnputil.exe' ("/export-driver " + $p.Published + " `"" + $dst + "`"") -Quiet -TimeoutSec 60)
        $r = Run-Exe 'pnputil.exe' ("/delete-driver " + $p.Published) -Quiet -TimeoutSec 60
        if ($r.Code -eq 0) { OK ("أُزيلت حزمة MTP تبع سامسونج " + $p.Published + " — ويندوز صار يستعمل تعريف MTP الأصلي، وتعاريف المودم والفلاش (Odin) باقية. نسخة منها في " + $dst) } else { WARN ("الحزمة " + $p.Published + " مستعملة — تنحذف بعد ريستارت وإعادة التشغيل") }
    }

    if (-not $samDrv) { Say 'تثبيت Samsung Smart Switch (فيه تعريف سامسونج الرسمي)…' 'h'; [void](WG-Install 'Samsung.SmartSwitch' 'Samsung Smart Switch + تعريف سامسونج') }

    $wt = Get-WatcherTarget
    if (-not $wt -or -not $wt.Exists -or $wt.Path -ne $Ctx.AppPath) { T-InstallWatcher } else { OK ('الحارس مربوط صح (' + $wt.State + ')') }

    Say 'إعادة تعريف أجهزة سامسونج/MTP المعطوبة…' 'h'
    $rm = 0
    foreach ($d in @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { ($_.InstanceId -match 'VID_04E8|MS_COMP_MTP' -or $_.Class -eq 'WPD') -and $_.Status -ne 'OK' })) {
        $r = Run-Exe 'pnputil.exe' ("/remove-device `"" + $d.InstanceId + "`"") -Quiet -TimeoutSec 30
        if ($r.Code -eq 0) { $rm++ }
    }
    [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 60)
    Start-Sleep -Seconds 6
    $infs = Find-MtpInf
    if ($infs.Count) { [void](Invoke-MtpForce -Infs $infs -Cool $null) }
    OK ("أُعيد تعريف " + $rm + " مدخل")
    $left = @(Get-BrokenMtp)
    Say ''
    if ($left.Count -eq 0) { OK 'لا يوجد MTP معطوب الآن' } else { foreach ($d in $left) { WARN ('لسّا معطوب: ' + $d.FriendlyName + '  ' + $d.InstanceId) } }
    NOTE 'افصل الجوال ورجّع وصّله. إذا رجعت العلامة: ابعت ملف SAMSUNG-MTP-REPORT.txt'
    Summary
    Save-Report 'SAMSUNG-MTP-REPORT.txt'
}

# ------------------------------------------------------------ FLASH-MODE WATCHER  (v9.4)
# Beeps and names the mode the moment a phone enters BROM / Preloader / EDL /
# Download / Fastboot, shows its COM port and whether its driver loaded.
function Snap-Usb {
    $h = @{}
    Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -match '^USB\\' } |
        ForEach-Object { $h[$_.DeviceID] = @{ Name = "$($_.Name)"; Err = [int]$_.ConfigManagerErrorCode } }
    return $h
}
function Mode-DriverHint([string]$mode) {
    if ($mode -match 'MediaTek') { return 'MediaTek VCOM' }
    if ($mode -match 'Qualcomm') { return 'Qualcomm 9008 / Diag' }
    if ($mode -match 'Samsung') { return 'Samsung USB' }
    if ($mode -match 'Unisoc|SPD') { return 'Unisoc / SPD' }
    if ($mode -match 'Fastboot|Google') { return 'ADB العام (Google/Universal)' }
    if ($mode -match 'Huawei|Honor') { return 'Huawei / Honor HDB' }
    if ($mode -match 'Apple') { return 'Apple Mobile Device' }
    if ($mode -match 'Xiaomi|Oppo|Realme|OnePlus|Vivo|Motorola|LG|Sony|ZTE|Lenovo|HTC|Asus|Nokia') { return 'ADB العام (Google/Universal)' }
    return ''
}
function T-ModeWatch {
    $mins = 15
    Head ('كاشف وضع الفلاش — شغّال ' + $mins + ' دقيقة (زر «إيقاف» لإنهائه)')
    Say '  وصّل الجوال بالوضع المطلوب (BROM / Preloader / EDL / Download / Fastboot) — بتسمع صوت وبيطلع اسم الوضع والمنفذ' 'dim'
    $prev = Snap-Usb
    $seen = @{}
    $end = (Get-Date).AddMinutes($mins)
    while ((Get-Date) -lt $end -and -not (Stopping)) {
        Start-Sleep -Milliseconds 700
        $now = Snap-Usb
        foreach ($k in $now.Keys) {
            if ($prev.ContainsKey($k)) { continue }
            $mode = Phone-Mode $k
            if (-not $mode) { continue }
            Start-Sleep -Milliseconds 1300
            $err = 0; try { $err = [int](Get-CimInstance Win32_PnPEntity -Filter ("DeviceID='" + $k.Replace('\', '\\').Replace("'", "\'") + "'") -ErrorAction Stop).ConfigManagerErrorCode } catch { $err = $now[$k].Err }
            $com = if ($now[$k].Name -match '\((COM\d+)\)') { $matches[1] } else { '' }
            $seen[$k] = Get-Date
            $line = (Get-Date -Format 'HH:mm:ss') + '  ▲ ' + $mode + $(if ($com) { '   ·   ' + $com } else { '' })
            if ($err -eq 0) { OK ($line + '   ·   التعريف ✔'); Emit 'beep' 'ok' }
            else {
                BAD ($line + '   ·   التعريف ناقص (code ' + $err + ')')
                $hint = Mode-DriverHint $mode
                if ($hint) { NOTE ('ثبّت تعريف ' + $hint + ' من: الجوال ← صحة التعاريف') }
                Emit 'beep' 'warn'
            }
            NOTE $now[$k].Name
        }
        foreach ($k in $prev.Keys) {
            if ($now.ContainsKey($k) -or -not $seen.ContainsKey($k)) { continue }
            $sec = [math]::Round(((Get-Date) - $seen[$k]).TotalSeconds, 1)
            Say ('  ' + (Get-Date -Format 'HH:mm:ss') + '  ▼ انفصل بعد ' + $sec + ' ثانية   ' + $prev[$k].Name) 'warn'
            if ($sec -lt 5 -and (Phone-Mode $k) -match 'Preloader') { NOTE 'Preloader بيضل ثواني قليلة — خلّي أداتك جاهزة (Start) قبل ما توصل الجوال' }
            $seen.Remove($k)
        }
        $prev = $now
        Prog ('الكاشف شغّال — باقي ' + [math]::Max(0, [math]::Round(($end - (Get-Date)).TotalMinutes, 1)) + ' دقيقة')
    }
    Prog ''
    Say '  انتهى الكاشف' 'dim'
}

# ------------------------------------------------------------ DRIVER HEALTH  (v9.4)
function Get-DriverPackages {
    # pnputil prints the same fields in the same order on every Windows language
    # (Published, Original, Provider, Class, ...). Read them by POSITION, not by the
    # English labels, which are translated on Arabic / Turkish Windows.
    $r = Run-Exe 'pnputil.exe' '/enum-drivers' -Quiet -TimeoutSec 120
    $list = New-Object System.Collections.Generic.List[object]
    $vals = New-Object System.Collections.Generic.List[string]
    $flush = {
        if ($vals.Count -ge 4) {
            $ver = ''
            foreach ($v in $vals) { if ($v -match '\s(\d+\.\d+\.\d+(\.\d+)?)$') { $ver = $matches[1] } }
            $list.Add([pscustomobject]@{ Published = $vals[0]; Original = $vals[1]; Provider = $vals[2]; ClassName = $vals[3]; Version = $ver })
        }
    }
    foreach ($l in $r.Lines) {
        $i = $l.IndexOf(':'); if ($i -lt 1) { continue }
        $val = $l.Substring($i + 1).Trim()
        if ($val -match '^oem\d+\.inf$') { & $flush; $vals.Clear() }
        if ($vals.Count -gt 0 -or $val -match '^oem\d+\.inf$') { $vals.Add($val) }
    }
    & $flush
    return $list
}
$DrvFamilies = @(
    @{ k = 'samsung'; t = 'Samsung';                    d = 'MTP · ADB · Modem · Download (Odin)' },
    @{ k = 'mtk';     t = 'MediaTek';                   d = 'VCOM · Preloader · BROM' },
    @{ k = 'qc';      t = 'Qualcomm';                   d = 'EDL 9008 · Diag' },
    @{ k = 'spd';     t = 'Unisoc / SPD';               d = 'SPD Download' },
    @{ k = 'adb';     t = 'ADB / Fastboot العام';       d = 'Google · Universal ADB' },
    @{ k = 'huawei';  t = 'Huawei';                     d = 'HDB' },
    @{ k = 'apple';   t = 'Apple';                      d = 'iPhone · 3uTools · iTunes' },
    @{ k = 'mtp';     t = 'MTP (نقل الملفات)';          d = 'تعريف ويندوز الأصلي' },
    @{ k = 'libusb';  t = 'libusb';                     d = 'تحتاجه TR Tools'; info = $true },
    @{ k = 'usbdk';   t = 'UsbDk';                      d = 'تحتاجه Chimera'; info = $true }
)
function Test-DrvFamily([string]$k, $pk) {
    $by = { param($rx) @($pk | Where-Object { "$($_.Provider) $($_.Original)" -match $rx }) }
    switch ($k) {
        'samsung' { $s = @(Get-Service -Name 'dg_ssudbus', 'ssudmdm' -ErrorAction SilentlyContinue); $p = & $by '(?i)samsung'; return @{ ok = ($s.Count -gt 0 -or $p.Count -gt 0); detail = $(if ($s.Count) { 'خدمة ' + ($s[0].Name) } elseif ($p.Count) { $p[0].Original + ' ' + $p[0].Version } else { 'غير مثبّت' }) } }
        'mtk'     { $p = & $by '(?i)mediatek|mtk'; return @{ ok = ($p.Count -gt 0); detail = $(if ($p.Count) { ($p | Select-Object -First 2 | ForEach-Object { $_.Original }) -join ', ' } else { 'غير مثبّت' }) } }
        'qc'      { $p = & $by '(?i)qualcomm|qcser|qdloader'; return @{ ok = ($p.Count -gt 0); detail = $(if ($p.Count) { ($p | Select-Object -First 2 | ForEach-Object { $_.Original }) -join ', ' } else { 'غير مثبّت' }) } }
        'spd'     { $p = & $by '(?i)spreadtrum|unisoc|sprd|sciu2s'; return @{ ok = ($p.Count -gt 0); detail = $(if ($p.Count) { ($p | Select-Object -First 2 | ForEach-Object { $_.Original }) -join ', ' } else { 'غير مثبّت' }) } }
        'adb'     { $p = & $by '(?i)google|clockworkmod|android_winusb|androidwinusb|adb'; return @{ ok = ($p.Count -gt 0); detail = $(if ($p.Count) { ($p | Select-Object -First 2 | ForEach-Object { $_.Original }) -join ', ' } else { 'غير مثبّت — بعض الجوالات ما بيظهر ADB' }) } }
        'huawei'  { $p = & $by '(?i)huawei'; return @{ ok = ($p.Count -gt 0); detail = $(if ($p.Count) { $p[0].Original } else { 'غير مثبّت' }) } }
        'apple'   { $s = Get-Service -Name 'Apple Mobile Device Service' -ErrorAction SilentlyContinue; $p = & $by '(?i)apple'; return @{ ok = ([bool]$s -or $p.Count -gt 0); detail = $(if ($s) { 'خدمة Apple: ' + $s.Status } elseif ($p.Count) { $p[0].Original } else { 'غير مثبّت' }) } }
        'mtp'     { $ok = Test-Path (Join-Path $env:SystemRoot 'INF\wpdmtp.inf'); $f = @((Get-ItemProperty -Path $WpdClass -Name UpperFilters, LowerFilters -ErrorAction SilentlyContinue).PSObject.Properties | Where-Object { $_.Name -match 'Filters$' -and $_.Value }); return @{ ok = ($ok -and $f.Count -eq 0); detail = $(if (-not $ok) { 'wpdmtp.inf مفقود' } elseif ($f.Count) { 'في فلتر غريب على فئة MTP' } else { 'سليم' }) } }
        'libusb'  { $p = & $by '(?i)libusb'; return @{ ok = ($p.Count -gt 0); detail = $(if ($p.Count) { $p[0].Original + ' ' + $p[0].Version } else { 'غير موجود (عادي إذا ما بتستعمل TR Tools)' }) } }
        'usbdk'   { $s = Get-Service -Name 'UsbDk' -ErrorAction SilentlyContinue; return @{ ok = [bool]$s; detail = $(if ($s) { 'موجود (' + $s.Status + ')' } else { 'غير موجود (Chimera بتثبّته لحالها)' }) } }
    }
    return @{ ok = $false; detail = '' }
}
function T-DriverHealth {
    Start-Report 'DRIVER HEALTH'
    Head 'صحة تعاريف الجوالات'
    Prog 'قراءة مخزن التعاريف…'
    $pk = @(Get-DriverPackages)
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($f in $DrvFamilies) {
        $r = Test-DrvFamily $f.k $pk
        $rows.Add(@{ k = $f.k; t = $f.t; d = $f.d; ok = [bool]$r.ok; info = [bool]$f.info; detail = "$($r.detail)" })
        if ($r.ok) { OK ($f.t + '  —  ' + $r.detail) } elseif ($f.info) { NOTE ($f.t + '  —  ' + $r.detail) } else { WARN ($f.t + '  —  ' + $r.detail) }
    }
    Say ''; Say 'أجهزة موصولة الآن بدون تعريف:' 'h'
    $miss = @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 -and $_.DeviceID -match '^USB\\' })
    if ($miss.Count -eq 0) { OK 'لا يوجد' }
    foreach ($m in $miss) { $md = Phone-Mode $m.DeviceID; WARN ($m.Name + $(if ($md) { '   [' + $md + ' ← ' + (Mode-DriverHint $md) + ']' } else { '' }) + '   code ' + $m.ConfigManagerErrorCode) }
    Prog ''
    Emit 'drvhealth' $rows.ToArray()   # ToArray, never the @() operator: on a List[object] it throws "Argument types do not match" in Windows PowerShell 5.1
    Summary
    Save-Report 'Driver-Health.txt'
}
function T-DriverFix {
    $k = "$TaskArg"
    $page = @{ mtk = @('MediaTek', 'https://www.hovatek.com/forum/thread-16640.html'); qc = @('Qualcomm', 'https://www.hovatek.com/forum/thread-16965.html'); spd = @('Unisoc-SPD', 'https://www.hovatek.com/forum/thread-16832.html') }
    switch ($k) {
        'samsung' { Head 'تثبيت تعريف سامسونج'; [void](WG-Install 'Samsung.SmartSwitch' 'Samsung Smart Switch + تعريف سامسونج') }
        'adb'     { Head 'تثبيت تعريف ADB العام'; [void](WG-Install 'ClockworkMod.UniversalADBDriver' 'Universal ADB Driver') }
        'huawei'  { Head 'تثبيت تعريف هواوي'; [void](WG-Install 'Huawei.HiSuite' 'Huawei HiSuite + HDB') }
        'apple'   { Head 'تثبيت تعريف آبل'; [void](WG-Install 'Apple.AppleMobileDeviceSupport' 'Apple Mobile Device Support') }
        'mtp'     { T-SamsungFix }
        { $page.ContainsKey($_) } {
            $dir = Join-Path $DrvDir $page[$k][0]
            Head ('تثبيت تعريف ' + $page[$k][0])
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            $infs = @(Get-ChildItem -Path $dir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)
            if ($infs.Count -eq 0) {
                WARN ('ما في ملفات تعريف بالمجلد: ' + $dir)
                NOTE 'نزّل التعريف من الصفحة اللي انفتحت، فكّ ضغطه بهالمجلد، وارجع اضغط الزر'
                Emit 'open' $dir; Emit 'url' $page[$k][1]
                return
            }
            $ok = 0; $fail = 0
            foreach ($i in $infs) { $r = Run-Exe 'pnputil.exe' ("/add-driver `"" + $i.FullName + "`" /install") -Quiet -TimeoutSec 180; if ($r.Code -eq 0 -or $r.Code -eq 259) { $ok++ } else { $fail++ } }
            OK ("ثُبّت " + $ok + " · فشل " + $fail)
            if ($fail) { NOTE 'التعريف غير الموقّع: أدوات ويندوز ← «إعادة تشغيل متقدمة» ← خيار 7' }
        }
        default   { NOTE 'هالتعريف بيتثبّت مع أداته (TR Tools / Chimera)' }
    }
}

function T-FixMtp {
    Head 'إصلاح MTP وتركيب الحارس'
    $infs = Find-MtpInf
    if ($infs.Count -eq 0) { BAD 'لا يوجد تعريف MTP على هذا الويندوز'; return }
    foreach ($i in $infs) { [void](Run-Exe 'pnputil.exe' ("/add-driver `"" + $i + "`" /install") -Quiet -TimeoutSec 120) }
    OK ("حزمة التعريف: " + (($infs | ForEach-Object { Split-Path $_ -Leaf }) -join ', '))
    foreach ($x in (Repair-MtpFilters)) { OK ("أُزيل: " + $x) }
    foreach ($s in 'WpdBusEnum', 'SCardSvr', 'ScDeviceEnum') { if (Get-Service -Name $s -ErrorAction SilentlyContinue) { Start-Service -Name $s -ErrorAction SilentlyContinue } }
    $n = Invoke-MtpForce -Infs $infs -Cool $null
    if ($n -gt 0) { OK ("انصلح " + $n + " جهاز الآن") } else { $left = @(Get-BrokenMtp); if ($left.Count -eq 0) { OK 'ما في MTP معطوب حالياً' } else { foreach ($d in $left) { WARN ("لسّا معطوب: " + $d.FriendlyName) } } }
    T-InstallWatcher
}
function T-InstallWatcher {
    Head 'حارس MTP الدائم'
    try {
        Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue
        $act = Watcher-Action
        $trg = New-ScheduledTaskTrigger -AtStartup
        $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)
        $set.ExecutionTimeLimit = 'PT0S'
        Register-ScheduledTask -TaskName $WatchTask -Action $act -Trigger $trg -Principal $pri -Settings $set -Force -ErrorAction Stop | Out-Null
        Start-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue
        OK 'الحارس مركّب ويشتغل مع الويندوز — أي جوال بيتعرّف تلقائياً خلال ثوانٍ'
    } catch { BAD ("تعذّر تركيب الحارس: " + $_.Exception.Message) }
}
function T-Unwatch {
    Head 'إزالة حارس MTP'
    Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match '-Watch' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    OK 'انشال الحارس'
}
function T-UsbDk {
    # v9.4.1: SAFE removal. Deleting the UsbDk service while 'UsbDk' stays in the USB-class
    # UpperFilters leaves a dangling filter -> every USB hub fails (Code 19/39) after reboot,
    # keyboard and mouse included. So: official uninstaller first, filter cleanup always.
    Head 'إزالة UsbDk الغريب بأمان — تحضير لتثبيت نسخة Chimera'
    foreach ($pn in 'ChimeraTool', 'Chimera', 'DFTPro', 'EFT', 'TRTools') { Get-Process -Name $pn -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
    $bk = Join-Path $LogDir ('RegBackup_USB_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.reg')
    [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}`" `"" + $bk + "`" /y") -Quiet -TimeoutSec 30)
    NOTE ('نسخة من فلاتر USB: ' + $bk)
    $svc = Get-Service -Name UsbDk -ErrorAction SilentlyContinue
    $up = @((Get-ItemProperty -Path $UsbClass -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters | Where-Object { $_ })
    Say ('  الوضع الحالي: خدمة UsbDk ' + $(if ($svc) { 'موجودة' } else { 'غير موجودة' }) + '   ·   فلاتر USB = ' + $(if ($up.Count) { $up -join ', ' } else { 'لا شيء' })) 'dim'
    $removed = $false
    # 1) official MSI uninstaller (removes service + filter together)
    foreach ($rk in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*') {
        foreach ($a in @(Get-ItemProperty -Path $rk -ErrorAction SilentlyContinue | Where-Object { "$($_.DisplayName)" -match '(?i)usbdk' })) {
            if ($a.PSChildName -match '^\{[0-9A-Fa-f\-]{36}\}$') {
                Say ('  إزالة رسمية: ' + $a.DisplayName + ' ' + $a.DisplayVersion) 'h'
                $r = Run-Exe 'msiexec.exe' ('/x ' + $a.PSChildName + ' /qn /norestart') -Quiet -TimeoutSec 180
                if ($r.Code -in 0, 1605, 3010) { OK ('أُزيل عبر المثبّت الرسمي (code ' + $r.Code + ')'); $removed = $true } else { WARN ('المثبّت رجّع code ' + $r.Code) }
            }
        }
    }
    # 2) UsbDk's own controller
    if (-not $removed -and (Get-Service -Name UsbDk -ErrorAction SilentlyContinue)) {
        $ctl = @(Get-ChildItem -Path "$env:ProgramFiles\UsbDk*", "${env:ProgramFiles(x86)}\UsbDk*" -Filter UsbDkController.exe -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1)
        if ($ctl.Count) { $r = Run-Exe $ctl[0].FullName '-u' -Quiet -TimeoutSec 120; if ($r.Code -eq 0) { OK 'أُزيل عبر UsbDkController -u'; $removed = $true } }
    }
    # 3) manual: filter FIRST, then the service
    if (Get-Service -Name UsbDk -ErrorAction SilentlyContinue) {
        $up = @((Get-ItemProperty -Path $UsbClass -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters | Where-Object { $_ })
        $keep = @($up | Where-Object { $_ -ne 'UsbDk' })
        try {
            if ($keep.Count) { Set-ItemProperty -Path $UsbClass -Name UpperFilters -Value ([string[]]$keep) -Type MultiString -ErrorAction Stop }
            elseif ($up.Count) { Remove-ItemProperty -Path $UsbClass -Name UpperFilters -Force -ErrorAction Stop }
            OK 'UsbDk انشال من فلاتر USB'
            [void](Run-Exe 'sc.exe' 'stop UsbDk' -Quiet -TimeoutSec 30); Start-Sleep 1
            [void](Run-Exe 'sc.exe' 'delete UsbDk' -Quiet -TimeoutSec 30); OK 'خدمة UsbDk انحذفت'
        } catch { BAD ('تعذّر تعديل الفلاتر — ما لمست الخدمة: ' + $_.Exception.Message) }
    }
    # 4) safety net: never leave a filter whose service is gone
    $fx = Repair-MtpFilters
    foreach ($x in $fx) { OK ('تنظيف فلتر يتيم: ' + $x) }
    $up = @((Get-ItemProperty -Path $UsbClass -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters | Where-Object { $_ })
    $bad = @($up | Where-Object { -not (Svc-Exists $_) })
    if ($bad.Count) { BAD ('لسّا في فلتر يتيم: ' + ($bad -join ', ') + ' — لا تعمل ريستارت، ابعت التقرير') } else { OK ('فلاتر USB سليمة: ' + $(if ($up.Count) { $up -join ', ' } else { 'لا شيء' })) }
    $ghosts = @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VID_2B23&PID_CAFE|USBDK' -and $_.Present -eq $false })
    $g = 0; foreach ($d in $ghosts) { $r = Run-Exe 'pnputil.exe' ("/remove-device `"" + $d.InstanceId + "`"") -Quiet -TimeoutSec 30; if ($r.Code -eq 0) { $g++ } }
    if ($g) { OK ("انمسح " + $g + " مدخل UsbDk وهمي") }
    Say ''; Say '  الخطوات: 1) ريستارت   2) Chimera بزر يمين ← Run as administrator   3) Settings ← Drivers ← ثبّت UsbDk' 'warn'
    NOTE 'رسالة UsbDk بتخص وضع MTK BootROM بس — ADB و EDL و Download شغّالين بدونها'
}

# ------------------------------------------------------------ customer backup (root only)
function T-Backup {
    Head 'نسخة احتياطية للجهاز'
    if (-not (Need-Adb)) { return }
    $name = "$TaskArg"; if (-not $name) { $name = 'زبون' }
    $safe = ($name -replace '[\\/:*?"<>|]', '_').Trim()
    $dst = Join-Path $BkRoot ($safe + '_' + (Get-Date -Format 'yyyy-MM-dd_HHmm'))
    New-Item -ItemType Directory -Path $dst -Force | Out-Null
    Prog 'خصائص الجهاز…'; $r = Adb-Run 'shell getprop' -Quiet -TimeoutSec 40; [System.IO.File]::WriteAllText((Join-Path $dst 'getprop.txt'), ($r.Lines -join "`r`n"), [System.Text.Encoding]::UTF8); OK 'خصائص الجهاز'
    Prog 'قائمة التطبيقات…'; $r = Adb-Run 'shell pm list packages -f' -Quiet -TimeoutSec 60; [System.IO.File]::WriteAllText((Join-Path $dst 'packages.txt'), ($r.Lines -join "`r`n"), [System.Text.Encoding]::UTF8); OK 'قائمة التطبيقات'
    foreach ($ns in 'global', 'secure', 'system') { $r = Adb-Run ("shell settings list " + $ns) -Quiet -TimeoutSec 30; [System.IO.File]::WriteAllText((Join-Path $dst ("settings-" + $ns + ".txt")), ($r.Lines -join "`r`n"), [System.Text.Encoding]::UTF8) }
    OK 'الإعدادات'
    try {
        $gp = (Get-Content -LiteralPath (Join-Path $dst 'getprop.txt') -Raw -Encoding UTF8)
        function GP([string]$n) { if ($gp -match ("\[" + [regex]::Escape($n) + "\]:\s*\[([^\]]*)\]")) { return $matches[1].Trim() }; return '' }
        $imei = Get-Imei
        $id = @('ALYMAN TECH - بطاقة هوية الجهاز قبل الشغل', ('التاريخ   : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm')), '',
                ('الماركة   : ' + (GP 'ro.product.brand')), ('الموديل   : ' + (GP 'ro.product.model')), ('الاسم البرمجي: ' + (GP 'ro.product.device')),
                ('السيريال  : ' + (GP 'ro.serialno')), ('أندرويد   : ' + (GP 'ro.build.version.release')), ('البناء    : ' + (GP 'ro.build.display.id')),
                ('Baseband  : ' + (GP 'gsm.version.baseband')), ('IMEI      : ' + $(if ($imei) { $imei } else { 'غير مقروء عبر ADB — اكتبه من الملصق/‏*#06#' })), '',
                'بعد الإصلاح: قارن IMEI و Baseband مع هالبطاقة — لازم يطابقوا الملصق الأصلي.')
        [System.IO.File]::WriteAllLines((Join-Path $dst 'IDENTITY.txt'), $id, (New-Object System.Text.UTF8Encoding $true))
        OK ('بطاقة هوية الجهاز: IMEI ' + $(if ($imei) { $imei } else { 'غير مقروء' }) + ' · Baseband ' + (GP 'gsm.version.baseband'))
    } catch { }
    $rr = Adb-Run 'shell su -c id' -Quiet -TimeoutSec 12
    if (-not ($rr -and (($rr.Lines -join ' ') -match 'uid=0'))) {
        WARN 'لا يوجد روت — adb ما بيقدر يسحب أقسام NVRAM/EFS'
        $note = @('ALYMAN TECH - ملاحظة النسخ', '', 'الجهاز بلا روت، فما انسحبت أقسام NVRAM/EFS/persist عبر adb.', 'انحفظ: خصائص الجهاز + قائمة التطبيقات + الإعدادات.', '', 'قبل الفلاش خذ نسخة الأقسام من أداتك المدفوعة واحفظها بنفس هذا المجلد:', '  Chimera: Backup > NVRAM/EFS   ·   DFT: Backup NVRAM/Security', '  EFT: Backup EFS/NVRAM        ·   TR: Backup Security')
        [System.IO.File]::WriteAllLines((Join-Path $dst 'READ-ME-FIRST.txt'), $note, (New-Object System.Text.UTF8Encoding $true))
    } else {
        OK 'يوجد روت — سحب الأقسام'
        $base = ''
        foreach ($p in '/dev/block/by-name', '/dev/block/platform/bootdevice/by-name', '/dev/block/mmcblk0/by-name') {
            $t = Adb-Run ("shell su -c `"ls " + $p + "`"") -Quiet -TimeoutSec 20
            if ($t -and (($t.Lines -join ' ') -notmatch 'No such file')) { $base = $p; break }
        }
        if ($base) {
            $names = 'nvram', 'nvdata', 'nvcfg', 'protect1', 'protect2', 'proinfo', 'seccfg', 'modemst1', 'modemst2', 'fsg', 'fsc', 'efs', 'persist'
            [void](Adb-Run 'shell su -c "mkdir -p /sdcard/ALYMAN_bk"' -Quiet -TimeoutSec 15)
            $n = 0
            foreach ($p in $names) { if (Stopping) { break }; Prog ("dd " + $p); $x = Adb-Run ("shell su -c `"dd if=" + $base + "/" + $p + " of=/sdcard/ALYMAN_bk/" + $p + ".img`"") -Quiet -TimeoutSec 60; if ($x) { $n++ } }
            $a = Adb-Path; if ($a) { [void](Run-Exe $a ("pull /sdcard/ALYMAN_bk `"" + (Join-Path $dst 'partitions') + "`"") -Quiet -TimeoutSec 300) }
            [void](Adb-Run 'shell su -c "rm -rf /sdcard/ALYMAN_bk"' -Quiet -TimeoutSec 20)
            OK ("انسحب " + $n + " قسم")
        } else { WARN 'مجلد by-name غير موجود — تخطّي الأقسام' }
    }
    Prog ''
    OK ("انتهت النسخة: " + $dst)
    Emit 'backup' @{ path = $dst; name = $safe; imei = "$imei" }
}

# ==================================================================
#  SYSTEM  -  build EXE, run action dispatcher
# ==================================================================
function T-BuildExe {
    Head 'بناء نسخة EXE من الأداة'
    if (-not $Ctx.AppPath -or $Ctx.IsExe) { WARN 'ابنِ الـ EXE من نسخة السكربت (ALYMAN.ps1) لا من الـ EXE نفسه'; return }
    $src = $Ctx.AppPath
    $out = Join-Path $Ctx.AppDir 'ALYMAN.exe'
    if (-not (Get-Module -ListAvailable -Name ps2exe)) {
        Say 'تثبيت وحدة ps2exe (مرة واحدة، من معرض PowerShell)…' 'h'
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
            if (-not (Get-PackageProvider -Name NuGet -ErrorAction SilentlyContinue)) { Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope CurrentUser -ErrorAction Stop | Out-Null }
            Install-Module ps2exe -Scope CurrentUser -Force -AllowClobber -ErrorAction Stop
            OK 'ثُبّتت ps2exe'
        } catch { BAD ('تعذّر تثبيت ps2exe (انترنت؟): ' + $_.Exception.Message); NOTE 'بدون انترنت: تقدر تستمر باستعمال ALYMAN.bat وهو يشغّل السكربت مباشرة'; return }
    }
    try { Import-Module ps2exe -ErrorAction Stop } catch { BAD $_.Exception.Message; return }
    Prog 'التحويل إلى EXE…'
    $icon = Join-Path $Ctx.AppDir 'alyman.ico'
    $p = @{ inputFile = $src; outputFile = $out; noConsole = $true; requireAdmin = $true; STA = $true; title = 'ALYMAN TECH'; product = 'ALYMAN TECH'; company = 'اليمان للاتصالات'; version = ($Ctx.Ver + '.0.0'); noOutput = $true; noError = $true }
    if (Test-Path $icon) { $p.iconFile = $icon }
    try {
        Invoke-ps2exe @p
        if (Test-Path $out) { OK ('تم! النسخة التنفيذية: ' + $out); NOTE 'شغّلها بدبل كليك (بتطلب صلاحيات المسؤول تلقائياً). أنشئ لها اختصاراً على سطح المكتب.'; Emit 'open' $Ctx.AppDir }
        else { BAD 'انتهى التحويل لكن ملف EXE لم يظهر' }
    } catch { BAD ('فشل التحويل: ' + $_.Exception.Message) }
    Prog ''
}


# ==================================================================
#  v10  -  DEVICE DOCTOR  (every Device Manager problem code -> meaning + fix)
#  codes: learn.microsoft.com/windows-hardware/drivers/install/device-manager-error-messages
# ==================================================================
$DevCodes = @{
    1  = @('الجهاز غير مضبوط — التعريف ناقص أو غير مكتمل', 'reinstall')
    3  = @('التعريف تالف أو الذاكرة لا تكفي', 'reinstall')
    9  = @('معلومات الجهاز بالريجستري غير صالحة', 'reinstall')
    10 = @('الجهاز لا يستطيع البدء', 'reinstall')
    12 = @('تعارض موارد مع جهاز آخر', 'reinstall')
    14 = @('يحتاج إعادة تشغيل الكمبيوتر ليعمل', 'reboot')
    16 = @('ويندوز لم يتعرّف على كل موارد الجهاز', 'reinstall')
    18 = @('يجب إعادة تثبيت التعريف', 'reinstall')
    19 = @('إعدادات الجهاز بالريجستري تالفة — غالباً فلتر يتيم', 'filters')
    21 = @('ويندوز يزيل الجهاز الآن', 'reboot')
    22 = @('الجهاز معطَّل', 'enable')
    24 = @('الجهاز غير موجود أو تعريفه غير مكتمل', 'reinstall')
    28 = @('لا يوجد تعريف مثبّت لهذا الجهاز', 'driver')
    29 = @('الجهاز معطَّل من إعدادات BIOS', 'bios')
    31 = @('ويندوز لا يستطيع تحميل التعريف المطلوب', 'filters')
    32 = @('خدمة التعريف معطَّلة', 'filters')
    33 = @('ويندوز لم يحدّد موارد الجهاز', 'reinstall')
    34 = @('الجهاز يحتاج ضبطاً يدوياً', 'none')
    35 = @('BIOS الكمبيوتر يحتاج تحديثاً لهذا الجهاز', 'bios')
    36 = @('تعارض IRQ — يُضبط من BIOS', 'bios')
    37 = @('التعريف فشل لحظة تشغيله', 'reinstall')
    38 = @('نسخة قديمة من التعريف ما زالت بالذاكرة', 'reboot')
    39 = @('التعريف تالف أو مفقود', 'filters')
    40 = @('مفتاح خدمة التعريف ناقص بالريجستري', 'reinstall')
    41 = @('التعريف تحمّل لكن ويندوز لم يجد الجهاز', 'reinstall')
    42 = @('جهاز مكرَّر بنفس المعرّف', 'reinstall')
    43 = @('الجهاز بلّغ عن عطل فأوقفه ويندوز — كابل · منفذ · أو هاردوير', 'reinstall')
    44 = @('برنامج أو خدمة أوقفت الجهاز', 'restart')
    45 = @('الجهاز غير موصول حالياً', 'none')
    46 = @('ويندوز يُطفأ — الجهاز غير متاح الآن', 'reboot')
    47 = @('الجهاز مجهَّز للإزالة الآمنة — افصله وأعد توصيله', 'none')
    48 = @('التعريف محظور لأن فيه مشاكل معروفة', 'driver')
    49 = @('سجل النظام (Registry) تجاوز الحد المسموح', 'none')
    50 = @('ويندوز لم يطبّق كل خصائص الجهاز', 'reinstall')
    51 = @('الجهاز ينتظر جهازاً آخر ليبدأ', 'none')
    52 = @('ويندوز لا يستطيع التحقق من توقيع التعريف', 'sign')
    53 = @('محجوز لمصحّح النواة', 'none')
    54 = @('فشل إعادة ضبط الجهاز', 'reboot')
    56 = @('ويندوز ما زال يضبط فئة هذا الجهاز', 'reboot')
}
$DevFixLabels = @{ reinstall = 'إعادة تعريف الجهاز'; filters = 'إصلاح الفلاتر وإعادة التعريف'; enable = 'تفعيل الجهاز'; restart = 'إعادة تشغيل الجهاز'
                   driver = 'تثبيت التعريف'; sign = 'حل التوقيع الرقمي'; reboot = 'يحتاج إعادة تشغيل'; bios = 'يُحل من BIOS'; none = '' }
function Mode-Family([string]$mode) {
    if ($mode -match 'MediaTek') { return 'mtk' }
    if ($mode -match 'Qualcomm') { return 'qc' }
    if ($mode -match 'Samsung') { return 'samsung' }
    if ($mode -match 'Unisoc|SPD') { return 'spd' }
    if ($mode -match 'Fastboot|Google') { return 'adb' }
    if ($mode -match 'Huawei|Honor') { return 'huawei' }
    if ($mode -match 'Apple') { return 'apple' }
    if ($mode -match 'Xiaomi|Oppo|Realme|OnePlus|Vivo|Motorola|LG|Sony|ZTE|Lenovo|HTC|Asus|Nokia') { return 'adb' }
    return ''
}
function Get-ProblemDevices {
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($b in @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 -and $_.ConfigManagerErrorCode -ne 45 -and -not ($_.ConfigManagerErrorCode -eq 24 -and "$($_.Name)" -match 'PS/2') })) {   # PS/2 ghosts from BIOS on USB-keyboard PCs are harmless
        $c = [int]$b.ConfigManagerErrorCode
        $info = $DevCodes[$c]; if (-not $info) { $info = @('مشكلة غير مصنّفة', 'reinstall') }
        $mode = Phone-Mode "$($b.DeviceID)"
        $fix = $info[1]
        $hw = ''; try { $hw = "$(@($b.HardwareID)[0])" } catch { }
        $rows.Add(@{ id = "$($b.DeviceID)"; name = $(if ($b.Name) { "$($b.Name)" } else { 'جهاز غير معروف' }); cls = "$($b.PNPClass)"; guid = "$($b.ClassGuid)"; code = $c
                     msg = $info[0]; fix = $fix; fixLabel = "$($DevFixLabels[$fix])"; mode = "$mode"; fam = (Mode-Family "$mode"); hw = $hw })
    }
    return , $rows
}
function Repair-ClassFilters([string]$classGuid) {
    $done = New-Object System.Collections.Generic.List[string]
    if ($classGuid -notmatch '^\{[0-9A-Fa-f\-]{36}\}$') { return , $done }
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\' + $classGuid
    foreach ($f in 'UpperFilters', 'LowerFilters') {
        $v = @((Get-ItemProperty -Path $key -Name $f -ErrorAction SilentlyContinue).$f | Where-Object { $_ })
        if ($v.Count -eq 0) { continue }
        $drop = @($v | Where-Object { -not (Svc-Exists $_) })
        if ($drop.Count -eq 0) { continue }
        $keep = @($v | Where-Object { Svc-Exists $_ })
        try {
            if ($keep.Count) { Set-ItemProperty -Path $key -Name $f -Value ([string[]]$keep) -Type MultiString -ErrorAction Stop }
            else { Remove-ItemProperty -Path $key -Name $f -Force -ErrorAction Stop }
            $done.Add($f + ' : ' + ($drop -join ', '))
        } catch { }
    }
    return , $done
}
function T-DevDoctor {
    Start-Report 'DEVICE DOCTOR'
    Head 'حلّال التعاريف — كل جهاز فيه مشكلة مع سببها وحلّها'
    Prog 'قراءة مدير الأجهزة…'
    $rows = Get-ProblemDevices
    if ($rows.Count -eq 0) { OK 'مدير الأجهزة نظيف — لا يوجد أي جهاز فيه مشكلة' }
    foreach ($r in $rows) {
        Say ''
        Say ('   ' + $r.name + $(if ($r.mode) { '   [' + $r.mode + ']' } else { '' })) 'warn'
        Say ('     Code ' + $r.code + ' : ' + $r.msg)
        if ($r.fixLabel) { Say ('     الحل : ' + $r.fixLabel) 'ok' }
        Say ('     ' + $r.id) 'dim'
        $script:Todo++
    }
    Prog ''
    Emit 'devprob' $rows.ToArray()
    Summary
    Save-Report 'DEVICE-DOCTOR.txt'
}
function T-DevFix {
    # arg: "<action>|<InstanceId>"   action = auto | reinstall | filters | enable | restart | driver
    $a = "$TaskArg"; $i = $a.IndexOf('|')
    if ($i -lt 1) { BAD 'طلب غير صالح'; return }
    $act = $a.Substring(0, $i); $id = $a.Substring($i + 1)
    $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if (-not $dev) { WARN 'الجهاز لم يعد موجوداً — ربما انفصل'; T-DevDoctor; return }
    $code = [int]$dev.ConfigManagerErrorCode
    if ($act -eq 'auto') { $inf = $DevCodes[$code]; $act = if ($inf) { $inf[1] } else { 'reinstall' } }
    Head ('إصلاح: ' + $dev.Name + '   (Code ' + $code + ')')
    $q = '"' + $id + '"'
    switch ($act) {
        'enable'  { $r = Run-Exe 'pnputil.exe' ('/enable-device ' + $q) -Quiet -TimeoutSec 60; if ($r.Code -ne 0) { try { Enable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop } catch { } }; OK 'طُلب تفعيل الجهاز' }
        'restart' { [void](Run-Exe 'pnputil.exe' ('/restart-device ' + $q) -Quiet -TimeoutSec 60); OK 'أُعيد تشغيل الجهاز' }
        'filters' {
            $bk = Join-Path $LogDir ('RegBackup_Class_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.reg')
            if ("$($dev.ClassGuid)" -match '^\{') { [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\" + $dev.ClassGuid + "`" `"" + $bk + "`" /y") -Quiet -TimeoutSec 30); NOTE ('نسخة من مفتاح الفئة: ' + $bk) }
            $fx = Repair-ClassFilters "$($dev.ClassGuid)"
            if ($fx.Count) { foreach ($x in $fx) { OK ('أُزيل فلتر يتيم — ' + $x) } } else { NOTE 'لا يوجد فلتر يتيم بفئة الجهاز — نكمل بإعادة التعريف' }
            if ($dev.ClassGuid -match '(?i)EEC5AD98|36FC9E60' -or $id -match 'MS_COMP_MTP') { foreach ($x in (Repair-MtpFilters)) { OK ('MTP/USB — ' + $x) } }
            [void](Run-Exe 'pnputil.exe' ('/remove-device ' + $q) -Quiet -TimeoutSec 60)
            [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90)
            OK 'أُعيد تعريف الجهاز'
        }
        'driver' {
            $mode = Phone-Mode $id; $fam = Mode-Family "$mode"
            if ($fam) { NOTE ('جهاز جوال: ' + $mode); $script:TaskArg = $fam; T-DriverFix }
            else {
                $infs = @(Get-ChildItem -Path $DrvDir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)
                if ($infs.Count) {
                    Say ('تجربة ' + $infs.Count + ' تعريف من مجلد Drivers…') 'h'
                    [void](Run-Exe 'pnputil.exe' ("/add-driver `"" + (Join-Path $DrvDir '*.inf') + "`" /subdirs /install") -Quiet -TimeoutSec 600)
                }
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90)
                $hw = ''; try { $hw = "$(@($dev.HardwareID)[0])" } catch { }
                if ($hw) { NOTE ('معرّف العتاد للبحث عن التعريف: ' + $hw) }
                NOTE 'إذا بقي بدون تعريف: «بحث عن تحديثات التعاريف» أو نزّل تعريف الشركة وحطّه بمجلد Drivers'
            }
        }
        'sign'    { WARN 'التعريف غير موقَّع رقمياً — ويندوز 11 يرفضه'; NOTE 'الحل: أدوات ويندوز ← «إعادة تشغيل متقدمة» ← Startup Settings ← 7 ثم ثبّت التعريف'; NOTE 'وتأكد أن عزل النواة (Memory Integrity) معطَّل: التحسين ← «تحسين ويندوز 11»' }
        'reboot'  { WARN 'هذا الجهاز يحتاج إعادة تشغيل الكمبيوتر ليكتمل' }
        'bios'    { WARN 'هذا العطل يُحل من إعدادات BIOS (تفعيل الجهاز أو تحديث BIOS)' }
        default   {
            [void](Run-Exe 'pnputil.exe' ('/remove-device ' + $q) -Quiet -TimeoutSec 60)
            [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90)
            OK 'حُذف الجهاز وأُعيد اكتشافه'
        }
    }
    Start-Sleep -Seconds 4
    $after = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if ($after -and [int]$after.ConfigManagerErrorCode -eq 0) { OK 'الجهاز يعمل الآن بدون مشاكل' }
    elseif ($after) { WARN ('ما زال Code ' + [int]$after.ConfigManagerErrorCode + ' — جرّب منفذاً/كابلاً آخر أو ثبّت تعريف الشركة') }
    else { NOTE 'الجهاز غير ظاهر الآن — افصله وأعد توصيله' }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
}
function T-FilterFix {
    Head 'تنظيف الفلاتر اليتيمة (USB / MTP)'
    $bk = Join-Path $LogDir ('RegBackup_USB_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.reg')
    [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}`" `"" + $bk + "`" /y") -Quiet -TimeoutSec 30)
    NOTE ('نسخة احتياطية: ' + $bk)
    $fx = Repair-MtpFilters
    if ($fx.Count) { foreach ($x in $fx) { OK ('أُزيل: ' + $x) } } else { OK 'لا يوجد فلتر يتيم' }
}

# ==================================================================
#  v10  -  PROTECTION  (Microsoft Defender through MpCmdRun: streams, cancels, times out)
# ==================================================================
function Get-MpCmd {
    $c = @()
    try { $c = @(Get-ChildItem (Join-Path $env:ProgramData 'Microsoft\Windows Defender\Platform') -Directory -ErrorAction Stop | Sort-Object { try { [version]($_.Name -replace '-.*$', '') } catch { [version]'0.0' } } -Descending | ForEach-Object { Join-Path $_.FullName 'MpCmdRun.exe' }) } catch { }
    $c += (Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe')
    foreach ($p in $c) { if ($p -and (Test-Path -LiteralPath $p)) { return $p } }
    return $null
}
function Get-AvState {
    $o = @{ defender = $false; rt = $false; sigAge = -1; sigVer = ''; quickAge = -1; fullAge = -1; tamper = $false; mode = ''; products = @(); threats = @() }
    try {
        $o.products = @(Get-CimInstance -Namespace 'root\SecurityCenter2' -ClassName AntiVirusProduct -ErrorAction Stop | ForEach-Object { "$($_.displayName)" } | Select-Object -Unique)
    } catch { }
    $st = $null; try { $st = Get-MpComputerStatus -ErrorAction Stop } catch { }
    if ($st) {
        $o.defender = [bool]$st.AntivirusEnabled
        $o.rt = [bool]$st.RealTimeProtectionEnabled
        $o.sigAge = [int]$st.AntivirusSignatureAge
        $o.sigVer = "$($st.AntivirusSignatureVersion)"
        $o.tamper = [bool]$st.IsTamperProtected
        $o.mode = "$($st.AMRunningMode)"
        try { if ($st.QuickScanEndTime) { $o.quickAge = [int][math]::Floor(((Get-Date) - $st.QuickScanEndTime).TotalDays) } } catch { }
        try { if ($st.FullScanEndTime) { $o.fullAge = [int][math]::Floor(((Get-Date) - $st.FullScanEndTime).TotalDays) } } catch { }
    }
    $stat = @{ 1 = 'مُكتشَف'; 2 = 'نُظِّف'; 3 = 'بالحجر'; 4 = 'أُزيل'; 5 = 'مسموح'; 6 = 'محظور'; 102 = 'فشل الحجر'; 103 = 'فشلت الإزالة'; 104 = 'فشل السماح'; 105 = 'متروك'; 107 = 'فشل الحظر' }
    $sevN = @{ 1 = 'منخفض'; 2 = 'متوسط'; 4 = 'عالٍ'; 5 = 'خطير' }
    try {
        $names = @{}
        foreach ($t in @(Get-MpThreat -ErrorAction SilentlyContinue)) { $names["$($t.ThreatID)"] = @("$($t.ThreatName)", [int]$t.SeverityID) }
        $list = New-Object System.Collections.Generic.List[object]
        foreach ($d in @(Get-MpThreatDetection -ErrorAction SilentlyContinue | Sort-Object InitialDetectionTime -Descending | Select-Object -First 200)) {
            $n = $names["$($d.ThreatID)"]
            $sid = [int]$d.ThreatStatusID
            # REAL state: an unresolved record only counts if its file is still on the disk right now
            $files = @(@($d.Resources) | ForEach-Object { Mp-FileOf $_ } | Where-Object { $_ })
            $exists = @($files | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0
            $unres = ($sid -in 1, 102, 103, 105, 107)
            $list.Add(@{ when = $(try { $d.InitialDetectionTime.ToString('yyyy-MM-dd HH:mm') } catch { '' }); name = $(if ($n) { $n[0] } else { 'ThreatID ' + $d.ThreatID })
                         sev = $(if ($n -and $sevN[$n[1]]) { $sevN[$n[1]] } else { '' }); res = $(if ($files.Count) { $files[0] } else { "$(@($d.Resources)[0])" -replace '^[a-z]+:_', '' })
                         status = $(if ($unres -and -not $exists) { 'الملف ما عاد موجود' } elseif ($stat[$sid]) { $stat[$sid] } else { "$sid" })
                         open = ($unres -and $exists); gone = ($unres -and -not $exists) })
        }
        $o.threats = $list.ToArray()
    } catch { }
    return $o
}
function Show-Detections([datetime]$since) {
    $found = 0
    try {
        $names = @{}; foreach ($t in @(Get-MpThreat -ErrorAction SilentlyContinue)) { $names["$($t.ThreatID)"] = "$($t.ThreatName)" }
        foreach ($d in @(Get-MpThreatDetection -ErrorAction SilentlyContinue | Where-Object { $_.InitialDetectionTime -ge $since })) {
            $found++
            BAD ($(if ($names["$($d.ThreatID)"]) { $names["$($d.ThreatID)"] } else { 'ThreatID ' + $d.ThreatID }))
            foreach ($r in @($d.Resources | Select-Object -First 3)) { NOTE "$r" }
        }
    } catch { }
    return $found
}
function T-Av {
    $a = "$TaskArg"; $path = ''
    if ($a -like 'custom|*') { $path = $a.Substring(7); $a = 'custom' }
    $mp = Get-MpCmd
    $t0 = Get-Date
    switch ($a) {
        'update' {
            Head 'تحديث تعريفات الفيروسات'
            if (-not $mp) { BAD 'Microsoft Defender غير موجود على هذا الجهاز'; break }
            $r = Run-Exe $mp '-SignatureUpdate' -TimeoutSec 600
            if ($r.Code -eq 0) { OK 'التعريفات محدَّثة' } else { WARN ('تعذّر التحديث (رمز ' + $r.Code + ') — تحقّق من الانترنت') }
        }
        { $_ -in 'quick', 'full', 'custom', 'usb' } {
            if (-not $mp) { BAD 'Microsoft Defender غير موجود — إذا عندك برنامج حماية آخر افحص منه'; break }
            $st = $null; try { $st = Get-MpComputerStatus -ErrorAction Stop } catch { }
            if ($st -and -not $st.AntivirusEnabled) { WARN 'Defender ليس برنامج الحماية الفعّال (في برنامج حماية آخر) — الفحص قد لا يعمل' }
            $targets = @()
            if ($a -eq 'quick') { Start-Report 'VIRUS SCAN - QUICK'; Head 'فحص سريع للفيروسات'; NOTE 'يفحص الذاكرة وبدء التشغيل والأماكن الشائعة — دقائق قليلة'; $targets = @('-Scan -ScanType 1') }
            elseif ($a -eq 'full') { Start-Report 'VIRUS SCAN - FULL'; Head 'فحص كامل لكل الأقراص'; NOTE 'قد يأخذ ساعة أو أكثر — تقدر تكمل شغلك، وزر «إيقاف» يلغيه'; $targets = @('-Scan -ScanType 2') }
            elseif ($a -eq 'custom') {
                Start-Report 'VIRUS SCAN - CUSTOM'; Head ('فحص مجلد: ' + $path)
                if (-not $path -or -not (Test-Path -LiteralPath $path)) { BAD 'المسار غير موجود'; break }
                $sp = $path.TrimEnd('\'); if ($sp -match '^[A-Za-z]:$') { $sp += '\\' }      # a drive root must end with \\ or the closing quote gets escaped
                $targets = @('-Scan -ScanType 3 -File "' + $sp + '"')
            } else {
                Start-Report 'VIRUS SCAN - USB'; Head 'فحص الفلاشات والأقراص الخارجية'
                $drv = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=2' -ErrorAction SilentlyContinue)
                if ($drv.Count -eq 0) { WARN 'لا توجد فلاشة موصولة الآن'; break }
                foreach ($d in $drv) { NOTE ($d.DeviceID + '  ' + $d.VolumeName); $targets += ('-Scan -ScanType 3 -File "' + $d.DeviceID + '\\"') }
            }
            $rc = 0
            foreach ($t in $targets) {
                if (Stopping) { break }
                Prog 'الفحص جارٍ…'
                $r = Run-Exe $mp $t -TimeoutSec $(if ($a -eq 'full') { 6 * 3600 } else { 3600 })
                if ($r.Stopped -or $r.TimedOut) { [void](Run-Exe $mp '-Cancel' -Quiet -TimeoutSec 30); $rc = -1; break }
                if ($r.Code -ne 0) { $rc = $r.Code }
            }
            $n = Show-Detections $t0
            $mins = [math]::Round(((Get-Date) - $t0).TotalMinutes, 1)
            Say ''
            if ($rc -eq -1) { WARN 'الفحص توقّف قبل أن يكتمل' }
            elseif ($n -eq 0 -and $rc -eq 0) { OK ('الفحص نظيف — لا تهديدات  (' + $mins + ' دقيقة)') }
            elseif ($rc -eq 0) { OK ('اكتُشف ' + $n + ' تهديد وعولج كله  (' + $mins + ' دقيقة)') }
            else { BAD ('اكتُشف ' + $n + ' تهديد وبعضها يحتاج إجراء — افتح «أمن ويندوز» ← سجل الحماية'); NOTE 'إذا رجع التهديد بعد كل تنظيف: «فحص خارج ويندوز» يصيده قبل الإقلاع' }
            Save-Report ('Virus-Scan_' + (Get-Date -Format 'yyyy-MM-dd_HHmm') + '.txt')
        }
        'mrt' {
            Head 'أداة إزالة البرامج الخبيثة من مايكروسوفت (MRT)'
            $m = Join-Path $env:SystemRoot 'System32\MRT.exe'
            if (-not (Test-Path -LiteralPath $m)) { WARN 'MRT.exe غير موجودة على هذا الويندوز — تأتي مع تحديثات ويندوز'; break }
            NOTE 'فحص سريع صامت — رأي ثانٍ مستقل عن الفحص العادي'
            $r = Run-Exe $m '/Q' -Quiet -TimeoutSec 2400
            $log = Join-Path $env:SystemRoot 'debug\mrt.log'
            if (Test-Path -LiteralPath $log) { foreach ($l in @(Get-Content -LiteralPath $log -Tail 14 -ErrorAction SilentlyContinue)) { if ("$l".Trim()) { Say ('    ' + $l) 'dim' } } }
            if ($r.Code -eq 0) { OK 'لم تُكتشف إصابة' } elseif ($r.Code -ge 6 -and $r.Code -le 13) { BAD ('اكتُشفت إصابة (رمز ' + $r.Code + ') — راجع السجل أعلاه') } else { NOTE ('انتهت برمز ' + $r.Code) }
        }
        'offline' {
            Head 'فحص خارج ويندوز (Microsoft Defender Offline)'
            WARN 'الكمبيوتر سيُعاد تشغيله الآن إلى بيئة فحص معزولة (حوالي 15 دقيقة) ثم يرجع لويندوز'
            try { Start-MpWDOScan -ErrorAction Stop; OK 'طُلب الفحص — احفظ شغلك، إعادة التشغيل خلال لحظات' } catch { BAD ('تعذّر البدء: ' + $_.Exception.Message); NOTE 'يحتاج: Defender هو الحماية الفعّالة + بيئة الاسترداد WinRE مفعّلة (reagentc /enable)' }
        }
        'audit' { T-SecAudit }
        default { BAD ('خيار غير معروف: ' + $a) }
    }
    Prog ''
    Emit 'av' (Get-AvState)
}
function T-SecAudit {
    Start-Report 'SECURITY AUDIT'
    Head 'تدقيق أمني — أين تختبئ البرامج الخبيثة عادةً'
    $sus = '(?i)\\Temp\\|\\AppData\\Local\\Temp|\\Users\\Public\\|\\ProgramData\\[^\\]+\.(exe|vbs|js|bat|cmd)|\.vbs|\.js(\s|"|$)|wscript|mshta|-enc\s|-EncodedCommand|bitsadmin|certutil\s+-urlcache'
    Say 'بدء التشغيل (Run):' 'h'
    $n = 0
    foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce') {
        $pp = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue
        if (-not $pp) { continue }
        foreach ($pr in ($pp.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' })) {
            if ("$($pr.Value)" -match $sus) { BAD ($pr.Name + ' = ' + $pr.Value + '   ← مكان/أسلوب مشبوه') } else { NOTE ($pr.Name + ' = ' + $pr.Value) }
            $n++
        }
    }
    foreach ($sf in @([Environment]::GetFolderPath('Startup'), [Environment]::GetFolderPath('CommonStartup'))) {
        foreach ($f in @(Get-ChildItem -LiteralPath $sf -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'desktop.ini' })) { if ($f.Extension -match '(?i)\.(vbs|js|bat|cmd|ps1|hta)$') { BAD ('مجلد بدء التشغيل: ' + $f.FullName) } else { NOTE ('مجلد بدء التشغيل: ' + $f.Name) }; $n++ }
    }
    if ($n -eq 0) { OK 'لا يوجد' }
    Say ''; Say 'مهام مجدولة تشغّل ملفات من مجلدات قابلة للكتابة:' 'h'
    $h = 0
    foreach ($tk in @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskPath -notmatch '^\\Microsoft\\' })) {
        foreach ($ac in @($tk.Actions)) { $cmd = "$($ac.Execute) $($ac.Arguments)"; if ($cmd -match $sus -or $cmd -match '(?i)\\Downloads\\') { WARN ($tk.TaskName + '  ->  ' + $cmd); $h++ } }
    }
    if ($h -eq 0) { OK 'لا يوجد' }
    Say ''; Say 'خدمات ملفها خارج مجلدات النظام والبرامج:' 'h'
    $h = 0
    foreach ($s in @(Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object { "$($_.PathName)" -match '(?i)\\Temp\\|\\AppData\\|\\Users\\Public\\|\\Downloads\\' })) { WARN ($s.Name + '  ->  ' + $s.PathName); $h++ }
    if ($h -eq 0) { OK 'لا يوجد' }
    Say ''; Say 'ملف hosts:' 'h'
    $hf = @(Get-Content "$env:SystemRoot\System32\drivers\etc\hosts" -ErrorAction SilentlyContinue | Where-Object { $_ -match '^\s*[0-9a-fA-F:\.]+\s+\S' })
    if ($hf.Count) { foreach ($l in $hf) { WARN $l }; NOTE 'مداخل hosts تقدر تحوّل مواقع البنوك أو تحجب سيرفرات التراخيص' } else { OK 'نظيف' }
    Say ''; Say 'البروكسي و DNS:' 'h'
    try {
        $ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction Stop
        if ($ie.ProxyEnable -eq 1) { WARN ('بروكسي مفعَّل: ' + $ie.ProxyServer) } elseif ($ie.AutoConfigURL) { WARN ('سكربت بروكسي تلقائي: ' + $ie.AutoConfigURL) } else { OK 'لا يوجد بروكسي' }
    } catch { }
    try { foreach ($d in @(Get-DnsClientServerAddress -AddressFamily IPv4 -ErrorAction Stop | Where-Object { $_.ServerAddresses } | Select-Object -First 4)) { NOTE ($d.InterfaceAlias + ' : ' + ($d.ServerAddresses -join ', ')) } } catch { }
    Say ''; Say 'استثناءات Defender:' 'h'
    try {
        $mpp = Get-MpPreference -ErrorAction Stop
        $ex = @($mpp.ExclusionPath | Where-Object { $_ })
        if ($ex.Count -eq 0) { OK 'لا يوجد استثناءات' }
        foreach ($e in $ex) { if ($e -match '^(?i)[A-Z]:\\?$|^(?i)C:\\(Windows|Users|Program Files( \(x86\))?|ProgramData)\\?\*?$') { BAD ($e + '   ← استثناء واسع جداً يعطّل الحماية') } else { NOTE $e } }
        foreach ($e in @($mpp.ExclusionProcess | Where-Object { $_ })) { NOTE ('process: ' + $e) }
        foreach ($e in @($mpp.ExclusionExtension | Where-Object { $_ })) { if ($e -match '(?i)^\.?(exe|dll|ps1|bat|vbs|js)$') { BAD ('امتداد مستثنى: ' + $e + '   ← خطر') } else { NOTE ('ext: ' + $e) } }
    } catch { NOTE 'Defender غير متاح' }
    Summary
    Save-Report 'Security-Audit.txt'
}

# ==================================================================
#  v10  -  SMART DOCTOR   one scan -> a health score and ranked, fixable findings
# ==================================================================
function T-Doctor {
    $t0 = Get-Date
    Start-Report 'SMART DOCTOR'
    Head 'الطبيب الذكي — فحص صحة الكمبيوتر والورشة'
    $items = New-Object System.Collections.Generic.List[object]
    # sev: crit | warn | info | ok        fix: @{ t = run|page|tool; k; a; label; safe }
    $add = {
        param([string]$sev, [string]$area, [string]$title, [string]$detail, $fix)
        $items.Add(@{ sev = $sev; area = $area; title = $title; detail = $detail; fix = $fix })
        switch ($sev) { 'crit' { BAD ($title + $(if ($detail) { ' — ' + $detail } else { '' })) } 'warn' { WARN ($title + $(if ($detail) { ' — ' + $detail } else { '' })) } 'ok' { OK $title } default { NOTE ($title + $(if ($detail) { ' — ' + $detail } else { '' })) } }
    }
    $run = { param($k, $a, $label, $safe) return @{ t = 'run'; k = $k; a = "$a"; label = $label; safe = [bool]$safe } }
    $page = { param($k, $label) return @{ t = 'page'; k = $k; a = ''; label = $label; safe = $false } }
    $tool = { param($k, $label) return @{ t = 'tool'; k = $k; a = ''; label = $label; safe = $false } }

    Prog 'التعاريف والأجهزة…'
    try {
        $pd = Get-ProblemDevices
        $real = @($pd | Where-Object { $_.code -ne 22 })
        if ($real.Count) { & $add 'crit' 'التعاريف' ("$($real.Count) جهاز فيه مشكلة تعريف") ((@($real | Select-Object -First 3 | ForEach-Object { $_.name + ' (Code ' + $_.code + ')' }) -join ' · ')) (& $page 'pc_drv' 'افتح حلّال التعاريف') }
        else { & $add 'ok' 'التعاريف' 'مدير الأجهزة نظيف' '' $null }
    } catch { }
    try {
        $orph = @()
        foreach ($cg in '{36FC9E60-C465-11CF-8056-444553540000}', '{EEC5AD98-8080-425F-922A-DABF3DE3F69A}') {
            foreach ($f in 'UpperFilters', 'LowerFilters') {
                $v = @((Get-ItemProperty -Path ('HKLM:\SYSTEM\CurrentControlSet\Control\Class\' + $cg) -Name $f -ErrorAction SilentlyContinue).$f | Where-Object { $_ })
                $orph += @($v | Where-Object { -not (Svc-Exists $_) })
            }
        }
        if ($orph.Count) { & $add 'crit' 'التعاريف' 'فلتر USB يتيم — قد يوقف كل المنافذ بعد إعادة التشغيل' ('بدون خدمة: ' + ($orph -join ', ')) (& $run 'filterfix' '' 'نظّف الفلاتر' $true) }
    } catch { }

    if (Stopping) { return }
    Prog 'التخزين والذاكرة…'
    try {
        $sd = Get-PSDrive -Name $env:SystemDrive.Substring(0, 1) -ErrorAction Stop
        $free = [math]::Round($sd.Free / 1GB); $tot = [math]::Round(($sd.Free + $sd.Used) / 1GB)
        if ($free -lt 10) { & $add 'crit' 'التخزين' ("القرص $($env:SystemDrive) شبه ممتلئ") ("الحرّ $free GB من $tot GB — ويندوز يتعطّل تحت 10 GB") (& $run 'perf' '' 'نظّف الآن' $true) }
        elseif ($free -lt 25) { & $add 'warn' 'التخزين' ("المساحة على $($env:SystemDrive) قليلة") ("الحرّ $free GB من $tot GB") (& $run 'perf' '' 'نظّف الآن' $true) }
        else { & $add 'ok' 'التخزين' ("مساحة كافية على $($env:SystemDrive) — $free GB حرّة") '' $null }
    } catch { }
    try {
        $bad = @(Get-PhysicalDisk -ErrorAction Stop | Where-Object { "$($_.HealthStatus)" -ne 'Healthy' })
        if ($bad.Count) { & $add 'crit' 'التخزين' 'قرص صحته ليست سليمة — خذ نسخة احتياطية فوراً' ((@($bad | ForEach-Object { $_.FriendlyName + ' = ' + $_.HealthStatus }) -join ' · ')) (& $run 'disk' '' 'تقرير الأقراص' $false) }
        else { & $add 'ok' 'التخزين' 'كل الأقراص بحالة Healthy' '' $null }
    } catch { }
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $pct = [math]::Round((1 - ($os.FreePhysicalMemory / $os.TotalVisibleMemorySize)) * 100)
        $gb = [math]::Round($os.TotalVisibleMemorySize / 1MB)
        if ($pct -ge 90) { & $add 'warn' 'الأداء' ("الذاكرة ممتلئة $pct%") ("الرام $gb GB — أغلق المتصفح أثناء الفلاش، والحل الجذري سطيحة رام ثانية") (& $run 'perf' '' 'حسّن الأداء' $true) }
        $up = [math]::Floor(((Get-Date) - $os.LastBootUpTime).TotalDays)
        if ($up -ge 10) { & $add 'warn' 'الأداء' ("الكمبيوتر شغّال من $up يوم بدون إعادة تشغيل") 'أعد التشغيل (Restart وليس Shut down) لتنظيف الذاكرة وإكمال التحديثات' $null }
    } catch { }
    try {
        $tmp = 0L; $cnt = 0
        foreach ($d in @($env:TEMP, (Join-Path $env:SystemRoot 'Temp'))) {
            if (-not $d -or -not (Test-Path -LiteralPath $d)) { continue }
            foreach ($f in [System.IO.Directory]::EnumerateFiles($d, '*', [System.IO.SearchOption]::TopDirectoryOnly)) { try { $tmp += (New-Object System.IO.FileInfo $f).Length } catch { }; $cnt++; if ($cnt -gt 15000) { break } }
            foreach ($sub in [System.IO.Directory]::EnumerateDirectories($d)) {
                try { foreach ($f in [System.IO.Directory]::EnumerateFiles($sub, '*', [System.IO.SearchOption]::AllDirectories)) { try { $tmp += (New-Object System.IO.FileInfo $f).Length } catch { }; $cnt++; if ($cnt -gt 15000) { break } } } catch { }
                if ($cnt -gt 15000) { break }
            }
        }
        $mb = [math]::Round($tmp / 1MB)
        if ($mb -gt 1500) { & $add 'warn' 'التخزين' ("ملفات مؤقتة: $mb MB" + $(if ($cnt -gt 15000) { ' وأكثر' } else { '' })) 'تنظيفها آمن ويسرّع الجهاز' (& $run 'perf' '' 'نظّف الآن' $true) }
    } catch { }

    if (Stopping) { return }
    Prog 'الحماية…'
    try {
        $av = Get-AvState
        if ($av.defender) {
            if (-not $av.rt) { & $add 'crit' 'الحماية' 'الحماية الفورية مطفأة' 'أي ملف مصاب يشتغل بدون اعتراض' (& $tool 'defender' 'افتح أمن ويندوز') } else { & $add 'ok' 'الحماية' 'الحماية الفورية شغّالة' '' $null }
            if ($av.sigAge -gt 3) { & $add 'warn' 'الحماية' ("تعريفات الفيروسات قديمة — $($av.sigAge) يوم") '' (& $run 'av' 'update' 'حدّث التعريفات' $true) }
            if ($av.quickAge -lt 0) { & $add 'warn' 'الحماية' 'لم يُجرَ أي فحص فيروسات بعد' '' (& $run 'av' 'quick' 'فحص سريع' $false) }
            elseif ($av.quickAge -gt 14) { & $add 'warn' 'الحماية' ("آخر فحص فيروسات قبل $($av.quickAge) يوم") '' (& $run 'av' 'quick' 'فحص سريع' $false) }
            $open = @($av.threats | Where-Object { $_.open } | Group-Object { "$($_.res)".ToLower() } | ForEach-Object { $_.Group[0] })
            if ($open.Count) { & $add 'crit' 'الحماية' ("$($open.Count) ملف مصاب موجود على الجهاز الآن") ((@($open | Select-Object -First 2 | ForEach-Object { $_.name }) -join ' · ')) (& $run 'threats' '' 'اعرض واختار شو تعالج' $true) }
            $gone = @($av.threats | Where-Object { $_.gone })
            if ($gone.Count) { & $add 'info' 'الحماية' ("$($gone.Count) سجل قديم عند Defender") 'ملفاتها ما عادت موجودة — مو تهديد فعلي، وتقدر تمسح السجل' (& $run 'threats' '' 'اعرض السجل' $true) }
        } elseif ($av.products.Count) { & $add 'info' 'الحماية' ('الحماية عبر: ' + ($av.products -join ' · ')) 'Defender ليس الفعّال — الفحص يكون من ذلك البرنامج' $null }
        else { & $add 'crit' 'الحماية' 'لا يوجد برنامج حماية فعّال' '' (& $tool 'defender' 'افتح أمن ويندوز') }
    } catch { }
    try {
        $hf = @(Get-Content "$env:SystemRoot\System32\drivers\etc\hosts" -ErrorAction Stop | Where-Object { $_ -match '^\s*[0-9a-fA-F:\.]+\s+\S' -and $_ -notmatch '^\s*(127\.0\.0\.1|::1)\s+localhost\s*$' })
        if ($hf.Count) { & $add 'warn' 'الحماية' ("ملف hosts فيه $($hf.Count) تحويل") ((@($hf | Select-Object -First 2 | ForEach-Object { $_.Trim() }) -join '  ·  ') + ' — قد يحجب سيرفرات التراخيص') (& $tool 'hosts' 'افتح hosts') }
    } catch { }
    try {
        $ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction Stop
        if ($ie.ProxyEnable -eq 1) { & $add 'warn' 'الشبكة' 'بروكسي مفعَّل على الجهاز' ("$($ie.ProxyServer) — إذا ما حطّيته أنت فهو علامة برنامج دخيل") (& $tool 'proxy' 'إعدادات البروكسي') }
    } catch { }

    if (Stopping) { return }
    Prog 'الانترنت والساعة…'
    try {
        $rq = [System.Net.WebRequest]::Create('http://www.msftconnecttest.com/connecttest.txt'); $rq.Timeout = 5000; $rq.Method = 'GET'
        $rs = $rq.GetResponse()
        $hd = "$($rs.Headers['Date'])"; $rs.Close()
        & $add 'ok' 'الشبكة' 'الانترنت شغّال' '' $null
        if ($hd) {
            $srv = [datetime]::Parse($hd, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AdjustToUniversal)
            $skew = [math]::Abs(($srv - [datetime]::UtcNow).TotalSeconds)
            if ($skew -gt 120) { & $add 'warn' 'الشبكة' ('ساعة الكمبيوتر منحرفة ' + [math]::Round($skew / 60) + ' دقيقة') 'انحراف الوقت يفشّل تراخيص أدوات الفلاش واتصالات HTTPS' (& $run 'timesync' '' 'اضبط الوقت' $true) }
        }
    } catch { & $add 'warn' 'الشبكة' 'لا يوجد اتصال بالانترنت' 'الأدوات المدفوعة تحتاج انترنت للترخيص' (& $run 'net' '' 'شخّص الشبكة' $false) }

    if (Stopping) { return }
    Prog 'ويندوز…'
    try {
        $pend = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')
        if ($pend) { & $add 'warn' 'ويندوز' 'تحديثات تنتظر إعادة تشغيل' 'أعد التشغيل قبل أي فلاش — التحديث المعلَّق يسبب أعطالاً غريبة' $null }
    } catch { }
    try {
        $since = (Get-Date).AddDays(-7)
        $ev = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2; StartTime = $since } -MaxEvents 500 -ErrorAction Stop)
        $kp = @($ev | Where-Object { $_.Id -eq 41 -and $_.ProviderName -match 'Kernel-Power' }).Count
        $bc = @($ev | Where-Object { $_.Id -eq 1001 -and $_.ProviderName -match 'WER-SystemErrorReporting|BugCheck' }).Count
        $dk = @($ev | Where-Object { ($_.ProviderName -match '^(disk|Ntfs|volmgr|stornvme|storahci)$' -and $_.Id -in 7, 11, 51, 55, 153, 154, 161) }).Count
        $wh = @($ev | Where-Object { $_.ProviderName -match 'WHEA' }).Count
        if ($bc) { & $add 'warn' 'ويندوز' ("شاشة زرقاء $bc مرة هذا الأسبوع") 'سببها غالباً تعريف أو رام — راجع «تقرير العتاد والتعاريف»' (& $run 'hardware' '' 'تقرير العتاد' $false) }
        if ($kp) { & $add 'warn' 'ويندوز' ("انطفاء مفاجئ $kp مرة هذا الأسبوع") 'قطع كهرباء أو مزوّد طاقة ضعيف — خطر أثناء الفلاش، يُنصح بـ UPS' $null }
        if ($dk) { & $add 'crit' 'التخزين' ("أخطاء قراءة/كتابة على القرص: $dk") 'علامة قرص أو كابل SATA يتلف — افحص SMART وخذ نسخة' (& $run 'disk' '' 'تقرير الأقراص' $false) }
        if ($wh) { & $add 'warn' 'ويندوز' ("أخطاء عتاد WHEA: $wh") 'حرارة أو فولتية أو رام — راقب الحرارة' (& $run 'hardware' '' 'تقرير العتاد' $false) }
    } catch { }

    if (Stopping) { return }
    Prog 'جاهزية الورشة للفلاش…'
    try {
        $flashBad = @()
        if ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig -ne 0) { $flashBad += 'ويندوز أبديت يستبدل التعاريف' }
        if ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -ErrorAction SilentlyContinue).HiberbootEnabled -ne 0) { $flashBad += 'Fast Startup مفعَّل' }
        $hubs = @(Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction SilentlyContinue | Where-Object { $_.InstanceName -match 'USB' -and $_.Enable }).Count
        if ($hubs) { $flashBad += "$hubs هاب USB يطفئ نفسه لتوفير الطاقة" }
        if ($flashBad.Count) { & $add 'warn' 'الورشة' 'إعدادات الفلاش غير مضبوطة' ($flashBad -join ' · ') (& $run 'flash' '' 'اضبط إعدادات الفلاش' $true) }
        else { & $add 'ok' 'الورشة' 'إعدادات الفلاش مضبوطة (USB · Fast Startup · حماية التعاريف)' '' $null }
        if ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' -Name Enabled -ErrorAction SilentlyContinue).Enabled -eq 1) {
            & $add 'warn' 'الورشة' 'عزل النواة (Memory Integrity) مفعَّل' 'يمنع تحميل تعاريف الفلاش غير الموقّعة' (& $run 'win11' '' 'تحسين ويندوز 11' $false)
        }
    } catch { }
    try {
        $wt = Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue
        if (-not $wt) { & $add 'warn' 'الورشة' 'حارس MTP غير مركَّب' 'بدونه كل جوال جديد قد يظهر بعلامة صفراء' (& $run 'watcher' '' 'ركّب الحارس' $true) }
        elseif ("$($wt.State)" -ne 'Running') { & $add 'warn' 'الورشة' 'حارس MTP متوقف' '' (& $run 'watcher' '' 'شغّل الحارس' $true) }
        else { & $add 'ok' 'الورشة' 'حارس MTP شغّال' '' $null }
    } catch { }
    try {
        if (-not (Find-Cli 'adb')) { & $add 'warn' 'الورشة' 'adb غير مثبَّت' 'لازم لقراءة الجوالات والنسخ الاحتياطي' (& $run 'install' 'phone' 'ثبّت برامج الجوال' $false) }
        if (-not (Get-Winget)) { & $add 'info' 'الورشة' 'winget غير موجود' 'ثبّت App Installer من متجر مايكروسوفت' $null }
    } catch { }

    Prog ''
    $crit = @($items | Where-Object { $_.sev -eq 'crit' }).Count
    $warn = @($items | Where-Object { $_.sev -eq 'warn' }).Count
    $score = [math]::Max(5, 100 - ($crit * 18) - ($warn * 6))
    $secs = [math]::Round(((Get-Date) - $t0).TotalSeconds)
    Say ''
    Say ("  درجة صحة الجهاز: " + $score + " / 100     (حرج " + $crit + " · تنبيه " + $warn + ")     " + $secs + " ثانية") $(if ($score -ge 85) { 'ok' } elseif ($score -ge 60) { 'warn' } else { 'err' })
    $res = @{ score = $score; crit = $crit; warn = $warn; when = (Get-Date).ToString('yyyy-MM-dd HH:mm'); secs = $secs; items = $items.ToArray() }
    try {
        $hp = Join-Path $LogDir 'ALYMAN-Doctor-History.txt'
        [System.IO.File]::AppendAllText($hp, ((Get-Date).ToString('yyyy-MM-dd HH:mm') + '|' + $score + "`r`n"), [System.Text.Encoding]::UTF8)
        $hl = @(Get-Content -LiteralPath $hp -ErrorAction SilentlyContinue); if ($hl.Count -gt 120) { [System.IO.File]::WriteAllLines($hp, @($hl | Select-Object -Last 60), [System.Text.Encoding]::UTF8) }
    } catch { }
    Emit 'doctor' $res
    Save-Report 'DOCTOR-REPORT.txt'
}

# ==================================================================
#  v10  -  AMBIENT WORKER  (second runspace)
#  - silent data for the window (status tiles, device list, self check, AV state)
#  - always-on flash-mode detector: the moment a phone enters BROM / EDL /
#    Download / Fastboot the window shows the mode, the COM port and the driver state
# ==================================================================
function Bg-Status {
    $t = New-Object System.Collections.Generic.List[object]
    $tile = { param($l, $v, $s, $go) $t.Add(@{ l = $l; v = "$v"; s = $s; go = "$go" }) }
    try { $wt = Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue; & $tile 'حارس MTP' $(if (-not $wt) { 'غير مركّب' } elseif ("$($wt.State)" -eq 'Running') { 'شغّال' } else { 'متوقف' }) $(if ($wt -and "$($wt.State)" -eq 'Running') { 1 } else { 2 }) 'ph_drv' } catch { }
    try { $bad = @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 -and $_.ConfigManagerErrorCode -notin 22, 45 }); & $tile 'أجهزة بمشاكل' $bad.Count $(if ($bad.Count -eq 0) { 1 } else { 0 }) 'pc_drv' } catch { }
    try { $os = Get-CimInstance Win32_OperatingSystem; $pct = [math]::Round((1 - ($os.FreePhysicalMemory / $os.TotalVisibleMemorySize)) * 100); & $tile 'الذاكرة' "$pct%" $(if ($pct -lt 78) { 1 } elseif ($pct -lt 90) { 2 } else { 0 }) 'pc_opt' } catch { }
    try { $free = [math]::Round((Get-PSDrive -Name $env:SystemDrive.Substring(0, 1)).Free / 1GB); & $tile ('الحرّ على ' + $env:SystemDrive) "$free GB" $(if ($free -gt 40) { 1 } elseif ($free -gt 15) { 2 } else { 0 }) 'pc_opt' } catch { }
    try { $ss = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig; & $tile 'حماية التعاريف من Windows Update' $(if ($ss -eq 0) { 'مفعّلة' } else { 'غير مفعّلة' }) $(if ($ss -eq 0) { 1 } else { 2 }) 'pc_opt' } catch { }
    try { $on = @(Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction SilentlyContinue | Where-Object { $_.InstanceName -match 'USB' -and $_.Enable }); & $tile 'هابات USB بتوفير الطاقة' $on.Count $(if ($on.Count -eq 0) { 1 } else { 2 }) 'pc_opt' } catch { }
    Emit 'status' $t.ToArray()
}
function Bg-Devices {
    $rows = New-Object System.Collections.Generic.List[object]
    try {
        $devs = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.Class -in @('Ports', 'WPD', 'AndroidUsbDeviceClass', 'SmartCardReader', 'Modem') -or $_.InstanceId -match 'VID_(04E8|2717|0E8D|05C6|1782|12D1|18D1|2A70|22D9|2D95|2B23|05AC|058F)' -or $_.FriendlyName -match 'Qualcomm|MediaTek|MTK|Samsung|Xiaomi|Android|ADB|Preloader|QDLoader|SPRD|Unisoc|UsbDk|Smart ?card' } | Sort-Object Class, FriendlyName)
        foreach ($d in $devs) {
            $mode = Phone-Mode "$($d.InstanceId)"
            $com = if ("$($d.FriendlyName)" -match '\((COM\d+)\)') { $matches[1] } else { '' }
            $rows.Add(@{ name = "$($d.FriendlyName)"; cls = "$($d.Class)"; ok = ("$($d.Status)" -eq 'OK'); st = "$($d.Status)"; mode = "$mode"; com = $com; id = "$($d.InstanceId)" })
        }
    } catch { }
    Emit 'devices' $rows.ToArray()
}
function Bg-SelfCheck {
    $rows = New-Object System.Collections.Generic.List[object]
    $row = { param($t, $ok, $d, $w) $rows.Add(@{ t = $t; ok = [bool]$ok; d = "$d"; warn = [bool]$w }) }
    $me = [Security.Principal.WindowsIdentity]::GetCurrent()
    $adm = (New-Object Security.Principal.WindowsPrincipal($me)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    & $row 'صلاحيات المسؤول' $adm $(if ($adm) { 'موجودة' } else { 'شغّل الأداة كمسؤول' }) $false
    $adb = Find-Cli 'adb'; & $row 'adb موجود' ($null -ne $adb) $(if ($adb) { $adb } else { 'ثبّته من: البرامج ← «برامج الجوال»' }) $false
    & $row 'winget موجود' ($null -ne (Get-Winget)) 'لازم لتثبيت وتحديث البرامج' $false
    try { $e = Get-Command msedge.exe -ErrorAction SilentlyContinue; $ep = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ }; & $row 'Microsoft Edge موجود (نافذة الأداة)' ([bool]$e -or [bool]$ep) 'الواجهة تُعرض في نافذة Edge مستقلة' $true } catch { }
    try { $wt = Get-ScheduledTask -TaskName $WatchTask -ErrorAction SilentlyContinue; & $row 'حارس MTP مركّب ويعمل' ($wt -and "$($wt.State)" -eq 'Running') 'تعريف الجوالات تلقائياً عند التوصيل' $true } catch { }
    try { $mi = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' -Name Enabled -ErrorAction SilentlyContinue).Enabled; & $row 'عزل النواة (VBS) معطّل' ($mi -ne 1) 'تفعيله يمنع تحميل تعاريف الفلاش' $false } catch { }
    try { $ss = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig; & $row 'ويندوز أبديت لا يستبدل التعاريف' ($ss -eq 0) 'شغّل «إعدادات الفلاش»' $false } catch { }
    try { $uf = @((Get-ItemProperty ('HKLM:\SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}') -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters | Where-Object { $_ }); $dang = @($uf | Where-Object { -not (Svc-Exists $_) }); & $row 'فلاتر USB سليمة (لا فلتر يتيم)' ($dang.Count -eq 0) $(if ($dang.Count) { 'فلتر بدون خدمة: ' + ($dang -join ', ') + ' — نظّفه من الطبيب قبل أي إعادة تشغيل' } elseif ($uf.Count) { 'الموجود: ' + ($uf -join ', ') } else { 'لا يوجد فلاتر' }) $false } catch { }
    try { $ex = @((Get-MpPreference -ErrorAction SilentlyContinue).ExclusionPath); $okE = @($ex | Where-Object { $_ -and $Root.StartsWith($_, [System.StringComparison]::CurrentCultureIgnoreCase) }).Count -gt 0; & $row 'مجلد المحطة مستثنى من Defender' $okE 'يمنع حجب أدوات الفلاش كإنذار كاذب' $true } catch { }
    try { $bad = @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.Status -ne 'OK' -and $_.Status -ne 'Unknown' }); & $row 'لا أجهزة بعلامة صفراء' ($bad.Count -eq 0) $(if ($bad.Count) { (@($bad | Select-Object -First 4 -ExpandProperty FriendlyName) -join ' · ') } else { 'كل الأجهزة سليمة' }) $false } catch { }
    try { $free = [math]::Round((Get-PSDrive -Name $env:SystemDrive.Substring(0, 1)).Free / 1GB); & $row ('مساحة كافية على ' + $env:SystemDrive) ($free -gt 15) "الحرّ الآن $free GB" $true } catch { }
    Emit 'selfcheck' $rows.ToArray()
}
function Com-Sig {
    try { $k = Get-Item 'HKLM:\HARDWARE\DEVICEMAP\SERIALCOMM' -ErrorAction Stop; return ((@($k.GetValueNames() | Sort-Object | ForEach-Object { $_ + '=' + $k.GetValue($_) })) -join ';') } catch { return '' }
}
function Start-Ambient {
    try { $kb = @{}; foreach ($c in $DevCodes.Keys) { $kb["$c"] = @($DevCodes[$c][0], $DevCodes[$c][1]) }; Emit 'kb' @{ dev = $kb } } catch { }
    $prev = Snap-Usb
    $seen = @{}
    $healSeen = @{}
    $evOk = $false
    try { Register-WmiEvent -Query 'SELECT * FROM Win32_DeviceChangeEvent' -SourceIdentifier ALYMAN_AMB -ErrorAction Stop; $evOk = $true } catch { }
    $sig = Com-Sig
    $lastSnap = Get-Date; $lastSig = Get-Date
    while (-not $Sync.Exit) {
        $job = $null
        while ($Sync.Bg.TryDequeue([ref]$job)) {
            try {
                switch ("$($job.k)") {
                    'status'    { Bg-Status }
                    'devices'   { Bg-Devices }
                    'selfcheck' { Bg-SelfCheck }
                    'av'        { Emit 'av' (Get-AvState) }
                    'devprob'   { Emit 'devprob' (Get-ProblemDevices).ToArray() }
                }
            } catch { }
        }
        $changed = $false
        if ($evOk) { try { $e = @(Get-Event -SourceIdentifier ALYMAN_AMB -ErrorAction SilentlyContinue); if ($e.Count) { $e | Remove-Event -ErrorAction SilentlyContinue; $changed = $true } } catch { } }
        if (((Get-Date) - $lastSig).TotalMilliseconds -gt 900) { $lastSig = Get-Date; $s2 = Com-Sig; if ($s2 -ne $sig) { $sig = $s2; $changed = $true } }
        if (-not $changed -and ((Get-Date) - $lastSnap).TotalSeconds -lt $(if ($evOk) { 40 } else { 6 })) { Start-Sleep -Milliseconds 180; continue }
        if ($changed) { Start-Sleep -Milliseconds 1100 }
        $lastSnap = Get-Date
        $now = Snap-Usb
        $any = $false
        foreach ($k in $now.Keys) {
            if ($prev.ContainsKey($k)) { continue }
            $any = $true
            $mode = Phone-Mode $k
            if (-not $mode) { continue }
            $com = if ($now[$k].Name -match '\((COM\d+)\)') { $matches[1] } else { '' }
            $seen[$k] = Get-Date
            Emit 'usbev' @{ ev = 'in'; mode = "$mode"; name = "$($now[$k].Name)"; com = $com; ok = ($now[$k].Err -eq 0); code = $now[$k].Err; hint = (Mode-DriverHint "$mode"); fam = (Mode-Family "$mode"); t = (Get-Date -Format 'HH:mm:ss'); id = $k }
        }
        foreach ($k in $prev.Keys) {
            if ($now.ContainsKey($k)) { continue }
            $any = $true
            $mode = Phone-Mode $k
            if (-not $mode) { continue }
            $sec = if ($seen.ContainsKey($k)) { [math]::Round(((Get-Date) - $seen[$k]).TotalSeconds, 1) } else { -1 }
            Emit 'usbev' @{ ev = 'out'; mode = "$mode"; name = "$($prev[$k].Name)"; sec = $sec; t = (Get-Date -Format 'HH:mm:ss'); id = $k }
            $seen.Remove($k)
        }
        $prev = $now
        if ($any) { Bg-Devices; try { [void](Phone-NameAll) } catch { } }
        # v10.7: a broken device that just appeared goes to auto-heal (each device at most once per 10 minutes)
        if ($any) {
            try {
                # fast path - Preloader / META / BROM / DA ports live only seconds: bind Windows' signed serial driver right here,
                # before the port disappears (a queued task would arrive too late)
                Start-Sleep -Milliseconds 700
                foreach ($r in (Get-ProblemDevices)) {
                    if (-not $r.mode -or $healSeen.ContainsKey("$($r.id)")) { continue }
                    $dv = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq "$($r.id)" } | Select-Object -First 1
                    if ($dv -and (Bind-Guess $dv) -eq 'serial') {
                        $ok = $false; try { $ok = Bind-One "$($r.id)" 'serial' } catch { }
                        if ($ok) { $healSeen["$($r.id)"] = Get-Date; Emit 'heal' @{ id = "$($r.id)"; name = "$($r.name)"; code = 0; mode = "$($r.mode)"; fixed = $true } }
                    }
                }
                Start-Sleep -Milliseconds 1800   # give Windows its own chance to bind a driver first
                foreach ($r in (Get-ProblemDevices)) {
                    $hid = "$($r.id)"
                    if ($healSeen.ContainsKey($hid) -and ((Get-Date) - $healSeen[$hid]).TotalMinutes -lt 10) { continue }
                    $healSeen[$hid] = Get-Date
                    Emit 'heal' @{ id = $hid; name = "$($r.name)"; code = $r.code; mode = "$($r.mode)" }
                }
            } catch { }
        }
    }
}

function T-RestorePoint {
    Head 'إنشاء نقطة استعادة للنظام'
    try {
        [void](SetReg 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore' 'SystemRestorePointCreationFrequency' 0)
        try { Enable-ComputerRestore -Drive ($env:SystemDrive + '\') -ErrorAction Stop } catch { }
        Prog 'إنشاء النقطة…'
        Checkpoint-Computer -Description ('ALYMAN ' + (Get-Date -Format 'yyyy-MM-dd HH:mm')) -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop
        OK 'أُنشئت نقطة الاستعادة — ترجع لها من: الإصلاح ← «استعادة النظام»'
    } catch {
        BAD ('تعذّر إنشاء النقطة: ' + $_.Exception.Message)
        NOTE 'فعّل حماية النظام للقرص C من: الإصلاح ← «استعادة النظام» ← Configure'
    }
    Prog ''
}

# ==================================================================
#  v10.2  -  PRE-FORMAT KIT
#  One click before reinstalling Windows: collects everything that is
#  painful to lose (BitLocker keys, activation, program list, shop data)
#  and names every executable that must NOT be carried over.
# ==================================================================
function Fmt-GB([double]$b) { return ([math]::Round($b / 1GB, 1)).ToString() + ' GB' }
function T-PreFormat {
    Start-Report 'PRE-FORMAT KIT'
    Head 'تجهيز ما قبل الفورمات'
    $stamp = Get-Date -Format 'yyyy-MM-dd_HHmm'
    $dst = Join-Path $Root ('Backups\PreFormat_' + $stamp)
    New-Item -ItemType Directory -Path $dst -Force | Out-Null

    Say ''; Say '[1] ويندوز والتفعيل' 'h'
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        Say ('  النسخة   : ' + $os.Caption)
        Say ('  الإصدار  : ' + $os.Version + '   build ' + $os.BuildNumber + '   ' + $(if ($os.OSArchitecture) { $os.OSArchitecture } else { '' }))
        try { Say ('  مثبّت من : ' + $os.InstallDate.ToString('yyyy-MM-dd')) } catch { }
    } catch { }
    try {
        $lic = @(Get-CimInstance SoftwareLicensingProduct -Filter "PartialProductKey IS NOT NULL AND Name LIKE 'Windows%'" -ErrorAction Stop)
        foreach ($l in $lic) {
            $ch = "$($l.ProductKeyChannel)"
            if ([int]$l.LicenseStatus -eq 1) { OK ('التفعيل مفعّل — ' + $l.Name + '   (' + $ch + ')') } else { WARN ('حالة الترخيص: ' + $l.LicenseStatus + ' — ' + $l.Name) }
            if ("$ch" -match '(?i)OEM') { NOTE 'ترخيص OEM مربوط باللوحة الأم — بيرجع يتفعّل لحاله بعد الفورمات على نفس الجهاز' }
            elseif ("$ch" -match '(?i)Retail') { NOTE 'ترخيص Retail — بيرجع يتفعّل لحاله، وإذا ما رجع: إعدادات ← التفعيل ← «استكشاف الأخطاء»' }
            NOTE ('آخر 5 خانات من المفتاح: ' + $l.PartialProductKey + '   (للتأكيد فقط — ما بتلزمك للتفعيل)')
        }
        if ($lic.Count -eq 0) { WARN 'ما قدرت أقرأ حالة الترخيص' }
    } catch { WARN 'ما قدرت أقرأ حالة الترخيص' }
    NOTE 'اربط ويندوز بحساب مايكروسوفت قبل الفورمات (إعدادات ← الحسابات) — بيصير الترخيص الرقمي محفوظ بحسابك كضمان إضافي'

    Say ''; Say '[2] جاهزية ويندوز 11 (TPM · Secure Boot · GPT)' 'h'
    try {
        $tpm = Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftTpm' -ClassName Win32_Tpm -ErrorAction Stop | Select-Object -First 1
        if ($tpm -and $tpm.IsEnabled_InitialValue) { OK ('TPM مفعّل — إصدار ' + "$($tpm.SpecVersion)".Split(',')[0]) } else { WARN 'TPM غير مفعّل — فعّل AMD fTPM من البيوس' }
    } catch { WARN 'TPM غير ظاهر — فعّل AMD fTPM / PSP fTPM من البيوس' }
    try { if (Confirm-SecureBootUEFI) { OK 'Secure Boot مفعّل' } else { WARN 'Secure Boot مطفي — فعّله من البيوس قبل تثبيت ويندوز 11' } } catch { NOTE 'Secure Boot غير مقروء (جهاز Legacy/BIOS أو صلاحيات)' }
    try {
        $sysDisk = Get-Disk | Where-Object { $_.IsSystem -or $_.IsBoot } | Select-Object -First 1
        if ($sysDisk) {
            if ("$($sysDisk.PartitionStyle)" -eq 'GPT') { OK ('قرص النظام GPT — جاهز لـ UEFI/ويندوز 11   (' + $sysDisk.FriendlyName + ')') }
            else { WARN ('قرص النظام ' + $sysDisk.PartitionStyle + ' — ويندوز 11 بده GPT. الفورمات النظيف بيحوّله تلقائياً إذا حذفت كل أقسام القرص') }
        }
    } catch { }

    Say ''; Say '[3] BitLocker — مفاتيح الاسترجاع' 'h'
    $bl = 0
    try {
        foreach ($v in @(Get-BitLockerVolume -ErrorAction Stop)) {
            $prot = "$($v.ProtectionStatus)"
            if ($prot -eq 'Off' -and "$($v.VolumeStatus)" -match 'FullyDecrypted') { continue }
            $bl++
            WARN ($v.MountPoint + '  مشفَّر بـ BitLocker  (' + $v.VolumeStatus + ')')
            foreach ($p in @($v.KeyProtector | Where-Object { "$($_.KeyProtectorType)" -match 'RecoveryPassword' })) {
                Say ('      مفتاح الاسترجاع: ' + $p.RecoveryPassword) 'warn'
            }
        }
    } catch { }
    if ($bl -eq 0) { OK 'ما في أقراص مشفّرة — ما في مفاتيح ممكن تضيع' }
    else { NOTE 'مفاتيح الاسترجاع انحفظت بهذا التقرير — اطبعه أو صوّره قبل الفورمات، بدونه ما بتفتح القرص المشفّر' }

    Say ''; Say '[4] قائمة البرامج المثبّتة (لتعرف شو ترجّع)' 'h'
    $apps = New-Object System.Collections.Generic.List[string]
    foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*') {
        foreach ($a in @(Get-ItemProperty -Path $k -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -and -not $_.SystemComponent })) {
            $apps.Add(("$($a.DisplayName)").PadRight(58) + " $($a.DisplayVersion)")
        }
    }
    $apps = @($apps | Sort-Object -Unique)
    try { [System.IO.File]::WriteAllLines((Join-Path $dst 'Installed-Programs.txt'), $apps, (New-Object System.Text.UTF8Encoding $true)); OK ($apps.Count.ToString() + ' برنامج — انحفظت القائمة بـ Installed-Programs.txt') } catch { }
    $wg = Get-Winget
    if ($wg) { try { [void](Run-Exe $wg ('export -o "' + (Join-Path $dst 'winget-apps.json') + '" --accept-source-agreements') -Quiet -TimeoutSec 180); OK 'winget-apps.json — بترجّع فيه برامجك بأمر واحد بعد الفورمات' } catch { } }

    Say ''; Say '[5] نسخ بيانات المحل (بدون أي ملف تنفيذي)' 'h'
    $copied = 0; $bytes = 0L
    $sets = @(
        @{ src = $LogDir; name = 'Logs'; filt = '*.txt', '*.json', '*.csv', '*.log', '*.reg' },
        @{ src = (Join-Path $Root 'Docs'); name = 'Docs'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\Customer'); name = 'Backups-Customer'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\Database'); name = 'Backups-Database'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\IMEI-NVRAM'); name = 'Backups-IMEI-NVRAM'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\EFS'); name = 'Backups-EFS'; filt = '*.*' })
    $skipExt = '.exe', '.dll', '.sys', '.scr', '.ocx', '.cpl', '.msi', '.com'
    foreach ($s in $sets) {
        if (-not (Test-Path -LiteralPath $s.src)) { continue }
        $out = Join-Path $dst $s.name
        foreach ($f in @(Get-ChildItem -LiteralPath $s.src -Recurse -File -ErrorAction SilentlyContinue)) {
            if (Stopping) { break }
            if ($skipExt -contains $f.Extension.ToLower()) { continue }
            $rel = $f.FullName.Substring($s.src.Length).TrimStart('\')
            $to = Join-Path $out $rel
            try {
                New-Item -ItemType Directory -Path (Split-Path $to -Parent) -Force | Out-Null
                Copy-Item -LiteralPath $f.FullName -Destination $to -Force -ErrorAction Stop
                $copied++; $bytes += $f.Length
            } catch { }
        }
    }
    OK ("انتسخ " + $copied + " ملف  (" + (Fmt-GB $bytes) + ")  إلى: " + $dst)
    NOTE 'كل هالملفات بيانات (نصوص وصور وصور أقسام) — فيروس Floxif ما بيصيب هالأنواع'

    Say ''; Say '[6] ملفات تنفيذية بمجلد المحطة — لا تنسخها، نزّلها من جديد' 'h'
    $exe = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Include '*.exe', '*.dll', '*.sys', '*.msi' -ErrorAction SilentlyContinue)
    if ($exe.Count) {
        WARN ($exe.Count.ToString() + ' ملف تنفيذي داخل ' + $Root)
        foreach ($g in @($exe | Group-Object { $_.DirectoryName } | Sort-Object Count -Descending | Select-Object -First 12)) { Say ('      ' + $g.Count.ToString().PadLeft(4) + '   ' + $g.Name) 'dim' }
        try { [System.IO.File]::WriteAllLines((Join-Path $dst 'Executables-DO-NOT-COPY.txt'), @($exe | ForEach-Object { $_.FullName }), (New-Object System.Text.UTF8Encoding $true)) } catch { }
        NOTE 'القائمة الكاملة: Executables-DO-NOT-COPY.txt — هدول بيتنزّلوا من مواقعهم الرسمية بعد الفورمات'
    } else { OK 'ما في ملفات تنفيذية بمجلد المحطة' }

    Say ''; Say '[7] الاشتراكات والدونغلات' 'h'
    NOTE 'TR Tools PRO: الترخيص مربوط ببصمة الجهاز (HWID) — راسل الدعم قبل الفورمات واطلب إعادة ربط، ولا تكرّر محاولات التفعيل بعدها'
    NOTE 'Chimera / DFT / EFT: مربوطة بالدونغل والحساب — بس أعد تثبيت البرنامج وسجّل دخول'
    try {   # the config lives with the host, so read it from disk
        $cfgF = Join-Path $LogDir 'ALYMAN-Config.json'
        if (Test-Path -LiteralPath $cfgF) {
            $cj = Get-Content -LiteralPath $cfgF -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($sp in @($cj.subs.PSObject.Properties)) { if ("$($sp.Value)") { Say ('      ' + $sp.Name + ' : ينتهي ' + $sp.Value) 'dim' } }
        }
    } catch { }

    Prog ''
    Say ''
    OK ('كل شي جاهز بمجلد واحد: ' + $dst)
    NOTE 'انسخ هذا المجلد على فلاشة أو قرص خارجي قبل ما تبلّش الفورمات'
    Summary
    Save-Report 'PRE-FORMAT-REPORT.txt'
    try { Copy-Item -LiteralPath (Join-Path $LogDir 'PRE-FORMAT-REPORT.txt') -Destination $dst -Force -ErrorAction SilentlyContinue } catch { }
    Emit 'open' (Join-Path $dst 'Installed-Programs.txt')
}

# ==================================================================
#  v10.4  -  TECHNICIAN BUILD  (a clean, fast workstation after a fresh Windows)
#  Run as phases so each result can be reviewed before the next:
#     prep -> drivers -> apps -> tune -> scan -> final
# ==================================================================
$ProvReport = $null
function Prov-Sum([string]$t) {
    try {
        if (-not $script:ProvReport) { $script:ProvReport = Join-Path $LogDir 'PROVISION-REPORT.txt' }
        [System.IO.File]::AppendAllText($script:ProvReport, ((Get-Date -Format 'HH:mm') + '  ' + $t + "`r`n"), (New-Object System.Text.UTF8Encoding $true))
    } catch { }
}
$TechApps = @(
    @('Microsoft.VCRedist.2005.x86', 'VC++ 2005 x86'), @('Microsoft.VCRedist.2005.x64', 'VC++ 2005 x64'),
    @('Microsoft.VCRedist.2008.x86', 'VC++ 2008 x86'), @('Microsoft.VCRedist.2008.x64', 'VC++ 2008 x64'),
    @('Microsoft.VCRedist.2010.x86', 'VC++ 2010 x86'), @('Microsoft.VCRedist.2010.x64', 'VC++ 2010 x64'),
    @('Microsoft.VCRedist.2012.x86', 'VC++ 2012 x86'), @('Microsoft.VCRedist.2012.x64', 'VC++ 2012 x64'),
    @('Microsoft.VCRedist.2013.x86', 'VC++ 2013 x86'), @('Microsoft.VCRedist.2013.x64', 'VC++ 2013 x64'),
    @('Microsoft.VCRedist.2015+.x86', 'VC++ 2015-2022 x86'), @('Microsoft.VCRedist.2015+.x64', 'VC++ 2015-2022 x64'),
    @('Microsoft.DotNet.DesktopRuntime.8', '.NET Desktop Runtime 8'), @('Microsoft.DotNet.DesktopRuntime.6', '.NET Desktop Runtime 6'),
    @('Oracle.JavaRuntimeEnvironment', 'Java Runtime'),
    @('Google.PlatformTools', 'ADB و Fastboot'), @('Genymobile.scrcpy', 'Scrcpy'),
    @('Samsung.SmartSwitch', 'Samsung Smart Switch + تعريف سامسونج'), @('Huawei.HiSuite', 'HiSuite + تعريف HDB'),
    @('ClockworkMod.UniversalADBDriver', 'Universal ADB Driver'), @('Apple.iTunes', 'iTunes + تعاريف آيفون'),
    @('mcuee.libusb-win32', 'libusb (TR Tools)'), @('Wibu-Systems.CodeMeterRuntimeKit', 'CodeMeter (دونغلات)'),
    @('7zip.7zip', '7-Zip'), @('RARLab.WinRAR', 'WinRAR'), @('Notepad++.Notepad++', 'Notepad++'), @('MHNexus.HxD', 'HxD'),
    @('voidtools.Everything', 'Everything'), @('Google.Chrome', 'Google Chrome'), @('AnyDesk.AnyDesk', 'AnyDesk'),
    @('TeamViewer.TeamViewer', 'TeamViewer'), @('Telegram.TelegramDesktop', 'Telegram'), @('Rufus.Rufus', 'Rufus'),
    @('ShareX.ShareX', 'ShareX'), @('VideoLAN.VLC', 'VLC'), @('Tonec.InternetDownloadManager', 'Internet Download Manager'),
    @('CPUID.CPU-Z', 'CPU-Z'), @('TechPowerUp.GPU-Z', 'GPU-Z'), @('CrystalDewWorld.CrystalDiskInfo', 'CrystalDiskInfo'),
    @('RevoUninstaller.RevoUninstaller', 'Revo Uninstaller'))
# store apps a workshop PC never uses. Store, Edge, App Installer (winget), Defender UI,
# Terminal, Photos, Calculator, Notepad, Paint and the snipping tool are never touched.
$BloatApps = @('Microsoft.BingNews', 'Microsoft.BingWeather', 'Microsoft.BingSearch', 'Microsoft.GetHelp', 'Microsoft.Getstarted',
    'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.People', 'Microsoft.PowerAutomateDesktop', 'Microsoft.Todos',
    'Microsoft.WindowsFeedbackHub', 'Microsoft.WindowsMaps', 'Clipchamp.Clipchamp', 'Microsoft.MicrosoftOfficeHub',
    'Microsoft.OutlookForWindows', 'MSTeams', 'MicrosoftTeams', 'Microsoft.549981C3F5F10', 'Microsoft.GamingApp',
    'Microsoft.XboxGamingOverlay', 'Microsoft.XboxGameOverlay', 'Microsoft.XboxSpeechToTextOverlay', 'Microsoft.Xbox.TCUI',
    'Microsoft.ZuneVideo', 'Microsoft.YourPhone', 'Microsoft.Windows.DevHome', 'Microsoft.Copilot', 'Microsoft.Windows.Ai.Copilot.Provider',
    'Microsoft.MicrosoftJournal', 'Microsoft.Office.OneNote', 'Microsoft.SkypeApp', 'Microsoft.MixedReality.Portal', 'Microsoft.Wallet')


function Find-AllDetections([datetime]$since) {
    $rows = New-Object System.Collections.Generic.List[string]
    try {
        $names = @{}; foreach ($t in @(Get-MpThreat -ErrorAction SilentlyContinue)) { $names["$($t.ThreatID)"] = "$($t.ThreatName)" }
        foreach ($d in @(Get-MpThreatDetection -ErrorAction SilentlyContinue | Where-Object { $_.InitialDetectionTime -ge $since })) {
            $nm = if ($names["$($d.ThreatID)"]) { $names["$($d.ThreatID)"] } else { 'ThreatID ' + $d.ThreatID }
            foreach ($r in @($d.Resources)) { $rows.Add($nm + '  |  ' + ("$r" -replace '^[a-z]+:_', '')) }
        }
    } catch { }
    return , $rows
}

function T-ThreatList {
    Start-Report 'THREAT LIST'
    Head 'قائمة الملفات المصابة (من سجل Defender)'
    $rows = Find-AllDetections ([datetime]'2000-01-01')
    if ($rows.Count -eq 0) { OK 'ما في أي كشف مسجّل عند Defender'; Summary; Save-Report 'INFECTED-FILES.txt'; return }
    BAD ($rows.Count.ToString() + ' كشف مسجّل:')
    foreach ($r in $rows) { Say ('   ' + $r) 'err' }
    try { [System.IO.File]::WriteAllLines((Join-Path $LogDir 'INFECTED-FILES.txt'), $rows, (New-Object System.Text.UTF8Encoding $true)) } catch { }
    NOTE 'القائمة محفوظة: Logs\\INFECTED-FILES.txt'
    # group by drive so the source of infection is obvious
    $byDrive = @{}
    foreach ($r in $rows) { if ("$r" -match '([A-Za-z]):\\') { $d = $matches[1].ToUpper(); if (-not $byDrive.ContainsKey($d)) { $byDrive[$d] = 0 }; $byDrive[$d]++ } }
    Say ''
    foreach ($d in ($byDrive.Keys | Sort-Object)) { WARN ('قرص ' + $d + ': ' + $byDrive[$d] + ' ملف') }
    Save-Report 'Threat-List.txt'
}

function Prov-Rescue {
    # copy personal data (never programs) out of Windows.old before anyone deletes it
    $wo = Join-Path $env:SystemDrive 'Windows.old\Users'
    if (-not (Test-Path -LiteralPath $wo)) { OK 'ما في Windows.old — ما في شي ينقذ'; Prov-Sum 'Windows.old: غير موجود'; return }
    $dst = Join-Path $Root ('Backups\From-Windows.old_' + (Get-Date -Format 'yyyy-MM-dd'))
    $xf = '*.exe *.dll *.sys *.scr *.msi *.com *.bat *.cmd *.vbs *.js *.ps1 *.lnk *.ocx *.cpl *.tmp'
    $tot = 0
    foreach ($u in @(Get-ChildItem -LiteralPath $wo -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin 'Default', 'Default User', 'Public', 'All Users', 'defaultuser0' })) {
        foreach ($f in 'Desktop', 'Documents', 'Downloads', 'Pictures', 'Videos', 'Music', 'OneDrive\Desktop', 'OneDrive\Documents', 'OneDrive\Pictures') {
            $s = Join-Path $u.FullName $f
            if (-not (Test-Path -LiteralPath $s)) { continue }
            $to = Join-Path $dst ($u.Name + '\' + ($f -replace '\\', '-'))
            Prog ('إنقاذ ' + $u.Name + '\' + $f)
            $r = Run-Exe 'robocopy.exe' ("`"$s`" `"$to`" /E /XJ /R:0 /W:0 /NFL /NDL /NP /NJH /XF $xf") -Quiet -TimeoutSec 3600
            if ($r.Code -lt 8) { $tot++ } else { WARN ('تعذّر نسخ ' + $s + ' (robocopy ' + $r.Code + ')') }
        }
    }
    if ($tot) {
        $sz = 0L; try { $sz = (Get-ChildItem -LiteralPath $dst -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum } catch { }
        OK ('انقذت ملفاتك الشخصية من Windows.old (بدون أي برنامج): ' + [math]::Round($sz / 1GB, 2) + ' GB')
        NOTE $dst
        Prov-Sum ('ملفات شخصية انقذت من Windows.old: ' + [math]::Round($sz / 1GB, 2) + ' GB → ' + $dst)
    } else { OK 'ما لقيت ملفات شخصية بـ Windows.old'; Prov-Sum 'Windows.old: ما فيه ملفات شخصية' }
    NOTE 'Windows.old لسا موجود — ما بينحذف إلا بموافقتك'
}

function T-WinUpdate {
    Head 'تحديثات ويندوز (الأمان والجودة)'
    try {
        Prog 'البحث عن التحديثات…'
        $ses = New-Object -ComObject Microsoft.Update.Session
        $res = $ses.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Software' and IsHidden=0")
        if ($res.Updates.Count -eq 0) { OK 'ويندوز محدّث بالكامل'; Prov-Sum 'تحديثات ويندوز: محدّث'; return }
        $col = New-Object -ComObject Microsoft.Update.UpdateColl
        for ($i = 0; $i -lt $res.Updates.Count; $i++) {
            $u = $res.Updates.Item($i)
            if ($u.Title -match '(?i)preview') { Say ('  [تخطّي — تجريبي] ' + $u.Title) 'dim'; continue }
            try { if (-not $u.EulaAccepted) { $u.AcceptEula() } } catch { }
            Say ('  ' + $u.Title) 'dim'; [void]$col.Add($u)
        }
        if ($col.Count -eq 0) { OK 'ما في تحديثات مطلوبة'; return }
        Prog ('تنزيل ' + $col.Count + ' تحديث…'); $dl = $ses.CreateUpdateDownloader(); $dl.Updates = $col; [void]$dl.Download()
        Prog 'تثبيت…'; $in = $ses.CreateUpdateInstaller(); $in.Updates = $col; $r = $in.Install()
        if ($r.ResultCode -eq 2) { OK ('ثُبّت ' + $col.Count + ' تحديث') } else { WARN ('نتيجة التثبيت: ' + $r.ResultCode) }
        if ($r.RebootRequired) { WARN 'التحديثات تحتاج إعادة تشغيل' }
        Prov-Sum ('تحديثات ويندوز: ' + $col.Count + $(if ($r.RebootRequired) { ' (بدها ريستارت)' } else { '' }))
    } catch { BAD ('تحديثات ويندوز: ' + $_.Exception.Message); Prov-Sum 'تحديثات ويندوز: فشل البحث' }
    finally { Prog '' }
}

function Prov-FullScan {
    $mp = Get-MpCmd
    if (-not $mp) { BAD 'Defender غير موجود'; return }
    $t0 = Get-Date
    Prog 'تحديث تعريفات الفيروسات…'
    [void](Run-Exe $mp '-SignatureUpdate' -Quiet -TimeoutSec 900)
    $vols = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' -ErrorAction SilentlyContinue | ForEach-Object { $_.DeviceID })
    Say ('  الأقراص: ' + ($vols -join '  ')) 'dim'
    Say '  فحص كامل لكل الأقراص — ممكن ياخد ساعة أو أكثر حسب حجم القرص D' 'dim'
    Prog 'فحص كامل…'
    $r = Run-Exe $mp '-Scan -ScanType 2' -TimeoutSec (8 * 3600)
    # a user stop kills MpCmdRun (Code -1) — never treat that as a failure to retry
    if ($r.Stopped -or (Stopping) -or $r.Code -eq -1) { WARN 'الفحص انوقف — انلغى'; [void](Run-Exe $mp '-Cancel' -Quiet -TimeoutSec 30); return }
    if ($r.Code -ne 0 -and $r.Code -ne 2) {
        WARN ('MpCmdRun رجّع ' + $r.Code + ' — إعادة المحاولة بـ Start-MpScan')
        try { Start-MpScan -ScanType FullScan -ErrorAction Stop } catch { BAD ('تعذّر الفحص: ' + $_.Exception.Message) }
        if (Stopping) { [void](Run-Exe $mp '-Cancel' -Quiet -TimeoutSec 30); WARN 'الفحص انوقف — انلغى'; return }
    }
    $rows = Find-AllDetections $t0
    $mins = [math]::Round(((Get-Date) - $t0).TotalMinutes)
    Say ''
    if ($rows.Count -eq 0) { OK ('الفحص الكامل نظيف — ' + $mins + ' دقيقة'); Prov-Sum ('فحص كامل: نظيف (' + $mins + ' دقيقة)') }
    else {
        BAD ($rows.Count.ToString() + ' ملف مصاب')
        foreach ($x in ($rows | Select-Object -First 60)) { Say ('      ' + $x) 'err' }
        try { Remove-MpThreat -ErrorAction SilentlyContinue } catch { }
        $left = @(Get-MpThreat -ErrorAction SilentlyContinue | Where-Object { $_.IsActive })
        if ($left.Count) { WARN ($left.Count.ToString() + ' تهديد لسا فعّال') } else { OK 'Defender عالج كل التهديدات' }
        try { [System.IO.File]::WriteAllLines((Join-Path $LogDir 'INFECTED-FILES.txt'), $rows, (New-Object System.Text.UTF8Encoding $true)) } catch { }
        NOTE 'القائمة الكاملة: Logs\INFECTED-FILES.txt'
        Prov-Sum ('فحص كامل: ' + $rows.Count + ' ملف مصاب — القائمة INFECTED-FILES.txt')
    }
}

function Prov-Step([string]$name, [scriptblock]$sb) {
    # one failing step never stops the rest of the phase
    if (Stopping) { return }
    try { & $sb } catch { WARN ($name + ': ' + $_.Exception.Message + '   [سطر ' + $_.InvocationInfo.ScriptLineNumber + ']'); Prov-Sum ($name + ': خطأ — ' + $_.Exception.Message) }
}
function T-Provision {
    $ph = "$TaskArg"; if (-not $ph) { $ph = 'prep' }
    $os = $null; try { $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop } catch { }
    switch ($ph) {
        'prep' {
            Head 'نسخة الفني ١/٦ — التحضير'
            Prov-Sum '===================== ALYMAN TECH — نسخة فني السوفتوير ====================='
            # first of all: the PC must never sleep in the middle of the job (and stays reachable by AnyDesk)
            foreach ($pa in '-change -standby-timeout-ac 0', '-change -hibernate-timeout-ac 0', '-change -monitor-timeout-ac 30') { [void](Run-Exe 'powercfg.exe' $pa -Quiet -TimeoutSec 30) }
            OK 'السكون مطفي على الكهرباء — الجهاز ما بينام والعمل شغّال، وبيضل متاح لـ AnyDesk'
            Prov-Step 'معلومات النظام' {
            if ($os) { Say ('  ' + $os.Caption + '   build ' + $os.BuildNumber + '   مثبّت ' + $(try { $os.InstallDate.ToString('yyyy-MM-dd') } catch { '' })) ; Prov-Sum ($os.Caption + ' build ' + $os.BuildNumber) }
            try { $l = Get-CimInstance SoftwareLicensingProduct -Filter "PartialProductKey IS NOT NULL AND Name LIKE 'Windows%'" -ErrorAction Stop | Select-Object -First 1; if ([int]$l.LicenseStatus -eq 1) { OK 'ويندوز مفعّل'; Prov-Sum 'التفعيل: مفعّل' } else { WARN ('ويندوز غير مفعّل بعد (حالة ' + $l.LicenseStatus + ') — بيتفعّل لحاله مع الانترنت'); Prov-Sum 'التفعيل: غير مفعّل بعد' } } catch { }
            try { if (Confirm-SecureBootUEFI) { OK 'Secure Boot مفعّل' } else { NOTE 'Secure Boot مطفي (من البيوس — اتركه إذا بتستعمل تعاريف غير موقّعة)' } } catch { }
            foreach ($d in @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' -ErrorAction SilentlyContinue)) { Say ('  ' + $d.DeviceID + '  ' + $d.VolumeName + '   حرّ ' + [math]::Round($d.FreeSpace / 1GB) + ' من ' + [math]::Round($d.Size / 1GB) + ' GB') 'dim' }
            }
            Prov-Step 'الفحص السريع' {
            $mp = Get-MpCmd
            if ($mp) {
                Prog 'تحديث تعريفات الفيروسات…'
                $u = Run-Exe $mp '-SignatureUpdate' -Quiet -TimeoutSec 900
                if ($u.Code -eq 0) { OK 'تعريفات Defender محدّثة' } else { WARN ('تحديث التعريفات رجّع ' + $u.Code) }
                $t0 = Get-Date
                Prog 'فحص سريع…'
                [void](Run-Exe $mp '-Scan -ScanType 1' -Quiet -TimeoutSec 3600)
                $rows = Find-AllDetections $t0
                if ($rows.Count) { BAD ('الفحص السريع لقى ' + $rows.Count + ' ملف'); foreach ($x in $rows) { Say ('      ' + $x) 'err' }; Prov-Sum ('فحص سريع: ' + $rows.Count + ' تهديد') }
                else { OK 'الفحص السريع نظيف'; Prov-Sum 'فحص سريع: نظيف' }
            }
            }
            Say ''; Say 'إنقاذ ملفاتك الشخصية من Windows.old' 'h'
            Prov-Step 'إنقاذ Windows.old' { Prov-Rescue }
            Prov-Step 'إزالة التطبيقات' { T-Debloat }
            Prov-Step 'بدء التشغيل' { T-StartupClean }
        }
        'drivers' {
            Head 'نسخة الفني ٢/٦ — التعاريف وتحديثات ويندوز'
            # driver offers are blocked once the flash settings are applied, so drivers come first
            [void](Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -Name 'ExcludeWUDriversInQualityUpdate' -ErrorAction SilentlyContinue)
            Prov-Step 'تعاريف Windows Update' { $script:TaskArg = 'install'; T-Drivers }
            Prov-Step 'تحديثات ويندوز' { T-WinUpdate }
            Prov-Step 'تعاريف الورشة (من مجلد Drivers — بدون نت)' {
                $infs = @(Get-ChildItem -LiteralPath $DrvDir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)
                if ($infs.Count) { $okN = 0; foreach ($i in $infs) { $r = Run-Exe 'pnputil.exe' ('/add-driver "' + $i.FullName + '" /install') -Quiet -TimeoutSec 180; if ($r.Code -in 0, 259, 3010) { $okN++ } }; OK ('انضاف ' + $okN + ' من ' + $infs.Count + ' تعريف من مجلد الورشة'); Prov-Sum ('تعاريف الورشة: ' + $okN + '/' + $infs.Count) }
                else { NOTE 'مجلد Drivers فاضي' }
            }
            Prov-Step 'الأجهزة الناقصة — من مكتبة مايكروسوفت' { $script:TaskArg = ''; T-DrvWeb }
            Prov-Step 'تعاريف كل أوضاع الجوال' { $script:TaskArg = 'all'; T-DrvModes }
            try { $miss = @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 -and $_.ConfigManagerErrorCode -notin 22, 45 }); if ($miss.Count) { WARN ($miss.Count.ToString() + ' جهاز بلا تعريف:'); foreach ($m in $miss) { Say ('      ' + $m.Name + '   code ' + $m.ConfigManagerErrorCode) 'warn' }; Prov-Sum ('أجهزة بلا تعريف: ' + $miss.Count) } else { OK 'كل الأجهزة معرّفة'; Prov-Sum 'التعاريف: كل الأجهزة معرّفة' } } catch { }
        }
        'apps' {
            Head 'نسخة الفني ٣/٦ — برامج الفني (من مصادرها الرسمية عبر winget)'
            $wg = Get-Winget
            if (-not $wg) { BAD 'winget غير موجود — حدّث App Installer من المتجر'; Prov-Sum 'البرامج: winget غير موجود'; return }
            [void](Run-Exe $wg 'source update --disable-interactivity' -Quiet -TimeoutSec 300)
            $c = @{ ok = 0; have = 0; fail = 0; stop = 0 }; $failed = @()
            foreach ($a in $TechApps) { if (Stopping) { break }; $r = WG-Install $a[0] $a[1]; if ($c.ContainsKey($r)) { $c[$r]++ }; if ($r -eq 'fail') { $failed += $a[1] } }
            Say ''
            OK ('جديد ' + $c.ok + ' · موجود ' + $c.have + ' · فشل ' + $c.fail)
            Prov-Sum ('البرامج: جديد ' + $c.ok + ' · موجود ' + $c.have + ' · فشل ' + $c.fail + $(if ($failed.Count) { ' (' + ($failed -join '، ') + ')' } else { '' }))
            Prov-Step 'قفل الحزم' { T-Pins }
            Prov-Step 'حارس MTP' { T-InstallWatcher }
        }
        'tune' {
            Head 'نسخة الفني ٤/٦ — السرعة وإعدادات التفليش'
            Prov-Step 'تحسين ويندوز 11' { T-Win11 }
            Prov-Step 'إعدادات التفليش' { T-Flash }
            [void](Run-Exe 'powercfg.exe' '/hibernate off' -Quiet -TimeoutSec 30); OK 'السبات مطفي — انشال hiberfil.sys (مساحة + نسخة أصغر)'
            [void](SetReg 'HKCU:\System\GameConfigStore' 'GameDVR_Enabled' 0)
            [void](SetReg 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR' 'AllowGameDVR' 0)
            [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications' 'GlobalUserDisabled' 1)
            [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'Start_TrackDocs' 0)
            [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize' 'StartupDelayInMSec' 0)
            [void](SetReg 'HKCU:\Control Panel\Desktop' 'MenuShowDelay' '50')
            OK 'تسجيل الألعاب والتطبيقات بالخلفية مطفية · تأخير بدء التشغيل صفر'
            Prov-Sum 'السرعة: إعدادات ويندوز 11 + التفليش + السبات مطفي'
        }
        'scan' {
            Head 'نسخة الفني ٥/٦ — فحص الفيروسات الكامل والتدقيق'
            Prov-Step 'الفحص الكامل' { Prov-FullScan }
            Prov-Step 'التدقيق الأمني' { T-SecAudit }
            Prov-Sum 'التدقيق الأمني: Logs\Security-Audit.txt'
        }
        'final' {
            Head 'نسخة الفني ٦/٦ — التنظيف النهائي قبل أخذ النسخة'
            Prov-Step 'تنظيف المؤقتات' { T-Perf }
            Prog 'تنظيف مخزن مكوّنات ويندوز (بياخد دقائق)…'
            [void](Run-Exe 'dism.exe' '/Online /Cleanup-Image /StartComponentCleanup /ResetBase /Quiet' -Quiet -TimeoutSec 3600)
            OK 'مخزن المكوّنات تنظّف — النسخة الاحتياطية بتطلع أصغر'
            [void](Run-Exe 'ipconfig.exe' '/flushdns' -Quiet -TimeoutSec 30)
            Prov-Step 'نقطة استعادة' { T-RestorePoint }
            Prov-Step 'الطبيب الذكي' { T-Doctor }
            Prov-Sum 'التنظيف النهائي: تم — الجهاز جاهز لأخذ النسخة الاحتياطية بعد ريستارت'
        }
        default { BAD ('مرحلة غير معروفة: ' + $ph) }
    }
    Prog ''
}


# ==================================================================
#  v10.5  -  DRIVER CONFLICT CLEANER
#  Phone boxes (Chimera, DFT, EFT, TR, UnlockTool…) each install their own copy of the
#  same Qualcomm / MediaTek / Unisoc / Samsung drivers. Windows then keeps every version
#  in the driver store, phones bind to a random old one, COM numbers climb to COM60+.
#  Rules (safe by construction):
#    - a driver that a CONNECTED device is using right now is never touched
#    - packages are only compared inside the SAME device class: serial (Ports) vs
#      libusb vs WinUSB are different technologies that different boxes need — all kept
#    - a package is removed only when EVERY hardware ID it supports is already covered
#      by a better package that stays — so no phone ever loses its driver
#    - "better" mirrors how Windows itself ranks a driver: signed > newest date > version
#    - every removed package is exported first (pnputil /export-driver) — fully reversible
#    - pnputil /delete-driver runs WITHOUT /force, so Windows refuses anything in use
# ==================================================================
$DrvPhoneClass = @{
    '{4d36e978-e325-11ce-bfc1-08002be10318}' = 'Ports (COM)'
    '{4d36e96d-e325-11ce-bfc1-08002be10318}' = 'Modem'
    '{3f966bd9-fa04-4ec5-991c-d326973b5128}' = 'Android ADB'
    '{88bae032-5a81-49f0-bc3d-a4ff138216d6}' = 'WinUSB'
    '{eb781aaf-9c70-4523-a5df-642a87eca567}' = 'libusb-win32'
    '{ecfb0cfd-74c4-4f52-bbf7-343461cd72ac}' = 'libusbK'
    '{eec5ad98-8080-425f-922a-dabf3de3f69a}' = 'WPD / MTP'
    '{36fc9e60-c465-11cf-8056-444553540000}' = 'USB'
}
$DrvUsbClass = '{36fc9e60-c465-11cf-8056-444553540000}'
# Qualcomm MediaTek Unisoc Samsung Huawei Xiaomi Google Motorola LG HTC OnePlus OPPO vivo Apple
# FTDI Prolific CH340 SiLabs ZTE Lenovo Sony Allwinner Rockchip
$DrvPhoneVid = '05C6|0E8D|1782|04E8|12D1|2717|18D1|22B8|1004|0BB4|2A70|22D9|2D95|339B|05AC|0403|067B|1A86|10C4|19D2|17EF|0FCE|1F3A|2207'
$DrvNeverTouch = 'Extension', 'SoftwareComponent'

function Drv-Ver([string]$v) { try { return [version]($v.Trim()) } catch { return [version]'0.0' } }

# conservative planner — pure function, no system calls (unit-tested offline)
# pkg: @{ inf; orig; prov; cls; clsName; ver([version]); date([datetime]); boot; signed; hw(string[]); live; ghost; why; by }
# Safety invariants:
#   1. never removes a package that is in use (live) or boot-critical or in a protected class
#   2. never removes the NEWEST version of any driver family -> no device loses its driver
#   3. an older copy is removed only when its hardware IDs are all served by the kept newer copy
#   4. every removal names the package that replaces it (reason computed up front, never blank)
function Drv-Plan($pkgs) {
    $keep = New-Object System.Collections.Generic.List[object]
    $drop = New-Object System.Collections.Generic.List[object]
    $protected = { param($p) ($p.boot -or ($DrvNeverTouch -contains $p.clsName) -or $p.live) }
    foreach ($p in $pkgs) { if (& $protected $p) { $p.why = $(if ($p.live) { 'مستعمل الآن' } else { 'محمي (إقلاع/إضافة)' }); $keep.Add($p) } }
    $work = @($pkgs | Where-Object { -not (& $protected $_) })
    # family = same original INF name + same provider + same class (e.g. every copy of ssudmdm.inf by Samsung)
    foreach ($g in @($work | Group-Object { "$($_.orig)|$($_.prov)|$($_.cls)" })) {
        $s = @($g.Group | Sort-Object @{ e = { [int][bool]$_.signed }; Descending = $true }, @{ e = { $_.date }; Descending = $true }, @{ e = { $_.ver }; Descending = $true })
        $newest = $s[0]
        $newest.why = $(if ($s.Count -gt 1) { 'الأحدث من ' + $s.Count + ' نسخ' } else { 'الوحيد' })
        $keep.Add($newest)
        $hwNew = @($newest.hw | Where-Object { $_ })
        foreach ($old in @($s | Select-Object -Skip 1)) {
            $hwOld = @($old.hw | Where-Object { $_ })
            $covered = ($hwOld.Count -eq 0) -or (@($hwOld | Where-Object { $hwNew -notcontains $_ }).Count -eq 0)
            $desc = $old.prov + ' · ' + $old.orig + ' · v' + $old.ver
            if ($covered) { $old.why = 'نسخة أقدم — الأحدث يغطّيها: ' + $newest.prov + ' · v' + $newest.ver; $old.by = $newest; $drop.Add($old) }
            else { $old.why = 'نسخة أقدم لكن فيها أجهزة ما بتغطيها الأحدث — تبقى'; $keep.Add($old) }
        }
    }
    return @{ keep = $keep; drop = $drop }
}

function Drv-Ghosts {
    $out = New-Object System.Collections.Generic.List[object]
    foreach ($d in @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { -not $_.Present })) {
        $id = "$($d.InstanceId)"; $cg = "$($d.ClassGuid)".ToLower()
        if ($id -match '^(ROOT|SWD\\MSRRAS|HTREE)\\') { continue }               # software-created — leave alone
        $isPhoneVid = $id -match ('VID_(' + $DrvPhoneVid + ')')
        if (($DrvPhoneClass.ContainsKey($cg) -and $cg -ne $DrvUsbClass) -or $isPhoneVid) { $out.Add($d) }
    }
    return , $out
}

# A "poison" package: its INF installs a service whose binary is in neither the package nor Windows.
# Windows still picks it (newer date than the inbox driver), and every device it lands on fails
# (Code 1 / 10 / 31) - e.g. an old repackaged wpdmtp.inf that adds the long-gone WpdUSB filter,
# which breaks MTP on every phone brand. Detected from the INF itself, not guessed.
function Drv-Broken($pkgs) {
    $out = New-Object System.Collections.Generic.List[object]
    $sys = Join-Path $env:SystemRoot 'System32'
    foreach ($p in $pkgs) {
        $f = Join-Path $env:SystemRoot ('INF\' + $p.inf)
        $t = ''; try { $t = Get-Content -LiteralPath $f -Raw -ErrorAction Stop } catch { continue }
        $miss = New-Object System.Collections.Generic.List[string]
        foreach ($ln in ($t -split "`r?`n")) {
            $l = ($ln -replace ';.*$', '').Trim()
            if ($l -notmatch '(?i)^ServiceBinary\s*=\s*"?([^"]+?)"?\s*$') { continue }
            $v = $matches[1].Trim(); $leaf = Split-Path $v -Leaf
            $dest = $v -replace '^%12%', (Join-Path $sys 'drivers') -replace '^%11%', $sys -replace '^%10%', $env:SystemRoot
            if ($dest -match '%') { continue }                          # a DIRID we do not resolve - never guess
            if (Test-Path -LiteralPath $dest) { continue }
            if ($p.dir -and @(Get-ChildItem -LiteralPath $p.dir -Filter $leaf -Recurse -File -ErrorAction SilentlyContinue).Count) { continue }
            if (-not $miss.Contains($leaf)) { $miss.Add($leaf) }
        }
        if ($miss.Count) { $out.Add(@{ p = $p; miss = $miss }) }
    }
    return , $out
}

function T-DrvClean {
    $arg = "$TaskArg"
    if ($arg -like 'apply|*') { DrvClean-Apply $arg.Substring(6); return }
    Start-Report 'DRIVER CLEAN'
    Head 'التعاريف المتضاربة والأجهزة الشبح — الحالة الحقيقية، وإنت بتختار'

    Prog 'قراءة مخزن التعاريف…'
    $all = @()
    try { $all = @(Get-WindowsDriver -Online -ErrorAction Stop | Where-Object { -not $_.Inbox -and "$($_.Driver)" -match '^oem\d+\.inf$' }) }
    catch { BAD ('تعذّر قراءة مخزن التعاريف: ' + $_.Exception.Message); NOTE 'شغّل الأداة كمسؤول'; Prog ''; return }
    Say ('  ' + $all.Count + ' حزمة تعريف مضافة على الجهاز (غير تعاريف ويندوز الأصلية)') 'dim'

    Prog 'ربط كل جهاز بتعريفه…'
    $devs = @(Get-PnpDevice -ErrorAction SilentlyContinue)
    $present = @{}; foreach ($d in $devs) { $present["$($d.InstanceId)"] = [bool]$d.Present }
    $liveInf = @{}; $ghostInf = @{}
    foreach ($pp in @($devs | Get-PnpDeviceProperty -KeyName 'DEVPKEY_Device_DriverInfPath' -ErrorAction SilentlyContinue)) {
        $inf = "$($pp.Data)".ToLower(); if ($inf -notmatch '^oem\d+\.inf$') { continue }
        if ($present["$($pp.InstanceId)"]) { $liveInf[$inf] = 1 } else { $ghostInf[$inf] = 1 }
    }
    $pkgs = New-Object System.Collections.Generic.List[object]
    foreach ($d in $all) {
        $inf = "$($d.Driver)".ToLower()
        $pkgs.Add(@{ inf = $inf; orig = (Split-Path "$($d.OriginalFileName)" -Leaf).ToLower(); prov = "$($d.ProviderName)"; cls = "$($d.ClassGuid)".ToLower(); clsName = "$($d.ClassName)"
                     ver = (Drv-Ver "$($d.Version)"); date = $(try { [datetime]$d.Date } catch { [datetime]'2000-01-01' }); boot = [bool]$d.BootCritical
                     signed = $false; hw = @(); live = $liveInf.ContainsKey($inf); ghost = $ghostInf.ContainsKey($inf); why = ''; by = $null; dir = (Split-Path "$($d.OriginalFileName)" -Parent) })
    }
    # hardware IDs + signature are only needed where a driver exists in more than one copy
    $multi = @($pkgs | Group-Object { "$($_.orig)|$($_.prov)|$($_.cls)" } | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Group })
    $i = 0
    foreach ($p in $multi) {
        if (Stopping) { Prog ''; return }
        $i++; Prog ('تحليل النسخ المكرّرة ' + $i + ' / ' + $multi.Count)
        try { $p.hw = @(Get-WindowsDriver -Online -Driver $p.inf -ErrorAction Stop | ForEach-Object { "$($_.HardwareId)".ToLower() } | Where-Object { $_ } | Select-Object -Unique) } catch { }
        try { foreach ($c in @(Get-ChildItem -LiteralPath $p.dir -Filter *.cat -File -ErrorAction SilentlyContinue | Select-Object -First 1)) { $p.signed = ("$((Get-AuthenticodeSignature -LiteralPath $c.FullName -ErrorAction Stop).Status)" -eq 'Valid') } } catch { }
    }
    $plan = Drv-Plan $pkgs
    $ghosts = Drv-Ghosts
    Prog 'فحص حزم التعاريف المعطوبة…'
    $broken = Drv-Broken $pkgs
    Prog ''

    Say ''; Say 'حزم تعاريف معطوبة (بتخرّب كل جهاز بتنركّب عليه):' 'h'
    if ($broken.Count -eq 0) { OK 'ما في — كل حزمة ملفاتها كاملة' }
    foreach ($b in $broken) { BAD ($b.p.prov + ' · ' + $b.p.orig + ' (' + $b.p.inf + ') · v' + $b.p.ver + '   ← بتطلب ' + ($b.miss -join ', ') + ' — مش موجود بالحزمة ولا بالويندوز' + $(if ($b.p.live) { ' — ومركّبة الآن على جهاز' } else { '' })) }
    Say ''; Say 'تعاريف مكرّرة (نسخ أقدم من نفس التعريف):' 'h'
    if ($plan.drop.Count -eq 0) { OK 'ما في — كل تعريف موجود بنسخة وحدة مناسبة' }
    foreach ($x in $plan.drop) { WARN ($x.prov + ' · ' + $x.orig + ' · v' + $x.ver + ' (' + $x.date.ToString('yyyy-MM-dd') + ')   ← ' + $x.why) }
    Say ''; Say 'أجهزة شبح (مو موصولة، ومحجوز إلها مكان):' 'h'
    if ($ghosts.Count -eq 0) { OK 'ما في' }
    foreach ($g in $ghosts) { Say ('   ' + $(if ($g.FriendlyName) { $g.FriendlyName } else { $g.Class }) + '   ' + $g.InstanceId) 'dim' }

    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $n = 0
    foreach ($b in $broken) { $n++; $id = 'b' + $n; $lb = ($b.p.prov + ' · ' + $b.p.orig + ' · v' + $b.p.ver); $map[$id] = @{ kind = 'broken'; inf = $b.p.inf; label = $lb }; $items.Add(@{ id = $id; t = ('حزمة معطوبة: ' + $lb); d = ('ناقصها ' + ($b.miss -join ', ') + ' — بعد ما تنشال ويندوز بيرجع لتعريفه الأصلي السليم'); on = $true }) }
    $n = 0
    foreach ($x in $plan.drop) { $n++; $id = 'd' + $n; $map[$id] = @{ kind = 'drv'; inf = $x.inf; label = ($x.prov + ' · ' + $x.orig + ' · v' + $x.ver) }; $items.Add(@{ id = $id; t = ('تعريف: ' + $x.prov + ' · ' + $x.orig + ' · v' + $x.ver); d = $x.why; on = $true }) }
    $n = 0
    foreach ($g in $ghosts) { $n++; $id = 'g' + $n; $nm = $(if ($g.FriendlyName) { "$($g.FriendlyName)" } else { "$($g.Class)" }); $map[$id] = @{ kind = 'ghost'; iid = "$($g.InstanceId)"; label = $nm }; $items.Add(@{ id = $id; t = ('جهاز شبح: ' + $nm); d = "$($g.InstanceId)"; on = $true }) }
    Pick-Save 'drvclean' $map
    if ($items.Count) { Pick-Emit 'drvclean' 'التعاريف المتضاربة — اختار شو ينشال' 'أحدث نسخة من كل تعريف والتعاريف المستعملة مش بالقائمة أصلاً. قبل التنفيذ: نقطة استعادة + نسخة من كل تعريف بينشال.' $items }
    Summary; Save-Report 'Driver-Clean-Preview.txt'
}

function DrvClean-Apply([string]$sel) {
    Start-Report 'DRIVER CLEAN - APPLY'
    Head 'تنفيذ اللي اخترته من التعاريف والأجهزة — مع تأكيد كل خطوة'
    $plan = Pick-Load 'drvclean'
    if (-not $plan) { BAD 'ما في قائمة محفوظة — اعمل المعاينة أول'; return }
    $tok = Pick-Tokens $sel
    if ($tok.Count -eq 0) { WARN 'ما اخترت شي'; return }
    T-RestorePoint
    if (Stopping) { return }
    $bk = Join-Path $Root ('Backups\Drivers\_Removed_' + (Get-Date -Format 'yyyy-MM-dd_HHmm'))
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('ALYMAN TECH - تعاريف انشالت باختيارك   ' + (Get-Date -Format 'yyyy-MM-dd HH:mm'))
    $lines.Add('للإرجاع: حلّال التعاريف ← «استرجاع من مجلد آخر» واختر هالمجلد'); $lines.Add('')
    $okN = 0; $badN = 0
    foreach ($t in $tok) {
        if (Stopping) { break }
        $it = Pick-Get $plan $t.id; if (-not $it) { WARN ('عنصر غير معروف: ' + $t.id); continue }
        if ($it.kind -eq 'ghost') {
            $d = Get-PnpDevice -InstanceId $it.iid -ErrorAction SilentlyContinue
            if (-not $d) { OK ('ما عاد موجود أصلاً: ' + $it.label); continue }
            if ($d.Present) { WARN ('تخطّيته لأنه صار موصول الآن: ' + $it.label); continue }
            [void](Run-Exe 'pnputil.exe' ('/remove-device "' + $it.iid + '"') -Quiet -TimeoutSec 60)
            if (Get-PnpDevice -InstanceId $it.iid -ErrorAction SilentlyContinue) { BAD ('ويندوز رفض إزالته: ' + $it.label); $badN++ } else { OK ('تأكدت — انشال الجهاز الشبح: ' + $it.label); $okN++ }
        } else {
            $inf = "$($it.inf)"
            $to = Join-Path $bk ($inf -replace '\.inf$', '')
            New-Item -ItemType Directory -Path $to -Force | Out-Null
            $e = Run-Exe 'pnputil.exe' ('/export-driver ' + $inf + ' "' + $to + '"') -Quiet -TimeoutSec 120
            if ($e.Code -ne 0 -or -not @(Get-ChildItem -LiteralPath $to -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue).Count) { WARN ('ما انحذف لأن النسخة الاحتياطية فشلت: ' + $it.label); $badN++; continue }
            [void](Run-Exe 'pnputil.exe' ('/delete-driver ' + $inf + $(if ($it.kind -eq 'broken') { ' /uninstall' } else { '' })) -Quiet -TimeoutSec 180)
            $still = @(Get-WindowsDriver -Online -ErrorAction SilentlyContinue | Where-Object { "$($_.Driver)" -eq $inf }).Count
            if ($still) { BAD ('ويندوز رفض حذفه (مستعمل): ' + $it.label); $badN++; $lines.Add('KEPT   ' + $inf + '  ' + $it.label) }
            else { OK ('تأكدت — انشال التعريف: ' + $it.label); $okN++; $lines.Add('REMOVED  ' + $inf + '  ' + $it.label) }
        }
    }
    if (Test-Path -LiteralPath $bk) { try { [System.IO.File]::WriteAllLines((Join-Path $bk 'READ-ME.txt'), $lines, (New-Object System.Text.UTF8Encoding $true)) } catch { }; NOTE ('نسخة من التعاريف اللي انشالت: ' + $bk) }
    [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 120)
    $prob = Get-ProblemDevices
    Say ''
    OK ('نجح ' + $okN + ' · ما نجح ' + $badN)
    if ($prob.Count) { WARN ('الحالة الحقيقية الآن: ' + $prob.Count + ' جهاز فيه مشكلة تعريف') } else { OK 'الحالة الحقيقية الآن: مدير الأجهزة نظيف' }
    Summary; Save-Report 'Driver-Clean-Report.txt'
    Emit 'devprob' $prob.ToArray()
}


# ==================================================================
#  v10.6  -  REAL STATE + YOU CHOOSE
#  1. Nothing is deleted or removed without a list the technician ticks first.
#     scan  -> prints the real state, saves the plan, opens a pick list in the window
#     apply|id,id:opt,...  -> does ONLY the ticked items
#  2. Every result is verified after the action (re-read from Windows), and the log
#     says what really happened — never "done" when Windows refused.
# ==================================================================
function Pick-File([string]$k) { Join-Path $LogDir ('Pick-' + $k + '.json') }
function Pick-Save([string]$k, $map) {
    $o = @{ made = (Get-Date).ToString('s'); items = $map }
    try { [System.IO.File]::WriteAllText((Pick-File $k), ($o | ConvertTo-Json -Depth 6), (New-Object System.Text.UTF8Encoding $false)) } catch { }
}
function Pick-Load([string]$k) {
    $f = Pick-File $k
    if (-not (Test-Path -LiteralPath $f)) { return $null }
    try { return ([System.IO.File]::ReadAllText($f) | ConvertFrom-Json) } catch { return $null }
}
function Pick-Get($plan, [string]$id) { try { return $plan.items.$id } catch { return $null } }
function Pick-Tokens([string]$s) {
    $out = New-Object System.Collections.Generic.List[object]
    foreach ($t in ("$s" -split ',')) { $t = $t.Trim(); if (-not $t) { continue }; $p = $t.Split(':'); $out.Add(@{ id = $p[0]; opt = $(if ($p.Count -gt 1) { $p[1] } else { '' }) }) }
    return , $out
}
function Pick-Emit([string]$k, [string]$title, [string]$note, $items) {
    $arr = New-Object System.Collections.Generic.List[object]; foreach ($x in $items) { $arr.Add($x) }
    Emit 'pick' @{ k = $k; title = $title; note = $note; items = $arr.ToArray() }
    Say ''
    NOTE 'انفتحت قائمة بالنافذة — علّم اللي بدك ياه واضغط «تنفيذ المحدد». ما بينحذف شي بدون اختيارك.'
}

# Defender resources look like  file:_D:\x\y.exe   or  containerfile:_D:\a.rar->inner\b.exe
function Mp-FileOf($res) {
    $r = "$res"
    if ($r -notmatch '^(file|containerfile):_(.+)$') { return '' }
    $p = $matches[2]; $i = $p.IndexOf('->'); if ($i -gt 0) { $p = $p.Substring(0, $i) }
    return $p.Trim()
}
function Get-ThreatRows {
    $rows = New-Object System.Collections.Generic.List[object]
    $names = @{}; foreach ($t in @(Get-MpThreat -ErrorAction SilentlyContinue)) { $names["$($t.ThreatID)"] = "$($t.ThreatName)" }
    foreach ($d in @(Get-MpThreatDetection -ErrorAction SilentlyContinue)) {
        $sid = [int]$d.ThreatStatusID
        $nm = $(if ($names["$($d.ThreatID)"]) { $names["$($d.ThreatID)"] } else { 'ThreatID ' + $d.ThreatID })
        foreach ($r in @($d.Resources)) {
            $f = Mp-FileOf $r; if (-not $f) { continue }
            $rows.Add(@{ name = $nm; file = $f; sid = $sid; exists = (Test-Path -LiteralPath $f); unres = ($sid -in 1, 102, 103, 105, 107)
                         archive = ("$r" -match '->' -or $f -match '(?i)\.(rar|zip|7z|cab|iso)$') })
        }
    }
    return , $rows
}

function T-Threats {
    $a = "$TaskArg"
    if ($a -like 'apply|*') { Threats-Apply $a.Substring(6); return }
    Start-Report 'THREATS'
    Head 'التهديدات — الحالة الحقيقية الآن'
    Prog 'قراءة سجل Defender والتأكد من كل ملف على القرص…'
    $rows = Get-ThreatRows
    Prog ''
    $real = @($rows | Where-Object { $_.exists -and $_.unres } | Group-Object { $_.file.ToLower() } | ForEach-Object { $_.Group[0] })
    $hist = @($rows | Where-Object { -not $_.exists } | Group-Object { $_.file.ToLower() } | ForEach-Object { $_.Group[0] })
    $done = @($rows | Where-Object { -not $_.unres }).Count
    Say ''; Say 'ملفات مصابة موجودة فعلاً على الجهاز:' 'h'
    if ($real.Count -eq 0) { OK 'ولا ملف — ما في أي ملف مصاب موجود على القرص الآن' }
    foreach ($x in $real) { BAD ($x.name + '   ' + $x.file) }
    Say ''; Say 'سجل قديم (الملف ما عاد موجود — مو تهديد):' 'h'
    if ($hist.Count -eq 0) { OK 'ما في' } else { NOTE ($hist.Count.ToString() + ' سجل'); foreach ($x in ($hist | Select-Object -First 15)) { Say ('   ' + $x.name + '   ' + $x.file) 'dim' }; if ($hist.Count -gt 15) { Say ('   … و ' + ($hist.Count - 15) + ' غيرهم') 'dim' } }
    if ($done) { Say ''; OK ('Defender عالج سابقاً ' + $done + ' كشف (محجور/منظّف)') }

    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $i = 0
    foreach ($x in $real) {
        $i++; $id = 't' + $i; $map[$id] = @{ file = $x.file; name = $x.name }
        $items.Add(@{ id = $id; t = $x.name; d = $x.file; on = $true; def = $(if ($x.archive) { 'bin' } else { 'mp' })
                      opts = @(@{ v = 'mp'; label = 'معالجة Defender (حجر)' }, @{ v = 'bin'; label = 'سلة المحذوفات' }, @{ v = 'del'; label = 'حذف نهائي' }) })
    }
    if ($hist.Count) { $map['h'] = @{ n = $hist.Count }; $items.Add(@{ id = 'h'; t = ('مسح سجل الحماية القديم (' + $hist.Count + ' سجل لملفات محذوفة)'); d = 'بيمسح سجل Defender — الملفات المصابة الموجودة (إن وُجدت) بتنكشف من جديد بأي فحص'; on = ($real.Count -eq 0) }) }
    Pick-Save 'threats' $map
    if ($items.Count) { Pick-Emit 'threats' 'التهديدات — اختار شو بدك تعالج' 'الموجود فعلاً على القرص بس، مع خيار طريقة المعالجة لكل ملف.' $items }
    Summary; Save-Report 'Threats.txt'
    Emit 'av' (Get-AvState)
}

function Threats-Apply([string]$sel) {
    Start-Report 'THREATS - APPLY'
    Head 'تنفيذ اللي اخترته — مع تأكيد النتيجة'
    $plan = Pick-Load 'threats'
    if (-not $plan) { BAD 'ما في قائمة محفوظة — اعمل «التهديدات» أول'; return }
    $mp = Get-MpCmd
    try { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction Stop } catch { }
    foreach ($t in (Pick-Tokens $sel)) {
        if (Stopping) { break }
        $it = Pick-Get $plan $t.id; if (-not $it) { WARN ('عنصر غير معروف: ' + $t.id); continue }
        if ($t.id -eq 'h') { Mp-HistoryClear; continue }
        $f = "$($it.file)"
        if (-not (Test-Path -LiteralPath $f)) { OK ('ما عاد موجود أصلاً: ' + $f); continue }
        switch ($t.opt) {
            'bin' { try { [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($f, 'OnlyErrorDialogs', 'SendToRecycleBin') } catch { WARN ('تعذّر: ' + $_.Exception.Message) } }
            'del' { try { Remove-Item -LiteralPath $f -Force -ErrorAction Stop } catch { WARN ('تعذّر: ' + $_.Exception.Message) } }
            default {
                if ($mp) { Prog ('Defender يعالج ' + (Split-Path $f -Leaf)); [void](Run-Exe $mp ('-Scan -ScanType 3 -File "' + $f + '"') -Quiet -TimeoutSec 900); Prog '' }
            }
        }
        if (Test-Path -LiteralPath $f) { BAD ('لسا موجود: ' + $f + $(if ($t.opt -in '', 'mp') { $(if ("$f" -match '(?i)\.(rar|zip|7z|cab|iso)$') { '   ← Defender ما بيحجر الأرشيفات — اختار «سلة المحذوفات» أو «حذف نهائي»' } else { '   ← Defender ما حجره (ممكن يكون مسموح له بسجل الحماية أو الملف مقفول) — اختار «سلة المحذوفات» أو «حذف نهائي»' }) } else { '' })) }
        else { OK ('تأكدت — ما عاد موجود: ' + $f + '   (' + $(switch ($t.opt) { 'bin' { 'بسلة المحذوفات' } 'del' { 'انحذف نهائياً' } default { 'Defender حجره' } }) + ')') }
    }
    $allRows = Get-ThreatRows   # returned as one list object: unroll it before filtering
    $left = @($allRows | Where-Object { $_.exists -and $_.unres } | Group-Object { $_.file.ToLower() })
    Say ''
    if ($left.Count) { WARN ('الحالة الحقيقية الآن: ' + $left.Count + ' ملف مصاب لسا موجود'); foreach ($g in $left) { Say ('   ' + $g.Group[0].name + '   ' + $g.Group[0].file) 'dim' } } else { OK 'الحالة الحقيقية الآن: ولا ملف مصاب موجود على القرص' }
    Summary; Save-Report 'Threats-Apply.txt'
    Emit 'av' (Get-AvState)
}

function Mp-HistoryClear {
    $before = @(Get-MpThreatDetection -ErrorAction SilentlyContinue).Count
    $hd = Join-Path $env:ProgramData 'Microsoft\Windows Defender\Scans\History\Service\DetectionHistory'
    $err = ''
    if (Test-Path -LiteralPath $hd) { try { Get-ChildItem -LiteralPath $hd -Force -ErrorAction Stop | Remove-Item -Recurse -Force -ErrorAction Stop } catch { $err = $_.Exception.Message } }
    $after = @(Get-MpThreatDetection -ErrorAction SilentlyContinue).Count
    if ($after -lt $before) { OK ('سجل الحماية: كان ' + $before + ' — صار ' + $after) }
    elseif ($err) { WARN ('ويندوز رفض مسح السجل: ' + $err) }
    else { WARN ('انمسحت ملفات السجل، بس Defender لسا عم يعرض ' + $after + ' سجل من ذاكرته — بيختفي بعد إعادة التشغيل، والطبيب بيأكّد') }
}

# ---------------- Windows apps: list -> pick -> remove only the ticked ----------------
function T-Debloat {
    $a = "$TaskArg"
    if ($a -like 'apply|*') {
        Head 'إزالة التطبيقات اللي اخترتها'
        $plan = Pick-Load 'debloat'; if (-not $plan) { BAD 'ما في قائمة محفوظة'; return }
        foreach ($t in (Pick-Tokens $a.Substring(6))) {
            $it = Pick-Get $plan $t.id; if (-not $it) { continue }; $name = "$($it.name)"
            try { foreach ($p in @(Get-AppxPackage -AllUsers -Name $name -ErrorAction SilentlyContinue)) { try { Remove-AppxPackage -Package $p.PackageFullName -AllUsers -ErrorAction Stop } catch { try { Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop } catch { } } } } catch { }
            try { foreach ($p in @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq $name })) { try { Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -ErrorAction Stop | Out-Null } catch { } } } catch { }
            if (@(Get-AppxPackage -AllUsers -Name $name -ErrorAction SilentlyContinue).Count) { BAD ('لسا مثبّت: ' + $name) } else { OK ('تأكدت — انشال: ' + $name) }
        }
        return
    }
    Head 'تطبيقات ويندوز اللي ما بتلزم الورشة — اختار شو ينشال'
    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $i = 0
    foreach ($name in $BloatApps) {
        if (@(Get-AppxPackage -AllUsers -Name $name -ErrorAction SilentlyContinue).Count) { $i++; $map['b' + $i] = @{ name = $name }; $items.Add(@{ id = 'b' + $i; t = $name; d = ''; on = $true }); Say ('  موجود: ' + $name) 'dim' }
    }
    if ($items.Count -eq 0) { OK 'ما في ولا تطبيق زايد مثبّت'; Prov-Sum 'تطبيقات زائدة: لا يوجد'; return }
    Pick-Save 'debloat' $map
    Pick-Emit 'debloat' 'تطبيقات ويندوز — اختار شو ينشال' 'المتجر و Edge و winget والحماية مش بالقائمة أصلاً.' $items
    Prov-Sum ('تطبيقات زائدة موجودة: ' + $items.Count + ' — بانتظار اختيارك')
}

# ---------------- startup entries: list -> pick ----------------
function T-StartupClean {
    $a = "$TaskArg"
    if ($a -like 'apply|*') {
        Head 'إيقاف التشغيل التلقائي للي اخترته'
        $plan = Pick-Load 'startup'; if (-not $plan) { BAD 'ما في قائمة محفوظة'; return }
        try { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction Stop } catch { }
        foreach ($t in (Pick-Tokens $a.Substring(6))) {
            $it = Pick-Get $plan $t.id; if (-not $it) { continue }
            if ($it.kind -eq 'reg') {
                try { Remove-ItemProperty -Path $it.key -Name $it.name -ErrorAction Stop } catch { }
                if ($null -ne (Get-ItemProperty -Path $it.key -Name $it.name -ErrorAction SilentlyContinue)) { BAD ('لسا موجود: ' + $it.name) } else { OK ('تأكدت — ما عاد يشتغل تلقائياً: ' + $it.name) }
            } else {
                try { [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($it.path, 'OnlyErrorDialogs', 'SendToRecycleBin') } catch { }
                if (Test-Path -LiteralPath $it.path) { BAD ('لسا موجود: ' + $it.path) } else { OK ('تأكدت — انتقل لسلة المحذوفات: ' + (Split-Path $it.path -Leaf)) }
            }
        }
        return
    }
    Head 'التشغيل التلقائي — اختار شو يوقف'
    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $i = 0
    foreach ($k in 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run') {
        $pp = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue; if (-not $pp) { continue }
        foreach ($pr in ($pp.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' })) {
            if ($pr.Name -match '^(SecurityHealth|RtkAudUService|WindowsDefender)') { continue }      # never offer Windows' own security / audio
            $i++; $id = 's' + $i; $map[$id] = @{ kind = 'reg'; key = $k; name = $pr.Name }
            $items.Add(@{ id = $id; t = $pr.Name; d = "$($pr.Value)"; on = ($pr.Name -match '^(MicrosoftEdgeAutoLaunch|GoogleChromeAutoLaunch)') })
            Say ('  ' + $pr.Name + '   ' + $pr.Value) 'dim'
        }
    }
    foreach ($sf in @([Environment]::GetFolderPath('Startup'), [Environment]::GetFolderPath('CommonStartup'))) {
        foreach ($f in @(Get-ChildItem -LiteralPath $sf -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'desktop.ini' })) {
            $i++; $id = 's' + $i; $map[$id] = @{ kind = 'file'; path = $f.FullName }
            $items.Add(@{ id = $id; t = $f.BaseName; d = $f.FullName; on = $false }); Say ('  ' + $f.Name) 'dim'
        }
    }
    if ($items.Count -eq 0) { OK 'ما في برامج بتشتغل تلقائياً'; return }
    Pick-Save 'startup' $map
    Pick-Emit 'startup' 'التشغيل التلقائي — اختار شو يوقف' 'إيقافها ما بيحذف البرنامج، بس ما عاد يفتح لحاله مع الويندوز.' $items
}



# ==================================================================
#  v10.7  -  AUTO-HEAL
#  Any device that shows up broken (phone, box, PC part) is repaired in
#  one pass, every step verified against Device Manager:
#    1) the matching repair for its error code (filters, enable, restart)
#    2) a driver from the shop's own Drivers folder - only INF files that
#       name this exact hardware ID
#    3) the official driver from Microsoft Update - only an update whose
#       hardware ID matches this device (nothing else is touched)
#    4) still nothing: the hardware IDs go to Logs\Driver-Needed.json with
#       a Microsoft Catalog link, so the right driver can be found and
#       dropped into the Drivers folder - the next connect installs it.
# ==================================================================
$HealNeedFile = Join-Path $LogDir 'Driver-Needed.json'

function Heal-Ids($dev) {
    $ids = New-Object System.Collections.Generic.List[string]
    foreach ($x in @($dev.HardwareID) + @($dev.CompatibleID)) { if ($x -and -not $ids.Contains("$x")) { $ids.Add("$x") } }
    if ($ids.Count -eq 0 -and "$($dev.DeviceID)" -match '^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})') { $ids.Add($matches[1]) }
    return , $ids
}
# short forms worth matching inside an INF: USB\VID_xxxx&PID_yyyy (with and without &MI_zz)
function Heal-Keys($ids) {
    $k = New-Object System.Collections.Generic.List[string]
    foreach ($i in $ids) {
        $u = "$i".ToUpper()
        if ($u -match '^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(&MI_[0-9A-F]{2})?)') { if (-not $k.Contains($matches[1])) { $k.Add($matches[1]) } }
        elseif ($u -match '^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})') { if (-not $k.Contains($matches[1])) { $k.Add($matches[1]) } }
        elseif ($u -notmatch '^USB\\(CLASS|COMPOSITE)' -and $u.Length -gt 8) { if (-not $k.Contains($u)) { $k.Add($u) } }
    }
    return , $k
}
function Heal-LocalInfs($keys) {
    $hit = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $DrvDir) -or $keys.Count -eq 0) { return , $hit }
    foreach ($f in @(Get-ChildItem -LiteralPath $DrvDir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)) {
        $t = ''; try { $t = (Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop).ToUpper() } catch { continue }
        foreach ($k in $keys) { if ($t.Contains($k)) { $hit.Add($f.FullName); break } }
    }
    return , $hit
}
function Heal-State([string]$id) {
    $d = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if (-not $d) { return 'gone' }
    if ([int]$d.ConfigManagerErrorCode -eq 0) { return 'ok' }
    return ('code ' + [int]$d.ConfigManagerErrorCode)
}
function Heal-WU($ids) {
    # official drivers from Microsoft Update, only the ones built for this exact device
    $dsPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching'
    $old = (Get-ItemProperty -Path $dsPath -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig
    Set-ItemProperty -Path $dsPath -Name SearchOrderConfig -Value 1 -Force -ErrorAction SilentlyContinue
    $got = 0
    try {
        $up = @($ids | ForEach-Object { "$_".ToUpper() })
        $ses = New-Object -ComObject Microsoft.Update.Session
        $res = $ses.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'")
        $want = New-Object -ComObject Microsoft.Update.UpdateColl
        for ($i = 0; $i -lt $res.Updates.Count; $i++) {
            $u = $res.Updates.Item($i); $h = "$($u.DriverHardwareID)".ToUpper()
            if ($h -and ($up -contains $h)) { Say ('  تعريف رسمي من مايكروسوفت: ' + $u.Title) 'ok'; [void]$want.Add($u) }
        }
        if ($want.Count) {
            Prog 'تنزيل التعريف الرسمي…'; $dl = $ses.CreateUpdateDownloader(); $dl.Updates = $want; [void]$dl.Download()
            Prog 'تثبيت…'; $in = $ses.CreateUpdateInstaller(); $in.Updates = $want; $r = $in.Install()
            if ($r.ResultCode -eq 2) { $got = $want.Count } else { WARN ('مايكروسوفت أبديت رجّع النتيجة ' + $r.ResultCode) }
        }
    } catch { NOTE ('ما قدرت أسأل مايكروسوفت أبديت: ' + $_.Exception.Message) }
    finally { $v = if ($null -ne $old) { $old } else { 0 }; Set-ItemProperty -Path $dsPath -Name SearchOrderConfig -Value $v -Force -ErrorAction SilentlyContinue; Prog '' }
    return $got
}
function Heal-Need($dev, $ids, [string]$state) {
    $list = New-Object System.Collections.Generic.List[object]
    try { if (Test-Path -LiteralPath $HealNeedFile) { foreach ($x in @((Get-Content -LiteralPath $HealNeedFile -Raw -Encoding UTF8 | ConvertFrom-Json))) { if ("$($x.id)" -ne "$($dev.DeviceID)") { $list.Add($x) } } } } catch { }
    $hw = "$(@($ids)[0])"
    $list.Add([pscustomobject]@{ id = "$($dev.DeviceID)"; name = "$($dev.Name)"; mode = "$(Phone-Mode "$($dev.DeviceID)")"; hw = @($ids); state = $state; at = (Get-Date).ToString('s')
                                  catalog = ('https://www.catalog.update.microsoft.com/Search.aspx?q=' + [uri]::EscapeDataString(($hw -replace '&REV_[0-9A-F]+', ''))) })
    try { [System.IO.File]::WriteAllText($HealNeedFile, (ConvertTo-Json @($list.ToArray()) -Depth 5), (New-Object System.Text.UTF8Encoding $false)) } catch { }
}
function Heal-Solved([string]$id) {
    try {
        if (-not (Test-Path -LiteralPath $HealNeedFile)) { return }
        $keep = @(@((Get-Content -LiteralPath $HealNeedFile -Raw -Encoding UTF8 | ConvertFrom-Json)) | Where-Object { "$($_.id)" -ne $id })
        [System.IO.File]::WriteAllText($HealNeedFile, (ConvertTo-Json @($keep) -Depth 5), (New-Object System.Text.UTF8Encoding $false))
    } catch { }
}

function T-DevHeal {
    # arg: InstanceId of one device, or empty = every broken device now
    Start-Report 'AUTO HEAL'
    $targets = New-Object System.Collections.Generic.List[string]
    if ("$TaskArg") { $targets.Add("$TaskArg") } else { foreach ($r in (Get-ProblemDevices)) { $targets.Add("$($r.id)") } }
    Head 'الإصلاح التلقائي — كل خطوة بتتأكد من مدير الأجهزة'
    if ($targets.Count -eq 0) { OK 'مدير الأجهزة نظيف — ما في شي يحتاج إصلاح'; Summary; Save-Report 'AUTO-HEAL.txt'; return }
    foreach ($id in $targets) {
        if (Stopping) { break }
        $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
        if (-not $dev) { NOTE ('انفصل قبل الإصلاح: ' + $id); continue }
        $code = [int]$dev.ConfigManagerErrorCode
        if ($code -eq 0) { OK ('شغّال أصلاً: ' + $dev.Name); Heal-Solved $id; continue }
        $mode = Phone-Mode $id
        Say ''; Say ('■ ' + $(if ($dev.Name) { $dev.Name } else { 'جهاز غير معروف' }) + $(if ($mode) { '   [' + $mode + ']' } else { '' }) + '   Code ' + $code) 'h'
        $ids = Heal-Ids $dev; $keys = Heal-Keys $ids
        Say ('  المعرّف: ' + "$(@($ids)[0])") 'dim'
        $fixed = $false

        # 1) the repair that matches the error code (not "install a driver" - that is steps 2 and 3)
        $kind = $(if ($DevCodes[$code]) { $DevCodes[$code][1] } else { 'reinstall' })
        # codes that are NOT a missing driver: no driver hunting, no "not found" record - say what it really is
        if ($kind -in 'none', 'reboot', 'bios') {
            if ($code -eq 47) {   # held for safe removal: a restart of the device usually brings it back
                [void](Run-Exe 'pnputil.exe' ('/restart-device "' + $id + '"') -Quiet -TimeoutSec 60); Start-Sleep -Seconds 3
                if ((Heal-State $id) -eq 'ok') { OK '  رجع شغّال (كان مجهَّز للإزالة الآمنة)'; Heal-Solved $id; continue }
            }
            WARN ('  مش مشكلة تعريف: ' + $(if ($DevCodes[$code]) { $DevCodes[$code][0] } else { 'Code ' + $code }))
            NOTE $(switch ($kind) { 'reboot' { '  الحل: إعادة تشغيل الكمبيوتر' } 'bios' { '  الحل: من إعدادات BIOS' } default { '  الحل: افصله وأعد توصيله' } })
            Heal-Solved $id; $script:Todo++; continue
        }
        if ($kind -in 'enable', 'restart', 'filters', 'reinstall') {
            Prog 'الخطوة 1: إصلاح حسب نوع العطل…'
            switch ($kind) {
                'enable'  { [void](Run-Exe 'pnputil.exe' ('/enable-device "' + $id + '"') -Quiet -TimeoutSec 60) }
                'restart' { [void](Run-Exe 'pnputil.exe' ('/restart-device "' + $id + '"') -Quiet -TimeoutSec 60) }
                'filters' { foreach ($x in (Repair-ClassFilters "$($dev.ClassGuid)")) { OK ('  فلتر يتيم انشال: ' + $x) } }
                default   { [void](Run-Exe 'pnputil.exe' ('/remove-device "' + $id + '"') -Quiet -TimeoutSec 60) }
            }
            [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
            $s = Heal-State $id
            if ($s -eq 'ok') { OK '  الخطوة 1 حلّتها'; $fixed = $true }
        }
        # 1b) a known interface type (MTP / ADB / COM) on a vendor ID: bind the trusted Windows driver to it
        if (-not $fixed) {
            $bk = Bind-Guess $dev
            if ($bk) { Say ('  الخطوة 2: ربط تعريف موثوق (' + $bk + ')…') 'dim'; if (Bind-One $id $bk) { $fixed = $true } }
        }
        if (-not $fixed -and (Heal-State $id) -eq 'gone') { NOTE '  الجوال انفصل (أو بدّل وضعه) أثناء الإصلاح — التوصيلة الجاية بتتعرّف'; $fixed = $true; $gone = $true }
        # 2) the shop's own Drivers folder - only INF files that name this device
        if (-not $fixed) {
            Prog 'الخطوة 2: تعريف من مجلد Drivers…'
            $infs = Heal-LocalInfs $keys
            if ($infs.Count) {
                foreach ($f in $infs) {
                    $r = Run-Exe 'pnputil.exe' ('/add-driver "' + $f + '" /install') -Quiet -TimeoutSec 180
                    if ($r.Code -in 0, 259, 3010) { OK ('  انضاف للنظام: ' + (Split-Path $f -Leaf)) } else { WARN ('  ويندوز رفض: ' + (Split-Path $f -Leaf) + ' (رمز ' + $r.Code + ')' + $(if ($r.Code -eq -536870353 -or (($r.Lines -join ' ') -match 'signature|توقيع')) { ' — غير موقّع' } else { '' })) }
                }
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
                $s = Heal-State $id
                if ($s -eq 'ok') { OK '  الخطوة 2 حلّتها'; $fixed = $true } elseif ($s -eq 'gone') { NOTE '  الجهاز انفصل — التعريف صار بالنظام، بيشتغل عالتوصيلة الجاية'; $fixed = $true }
            } else { Say '  ما في تعريف لهالجهاز بمجلد Drivers' 'dim' }
        }
        if (-not $fixed -and (Heal-State $id) -eq 'gone') { NOTE '  الجوال انفصل (أو بدّل وضعه) أثناء الإصلاح — التوصيلة الجاية بتتعرّف'; $fixed = $true; $gone = $true }
        # 3) Microsoft Update - the official driver for this exact hardware ID
        if (-not $fixed) {
            Prog 'الخطوة 3: التعريف الرسمي من مايكروسوفت…'
            $n = Heal-WU $ids
            if ($n -gt 0) {
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
                $s = Heal-State $id
                if ($s -in 'ok', 'gone') { OK '  الخطوة 3 حلّتها — تعريف رسمي'; $fixed = $true }
            } else { Say '  ويندوز أبديت ما عنده تعريف لهالمعرّف' 'dim' }
        }
        if (-not $fixed -and (Heal-State $id) -eq 'gone') { NOTE '  الجوال انفصل (أو بدّل وضعه) أثناء الإصلاح — التوصيلة الجاية بتتعرّف'; $fixed = $true; $gone = $true }
        # 3b) the Microsoft Update Catalog on the internet - many more drivers than Windows Update offers this PC
        if (-not $fixed) {
            Say '  الخطوة 4: مكتبة تعاريف مايكروسوفت على الإنترنت…' 'dim'
            $w = Web-FixDevice $dev $ids $keys
            if ($w -in 'ok', 'gone') { OK '  الإنترنت حلّها — تعريف رسمي موقّع'; $fixed = $true }
        }
        # 4) phones: the brand driver the tool knows how to install
        if (-not $fixed) {
            $fam = Mode-Family "$mode"
            if ($fam -in 'samsung', 'adb', 'huawei', 'apple') { Prog 'الخطوة 4: تعريف الشركة…'; $script:TaskArg = $fam; T-DriverFix; $script:TaskArg = $id; Start-Sleep -Seconds 3; if ((Heal-State $id) -in 'ok', 'gone') { $fixed = $true; OK '  تعريف الشركة حلّها' } }
        }
        $final = Heal-State $id
        if ($gone) { $gone = $false; continue }
        if ($fixed -or $final -eq 'ok') { OK ('✔ انحلّت: ' + $dev.Name); Heal-Solved $id }
        else {
            Heal-Need $dev $ids $final
            BAD ('ما لقيت تعريف لـ ' + $dev.Name + ' — لا بالمجلد ولا بويندوز أبديت ولا بمكتبة مايكروسوفت')
            NOTE ('انحفظ معرّفه بـ Logs\Driver-Needed.json — ابعت لـ Claude «دوّر على التعريف» أو حط التعريف بمجلد Drivers، والتوصيلة الجاية بتنحل لحالها')
            $script:Todo++
        }
    }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
    Summary; Save-Report 'AUTO-HEAL.txt'
}



# ==================================================================
#  v10.8  -  DRIVER FROM THE INTERNET (one button, any device)
#  Source: the Microsoft Update Catalog - the official driver library
#  where MediaTek, Qualcomm, Unisoc, Samsung, FTDI, Intel, AMD ... publish
#  signed drivers. Search by the device's own hardware ID, newest first.
#  Safety, every package:
#    - download only from Microsoft's download hosts
#    - keep only INF files that name THIS device's hardware ID
#    - the package catalog (.cat) must carry a valid digital signature
#    - install with pnputil, then confirm in Device Manager
#  Everything fetched stays in Drivers\_Web\... so the next time it works
#  offline (auto-heal step 2 finds it there).
# ==================================================================
$CatBase = 'https://www.catalog.update.microsoft.com/'
$CatHostsOk = 'download.windowsupdate.com$|download.microsoft.com$|delivery.mp.microsoft.com$'

function Web-Init { try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { } }
function Web-Get([string]$url, [string]$body = '') {
    $p = @{ Uri = $url; UseBasicParsing = $true; TimeoutSec = 60; UserAgent = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) ALYMAN'; ErrorAction = 'Stop' }
    if ($body) { $p.Method = 'Post'; $p.Body = $body; $p.ContentType = 'application/x-www-form-urlencoded' }
    return (Invoke-WebRequest @p).Content
}
# search results -> rows (guid, title, products, class, date, version, size)
function Cat-Parse([string]$html) {
    $rows = New-Object System.Collections.Generic.List[object]
    $seen = @{}
    foreach ($m in [regex]::Matches($html, 'id=[''"]([0-9a-fA-F\-]{36})_R\d+[''"]')) {
        $g = $m.Groups[1].Value; if ($seen[$g]) { continue }; $seen[$g] = 1
        $q = [regex]::Escape($g)
        $cell = { param($rx) $x = [regex]::Match($html, $rx, 'Singleline'); if ($x.Success) { ([System.Net.WebUtility]::HtmlDecode($x.Groups[1].Value) -replace '\s+', ' ').Trim() } else { '' } }
        $title = & $cell ('id=[''"]' + $q + '_link[''"][^>]*>(.*?)</a>')
        if (-not $title) { $title = & $cell ('goToDetails\("' + $q + '"\)[^>]*>(.*?)</a>') }
        if (-not $title) { $title = & $cell ('id="' + $q + '_C1_R\d+"[^>]*>(.*?)</td>') -replace '<[^>]+>', '' }
        $prod  = & $cell ('id="' + $q + '_C2_R\d+"[^>]*>(.*?)</td>')
        $cls   = & $cell ('id="' + $q + '_C3_R\d+"[^>]*>(.*?)</td>')
        $date  = & $cell ('id="' + $q + '_C4_R\d+"[^>]*>(.*?)</td>')
        $ver   = & $cell ('id="' + $q + '_C5_R\d+"[^>]*>(.*?)</td>')
        $size  = & $cell ('id="' + $q + '_size"[^>]*>(.*?)</span>')
        $d = [datetime]::MinValue; [void][datetime]::TryParse($date, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$d)
        $rows.Add([pscustomobject]@{ guid = $g; title = $title; prod = $prod; cls = $cls; date = $d; ver = $ver; size = $size })
    }
    return , $rows
}
function Cat-Search([string]$q) {
    $html = Web-Get ($CatBase + 'Search.aspx?q=' + [uri]::EscapeDataString($q))
    try { [System.IO.File]::WriteAllText((Join-Path $LogDir 'Catalog-Last.html'), "<!-- $q -->`n" + $html, (New-Object System.Text.UTF8Encoding $false)) } catch { }
    $rows = Cat-Parse $html
    # drivers for Windows 10/11 x64 first, newest first
    $ok = @($rows | Where-Object { $_.cls -match 'Driver' -and $_.prod -match 'Windows 1[01]|Windows 10 and later|Windows 11' -and $_.title -notmatch '(?i)\bARM64\b|\bx86\b' })
    if ($ok.Count -eq 0) { $ok = @($rows | Where-Object { $_.cls -match 'Driver' }) }
    # the chip/brand maker's own package first (e.g. Qualcomm for 05C6, not a modem OEM that re-uses the ID), then newest
    $vend = @{ '0E8D' = 'MediaTek'; '05C6' = 'Qualcomm'; '1782' = 'Unisoc|Spreadtrum|SPRD'; '04E8' = 'Samsung'; '18D1' = 'Google'; '0403' = 'FTDI|Future Technology'; '12D1' = 'Huawei'; '339B' = 'Honor'; '2717' = 'Xiaomi'; '22D9' = 'OPPO|OPLUS|realme'; '1A86' = 'WCH|QinHeng'; '067B' = 'Prolific'; '10C4' = 'Silicon Lab' }
    $vx = ''; if ($q -match 'VID_([0-9A-Fa-f]{4})') { $vx = "$($vend[$matches[1].ToUpper()])" }
    return , @($ok | Sort-Object @{ Expression = { if ($vx -and $_.title -match $vx) { 0 } else { 1 } } }, @{ Expression = { $_.date }; Descending = $true })
}
function Cat-Links([string]$guid) {
    $j = '[{"size":0,"languages":"","uidInfo":"' + $guid + '","updateID":"' + $guid + '"}]'
    $body = 'updateIDs=' + [uri]::EscapeDataString($j) + '&updateIDsBlockedForImport=&wsusApiPresent=&contentImport=&sku=&serverName=&ssl=&portNumber=&version='
    $html = Web-Get ($CatBase + 'DownloadDialog.aspx') $body
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($m in [regex]::Matches($html, "files\[\d+\]\.url\s*=\s*'([^']+)'")) {
        $u = $m.Groups[1].Value
        try { $h = ([uri]$u).Host.ToLower() } catch { continue }
        if ($h -match $CatHostsOk -and $u -match '(?i)\.cab$') { $out.Add($u) }
    }
    return , $out
}
# expand a .cab, keep it only if an INF names this device and its catalog is signed
function Cat-Unpack([string]$cab, [string]$dir, $keys) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    [void](Run-Exe 'expand.exe' ('-F:* "' + $cab + '" "' + $dir + '"') -Quiet -TimeoutSec 300)
    $infs = New-Object System.Collections.Generic.List[string]
    foreach ($f in @(Get-ChildItem -LiteralPath $dir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)) {
        $t = ''; try { $t = (Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop).ToUpper() } catch { continue }
        foreach ($k in $keys) { if ($t.Contains($k)) { $infs.Add($f.FullName); break } }
    }
    $sigOk = $false
    foreach ($c in @(Get-ChildItem -LiteralPath $dir -Filter *.cat -Recurse -File -ErrorAction SilentlyContinue)) {
        try { if ((Get-AuthenticodeSignature -LiteralPath $c.FullName).Status -eq 'Valid') { $sigOk = $true } } catch { }
    }
    return @{ infs = $infs; signed = $sigOk }
}
# the search terms for one device, most exact first
function Web-Queries($ids) {
    $q = New-Object System.Collections.Generic.List[string]
    foreach ($i in $ids) {
        $u = "$i".ToUpper() -replace '&REV_[0-9A-F]+', ''
        if ($u -match '^USB\\(CLASS|COMPAT_|COMPOSITE)' -or $u -match '^(USB|PCI|HID|ACPI)\\?$') { continue }
        if (-not $q.Contains($u)) { $q.Add($u) }
        if ($u -match '^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})&MI_') { if (-not $q.Contains($matches[1])) { $q.Add($matches[1]) } }
        if ($u -match '^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})') { if (-not $q.Contains($matches[1])) { $q.Add($matches[1]) } }
    }
    return , @($q | Select-Object -First 4)
}

# one device: catalog search -> download -> verify -> install -> confirm. Returns 'ok' | 'gone' | 'none' | 'fail'
function Web-FixDevice($dev, $ids, $keys) {
    Web-Init
    if (-not $script:WebMiss) { $script:WebMiss = @{} }
    $fam = "$(@($keys)[0])" -replace '&MI_[0-9A-F]{2}$', ''
    if ($script:WebMiss.ContainsKey($fam) -and ((Get-Date) - $script:WebMiss[$fam]).TotalMinutes -lt 10) { Say '  نفس الجهاز انبحث عنه قبل شوي — ما في تعريف بالمكتبة' 'dim'; return 'none' }
    $id = "$($dev.DeviceID)"
    $tag = ("$(@($keys)[0])" -replace '[^A-Za-z0-9_&]', '_' -replace '&', '_')
    $root = Join-Path $DrvDir ('_Web\' + $tag)
    $tried = 0; $found = 0
    foreach ($q in (Web-Queries $ids)) {
        if (Stopping) { return 'fail' }
        Prog ('البحث بمكتبة تعاريف مايكروسوفت: ' + $q)
        $rows = @()
        try { $rows = Cat-Search $q } catch { WARN ('  ما قدرت أوصل لمكتبة مايكروسوفت: ' + $_.Exception.Message); return 'fail' }
        if ($rows.Count -eq 0) { Say ('  ما في نتائج لـ ' + $q) 'dim'; continue }
        $found += $rows.Count
        Say ('  ' + $rows.Count + ' تعريف بالمكتبة لـ ' + $q) 'ok'
        foreach ($r in ($rows | Select-Object -First 3)) {
            if (Stopping) { return 'fail' }
            $tried++
            Say ('  ↓ ' + $r.title + '   v' + $r.ver + '   ' + $(if ($r.date -gt [datetime]::MinValue) { $r.date.ToString('yyyy-MM-dd') } else { '' }) + '   ' + $r.size) 'h'
            $links = @(); try { $links = Cat-Links $r.guid } catch { WARN ('    تعذّر جلب رابط التنزيل: ' + $_.Exception.Message); continue }
            if ($links.Count -eq 0) { Say '    ما في رابط تنزيل رسمي' 'dim'; continue }
            $dir = Join-Path $root $r.guid.Substring(0, 8)
            $installed = 0
            foreach ($u in $links) {
                $cab = Join-Path $root (Split-Path ([uri]$u).AbsolutePath -Leaf)
                try {
                    New-Item -ItemType Directory -Path $root -Force | Out-Null
                    Prog ('تنزيل ' + (Split-Path $cab -Leaf))
                    Invoke-WebRequest -Uri $u -OutFile $cab -UseBasicParsing -TimeoutSec 900 -ErrorAction Stop
                } catch { WARN ('    فشل التنزيل: ' + $_.Exception.Message); continue }
                $pk = Cat-Unpack $cab $dir $keys
                try { Remove-Item -LiteralPath $cab -Force -ErrorAction SilentlyContinue } catch { }
                if (-not $pk.signed) { WARN '    الحزمة بدون توقيع صالح — انرفضت'; try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } catch { }; continue }
                if ($pk.infs.Count -eq 0) { Say '    الحزمة ما فيها ملف بيسمّي جهازك — تجاوزتها' 'dim'; try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } catch { }; continue }
                foreach ($inf in $pk.infs) {
                    $x = Run-Exe 'pnputil.exe' ('/add-driver "' + $inf + '" /install') -Quiet -TimeoutSec 180
                    if ($x.Code -in 0, 259, 3010) { $installed++; OK ('    ✔ موقّع ومثبّت: ' + (Split-Path $inf -Leaf)) } else { WARN ('    ويندوز رفض ' + (Split-Path $inf -Leaf) + ' (رمز ' + $x.Code + ')') }
                }
            }
            if ($installed) {
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
                $s = Heal-State $id
                if ($s -eq 'ok') { return 'ok' }
                if ($s -eq 'gone') { return 'gone' }
                NOTE ('    التعريف انثبّت بس الجهاز لسا ' + $s + ' — بجرّب اللي بعده')
            }
        }
    }
    Prog ''
    if ($found -eq 0) { $script:WebMiss[$fam] = Get-Date; return 'none' } else { return 'fail' }
}

function T-DrvWeb {
    # arg: '' = every broken device now | an InstanceId | "hw:<hardware id>" (search + save only)
    Start-Report 'DRIVER FROM INTERNET'
    Head 'جلب التعريف من الإنترنت — مكتبة تعاريف مايكروسوفت الرسمية'
    $a = "$TaskArg"
    if ($a -like 'hw:*') {
        Web-Init
        $q = $a.Substring(3).Trim().ToUpper()
        try { $rows = Cat-Search $q } catch { BAD ('ما قدرت أوصل لمكتبة مايكروسوفت: ' + $_.Exception.Message); Summary; Save-Report 'DRIVER-WEB.txt'; return }
        if ($rows.Count -eq 0) { WARN ('ما في تعريف بالمكتبة لـ ' + $q) } else { foreach ($r in ($rows | Select-Object -First 10)) { Say ('   ' + $r.title + '   v' + $r.ver + '   ' + $(if ($r.date -gt [datetime]::MinValue) { $r.date.ToString('yyyy-MM-dd') } else { '' }) + '   ' + $r.size) } }
        Emit 'url' ($CatBase + 'Search.aspx?q=' + [uri]::EscapeDataString($q))
        Summary; Save-Report 'DRIVER-WEB.txt'; return
    }
    $targets = New-Object System.Collections.Generic.List[string]
    if ($a) { $targets.Add($a) } else { foreach ($r in (Get-ProblemDevices)) { $targets.Add("$($r.id)") } }
    if ($targets.Count -eq 0) { OK 'مدير الأجهزة نظيف — ما في جهاز ناقصه تعريف'; Summary; Save-Report 'DRIVER-WEB.txt'; return }
    $done = @{}
    foreach ($id in $targets) {
        if (Stopping) { break }
        $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
        if (-not $dev) { NOTE ('انفصل: ' + $id); continue }
        if ([int]$dev.ConfigManagerErrorCode -eq 0) { OK ('شغّال أصلاً: ' + $dev.Name); continue }
        $cc = [int]$dev.ConfigManagerErrorCode
        if ($DevCodes[$cc] -and $DevCodes[$cc][1] -in 'none', 'reboot', 'bios') { WARN ($dev.Name + ' — Code ' + $cc + ': ' + $DevCodes[$cc][0] + ' — مش ناقصه تعريف'); Heal-Solved "$($dev.DeviceID)"; continue }
        $ids = Heal-Ids $dev; $keys = Heal-Keys $ids
        $fam = "$(@($keys)[0])" -replace '&MI_[0-9A-F]{2}$', ''
        Say ''; Say ('■ ' + $(if ($dev.Name) { $dev.Name } else { 'جهاز غير معروف' }) + '   Code ' + [int]$dev.ConfigManagerErrorCode) 'h'
        Say ('  ' + "$(@($ids)[0])") 'dim'
        if ($done.ContainsKey($fam) -and $done[$fam] -in 'none') { Say '  نفس الجهاز (واجهة تانية) — النتيجة فوق' 'dim'; Heal-Need $dev $ids 'no web driver'; $script:Todo++; continue }
        $res = Web-FixDevice $dev $ids $keys
        $done[$fam] = $res
        switch ($res) {
            'ok'   { OK ('✔ انحلّت من الإنترنت: ' + $dev.Name); Heal-Solved $id }
            'gone' { OK ('✔ التعريف انثبّت والجهاز انفصل — بيشتغل عالتوصيلة الجاية'); Heal-Solved $id }
            'none' { BAD 'مكتبة مايكروسوفت ما فيها تعريف لهالمعرّف'; Heal-Need $dev $ids 'no web driver'; NOTE 'انحفظ بـ Driver-Needed.json — ابعت لـ Claude «دوّر على التعريف»'; $script:Todo++ }
            default { BAD 'لقيت تعاريف بس ولا وحدة ركبت على الجهاز'; Heal-Need $dev $ids 'web driver did not bind'; $script:Todo++ }
        }
    }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
    Summary; Save-Report 'DRIVER-WEB.txt'
}

# ------------------------------------------------------------------
#  ALL PHONE MODES - put the official driver for every mode into the
#  Windows driver store ahead of time, so the phone is recognised the
#  moment it enters that mode (it is gone again in seconds in BROM/EDL).
#  Each entry: mode label, the hardware ID the phone shows in that mode.
# ------------------------------------------------------------------
$ModePacks = [ordered]@{
    mtk     = @{ n = 'MediaTek';  m = @(
                 @('Preloader (ميت مود)',      'USB\VID_0E8D&PID_2000'),
                 @('BROM',                     'USB\VID_0E8D&PID_0003'),
                 @('DA (أثناء الفلاش)',         'USB\VID_0E8D&PID_2001'),
                 @('META Mode',                'USB\VID_0E8D&PID_2007'),
                 @('META / ADB مركّب',          'USB\VID_0E8D&PID_2006&MI_02'),
                 @('ELT / Modem log',          'USB\VID_0E8D&PID_200A&MI_02')) }
    qc      = @{ n = 'Qualcomm';  m = @(
                 @('EDL 9008',                 'USB\VID_05C6&PID_9008'),
                 @('Diag 9091',                'USB\VID_05C6&PID_9091'),
                 @('Diag 901D',                'USB\VID_05C6&PID_901D'),
                 @('Sahara 900E (Dump)',       'USB\VID_05C6&PID_900E')) }
    spd     = @{ n = 'Unisoc / SPD'; m = @(
                 @('Download (SPD)',           'USB\VID_1782&PID_4D00'),
                 @('Diag (SPD)',               'USB\VID_1782&PID_4D01')) }
    adb     = @{ n = 'ADB / Fastboot (كل الماركات)'; m = @(
                 @('ADB',                      'USB\VID_18D1&PID_4EE7'),
                 @('Fastboot',                 'USB\VID_18D1&PID_4EE0'),
                 @('Fastboot (Xiaomi وغيرها)',  'USB\VID_18D1&PID_D00D'),
                 @('ADB Sideload / Recovery',  'USB\VID_18D1&PID_D001')) }
    samsung = @{ n = 'Samsung';   m = @(
                 @('Download / Odin',          'USB\VID_04E8&PID_685D'),
                 @('Modem / ADB / MTP',        'USB\VID_04E8&PID_6860')) }
    honor   = @{ n = 'Huawei / Honor'; m = @(
                 @('Honor (كل الأوضاع)',        'USB\VID_339B'),
                 @('Huawei HDB / Fastboot',    'USB\VID_12D1&PID_107E'),
                 @('Huawei Fastboot',          'USB\VID_12D1&PID_1057')) }
}

# fetch the newest signed package for one hardware ID into the driver store
function Web-StoreOne([string]$q, [string]$label) {
    $tag = ($q -replace '[^A-Za-z0-9_&]', '_' -replace '&', '_')
    $root = Join-Path $DrvDir ('_Web\' + $tag)
    $keys = @($q.ToUpper())
    # already fetched before: install from the shop copy, no internet needed
    $hl = Heal-LocalInfs $keys
    $have = @($hl)   # any INF already in the shop's Drivers folder that names this ID (e.g. the one MediaTek package covers 63 modes)
    if ($have.Count) {
        $n = 0; foreach ($inf in $have) { $x = Run-Exe 'pnputil.exe' ('/add-driver "' + $inf + '" /install') -Quiet -TimeoutSec 180; if ($x.Code -in 0, 259, 3010) { $n++ } }
        if ($n) { OK ($label + ' — موجود بالمحل، انضاف للنظام'); return 'ok' }
    }
    $rows = @(); try { $rows = Cat-Search $q } catch { WARN ($label + ' — ما قدرت أوصل لمكتبة مايكروسوفت'); return 'net' }
    if ($rows.Count -eq 0) { Say ('  ' + $label + ' — ما في تعريف بالمكتبة') 'dim'; return 'none' }
    foreach ($r in ($rows | Select-Object -First 3)) {
        if (Stopping) { return 'stop' }
        $links = @(); try { $links = Cat-Links $r.guid } catch { continue }
        foreach ($u in $links) {
            $cab = Join-Path $root (Split-Path ([uri]$u).AbsolutePath -Leaf)
            $dir = Join-Path $root $r.guid.Substring(0, 8)
            try { New-Item -ItemType Directory -Path $root -Force | Out-Null; Prog ($label + ' — تنزيل ' + $r.title); Invoke-WebRequest -Uri $u -OutFile $cab -UseBasicParsing -TimeoutSec 900 -ErrorAction Stop } catch { continue }
            $pk = Cat-Unpack $cab $dir $keys
            try { Remove-Item -LiteralPath $cab -Force -ErrorAction SilentlyContinue } catch { }
            if (-not $pk.signed -or $pk.infs.Count -eq 0) { try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } catch { }; continue }
            $n = 0
            foreach ($inf in $pk.infs) { $x = Run-Exe 'pnputil.exe' ('/add-driver "' + $inf + '" /install') -Quiet -TimeoutSec 180; if ($x.Code -in 0, 259, 3010) { $n++ } }
            if ($n) { OK ($label + ' — ' + $r.title + '  v' + $r.ver + '  (موقّع)'); return 'ok' }
        }
    }
    WARN ($label + ' — لقيت بالمكتبة بس ولا حزمة نفعت'); return 'fail'
}

function T-DrvModes {
    # arg: all | mtk | qc | spd | adb | samsung | honor
    Start-Report 'PHONE MODE DRIVERS'
    Web-Init
    $quiet = ("$TaskArg" -eq 'auto')
    $fams = if ("$TaskArg" -and "$TaskArg" -notin 'all', 'auto') { @("$TaskArg") } else { @($ModePacks.Keys) }
    Head 'تعاريف كل أوضاع الجوال — من مكتبة مايكروسوفت الرسمية'
    NOTE 'كل تعريف بينحط بالنظام مسبقاً: الجوال بيتعرّف لحظة ما يدخل الوضع، حتى لو ما كان موصول الحين'
    $okN = 0; $miss = New-Object System.Collections.Generic.List[string]
    foreach ($f in $fams) {
        if (-not $ModePacks.Contains($f)) { continue }
        Say ''; Say ('[ ' + $ModePacks[$f].n + ' ]') 'h'
        foreach ($m in $ModePacks[$f].m) {
            if (Stopping) { break }
            $r = Web-StoreOne $m[1] $m[0]
            if ($r -eq 'ok') { $okN++ } elseif ($r -eq 'net') { BAD 'ما في إنترنت أو الموقع محجوب — وقفت'; Summary; Save-Report 'MODE-DRIVERS.txt'; return } else { $miss.Add($ModePacks[$f].n + ' · ' + $m[0]) }
        }
    }
    # brand tools that ship their own drivers
    if ($quiet) { Say ''; OK ('جاهزية كل الأوضاع: ' + $okN + ' تعريف بالنظام'); Summary; Save-Report 'MODE-DRIVERS.txt'; return }
    if ($fams -contains 'adb') { Say ''; [void](WG-Install 'ClockworkMod.UniversalADBDriver' 'Universal ADB Driver (احتياط لكل الماركات)') }
    if ($fams -contains 'samsung') { [void](WG-Install 'Samsung.SmartSwitch' 'Samsung Smart Switch (تعريف سامسونج الكامل)') }
    Say ''
    OK ('انضاف ' + $okN + ' تعريف وضع للنظام')
    if ($miss.Count) { NOTE ('ما لقيت بالمكتبة: ' + ($miss -join ' · ')); NOTE 'هدول بيجوا مع أداة الفلاش نفسها (SP Flash / QFIL / Research / Odin) أو ابعت لـ Claude' }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
    Summary; Save-Report 'MODE-DRIVERS.txt'
}

# ------------------------------------------------------------------
#  FORCE-BIND ("Have Disk"): attach a trusted, signed driver that already
#  exists on Windows to an interface whose hardware ID it does not list.
#  Exactly what a technician does in Device Manager -> Have Disk, but in
#  one click:  MTP -> Windows' own wpdmtp.inf · ADB -> the installed ADB
#  driver · COM/VCOM -> Windows' own usbser.inf (MTK-type preloaders of any
#  brand are plain CDC serial).
# ------------------------------------------------------------------
if (-not ('AlymanBind' -as [type])) {
    try {
        Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class AlymanBind {
    [StructLayout(LayoutKind.Sequential)] public struct DEVINFO { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct INSTPARAMS {
        public int cbSize; public int Flags; public int FlagsEx; public IntPtr hwndParent; public IntPtr InstallMsgHandler; public IntPtr InstallMsgHandlerContext;
        public IntPtr FileQueue; public UIntPtr ClassInstallReserved; public int Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DRVINFO {
        public int cbSize; public int DriverType; public UIntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
        public long DriverDate; public ulong DriverVersion; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr cls, IntPtr hwnd);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, int flags, ref DEVINFO d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref DEVINFO d, ref INSTPARAMS p);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref DEVINFO d, ref INSTPARAMS p);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref DEVINFO d, int type);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref DEVINFO d, int type, int i, ref DRVINFO di);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetSelectedDriverW(IntPtr set, ref DEVINFO d, ref DRVINFO di);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", SetLastError = true)] static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, ref DEVINFO d, ref DRVINFO di, int flags, out bool reboot);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DEVINFO d, int prop, byte[] buf, int size);
    public static string SetFriendly(string instanceId, string name) {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) return "list";
        try {
            DEVINFO d = new DEVINFO(); d.cbSize = Marshal.SizeOf(typeof(DEVINFO));
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref d)) return "open " + Marshal.GetLastWin32Error();
            byte[] b = System.Text.Encoding.Unicode.GetBytes(name + "\0");
            if (!SetupDiSetDeviceRegistryPropertyW(set, ref d, 0x0C, b, b.Length)) return "set " + Marshal.GetLastWin32Error();   // SPDRP_FRIENDLYNAME
            return "";
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
    // returns "" on success, otherwise the reason
    public static string Bind(string instanceId, string inf, string descRegex) {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) return "list " + Marshal.GetLastWin32Error();
        try {
            DEVINFO d = new DEVINFO(); d.cbSize = Marshal.SizeOf(typeof(DEVINFO));
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref d)) return "open " + Marshal.GetLastWin32Error();
            INSTPARAMS p = new INSTPARAMS(); p.cbSize = Marshal.SizeOf(typeof(INSTPARAMS));
            if (!SetupDiGetDeviceInstallParamsW(set, ref d, ref p)) return "params " + Marshal.GetLastWin32Error();
            p.DriverPath = inf; p.Flags |= 0x00010000; p.FlagsEx |= 0x00000800;   // DI_ENUMSINGLEINF, DI_FLAGSEX_ALLOWEXCLUDEDDRVS
            if (!SetupDiSetDeviceInstallParamsW(set, ref d, ref p)) return "setparams " + Marshal.GetLastWin32Error();
            if (!SetupDiBuildDriverInfoList(set, ref d, 1)) return "build " + Marshal.GetLastWin32Error();   // SPDIT_CLASSDRIVER
            var rx = new System.Text.RegularExpressions.Regex(descRegex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            DRVINFO di = new DRVINFO(); di.cbSize = Marshal.SizeOf(typeof(DRVINFO));
            bool got = false; string seen = "";
            for (int i = 0; i < 400; i++) {
                DRVINFO x = new DRVINFO(); x.cbSize = di.cbSize;
                if (!SetupDiEnumDriverInfoW(set, ref d, 1, i, ref x)) break;
                seen += x.Description + "; ";
                if (rx.IsMatch(x.Description)) { di = x; got = true; break; }
            }
            if (!got) return "no match in INF (" + seen + ")";
            if (!SetupDiSetSelectedDriverW(set, ref d, ref di)) return "select " + Marshal.GetLastWin32Error();
            bool rb;
            if (!DiInstallDevice(IntPtr.Zero, set, ref d, ref di, 0, out rb)) return "install " + Marshal.GetLastWin32Error();
            return "";
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
'@
    } catch { }
}
# which trusted driver fits which interface
function Bind-Pick([string]$kind, [string]$proto = '') {
    switch ($kind) {
        'mtp'    { $i = @(Find-MtpInf); return @{ inf = $(if ($i.Count) { $i[0] } else { '' }); rx = 'MTP' ; label = 'MTP (نقل الملفات) — تعريف ويندوز' } }
        'serial' { return @{ inf = (Join-Path $env:SystemRoot 'INF\usbser.inf'); rx = 'Serial'; label = 'منفذ COM (VCOM / Preloader / META) — تعريف ويندوز' } }
        'adb'    {
            $hit = ''
            foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'INF') -Filter 'oem*.inf' -File -ErrorAction SilentlyContinue)) {
                try { $t = Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop } catch { continue }
                if ($t -match '(?i)Composite ADB Interface' -and $t -match '(?i)Bootloader Interface' -and $t -match '(?i)AndroidUsbDeviceClass|WinUSB') { $hit = $f.FullName; break }
            }
            if ($proto -eq 'fastboot') { return @{ inf = $hit; rx = 'Bootloader Interface'; label = 'Fastboot — التعريف المثبّت' } }
            return @{ inf = $hit; rx = 'Composite ADB Interface|ADB Interface'; label = 'ADB — التعريف المثبّت' }
        }
    }
    return $null
}
# what an unknown interface most likely is, from its compatible IDs and name
function Bind-Guess($dev) {
    $all = (@($dev.HardwareID) + @($dev.CompatibleID) + @("$($dev.Name)")) -join ' '
    if ($all -match '(?i)MTP|MS_COMP_MTP|Class_06&SubClass_01') { return 'mtp' }
    if ($all -match '(?i)SubClass_42&Prot_0[13]') { return 'adb' }
    if ($all -match '(?i)Class_02|Class_0A|VCOM|Preloader|META|\bCOM\b') { return 'serial' }
    return ''
}
function Bind-One([string]$id, [string]$kind) {
    $proto = ''
    try { $dv0 = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1; if ((@($dv0.CompatibleID) + @($dv0.HardwareID)) -join ' ' -match '(?i)SubClass_42&Prot_03') { $proto = 'fastboot' } } catch { }
    $pk = Bind-Pick $kind $proto
    if (-not $pk -or -not $pk.inf -or -not (Test-Path -LiteralPath $pk.inf)) { WARN ('  ما لقيت تعريف ' + $kind + ' على الويندوز' + $(if ($kind -eq 'adb') { ' — ركّب «ADB / Fastboot» من تعاريف الأوضاع أول' } else { '' })); return $false }
    if (-not ('AlymanBind' -as [type])) { WARN '  أداة الربط ما تحمّلت على هالويندوز'; return $false }
    Prog ('ربط ' + $pk.label)
    $r = [AlymanBind]::Bind($id, $pk.inf, $pk.rx)
    Prog ''
    if ($r) { WARN ('  ويندوز رفض الربط: ' + $r); return $false }
    Start-Sleep -Seconds 2
    if ((Heal-State $id) -eq 'ok') { OK ('  ✔ انربط: ' + $pk.label); [void](Phone-Name $id); return $true }
    WARN ('  انربط بس الجهاز لسا ' + (Heal-State $id)); return $false
}
function T-DrvBind {
    # arg: "<mtp|adb|serial|auto>|<InstanceId>"
    $a = "$TaskArg"; $i = $a.IndexOf('|')
    if ($i -lt 1) { BAD 'طلب غير صالح'; return }
    $kind = $a.Substring(0, $i); $id = $a.Substring($i + 1)
    $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if (-not $dev) { WARN 'الجهاز انفصل — وصّله وارجع اضغط'; return }
    if ($kind -eq 'auto') { $kind = Bind-Guess $dev; if (-not $kind) { WARN 'ما قدرت أعرف نوع هالواجهة — اختار MTP أو ADB أو COM بإيدك'; return } }
    Head ('ربط تعريف موثوق: ' + $dev.Name + '   (' + $kind + ')')
    NOTE 'تعريف موقّع موجود على الويندوز، بينربط على الواجهة متل «Have Disk» بمدير الأجهزة'
    [void](Bind-One $id $kind)
    Emit 'devprob' (Get-ProblemDevices).ToArray()
}


# ------------------------------------------------------------------
#  PHONE NAME - every phone reports its model in its USB descriptor
#  (iProduct, e.g. "RMX3941"), in every mode and even when the screen is
#  locked. Windows hides it behind the driver's generic name ("MTP USB
#  Device", "Android", "USB Composite Device"). Put the real name back.
# ------------------------------------------------------------------
$GenericNames = '^(MTP USB Device|MTP Device|MTP|Android|Android Composite ADB Interface|Android ADB Interface|Android Bootloader Interface|ADB Interface|USB Composite Device|USB Serial Device.*|USB Mass Storage Device|Portable Device|Unknown Device.*|USB Input Device)$'
function Phone-Name([string]$id) {
    if (-not ('AlymanBind' -as [type])) { return '' }
    $bus = ''; $fr = ''
    try { $bus = "$((Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_BusReportedDeviceDesc' -ErrorAction Stop).Data)".Trim() } catch { }
    try { $fr = "$((Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_FriendlyName' -ErrorAction SilentlyContinue).Data)".Trim() } catch { }
    if (-not $fr) { try { $fr = "$((Get-PnpDevice -InstanceId $id -ErrorAction Stop).FriendlyName)".Trim() } catch { } }
    if (-not $bus -or $bus -match $GenericNames -or $bus -eq $fr) { return '' }
    if ($fr -and $fr -notmatch $GenericNames) { return '' }          # a real name is already there
    $kind = $(if ($fr -match 'MTP') { ' (نقل الملفات)' } elseif ($fr -match 'Bootloader') { ' (Fastboot)' } elseif ($fr -match 'ADB') { ' (ADB)' } elseif ($fr -match 'Serial|COM') { ' (COM)' } else { '' })
    $name = $bus + $kind
    if ([AlymanBind]::SetFriendly($id, $name) -eq '') { return $name }
    return ''
}
# every phone interface that is present now
function Phone-NameAll {
    $n = 0
    foreach ($d in @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match "^USB\\VID_($DrvPhoneVid)" -and "$($_.FriendlyName)" -match $GenericNames })) {
        if (Phone-Name "$($d.InstanceId)") { $n++ }
    }
    return $n
}

# ADB authorised + phone in "charging only": switch it to file transfer from the PC (works on a locked screen)
function T-UsbMtp {
    Head 'تشغيل نقل الملفات من الكمبيوتر (عن طريق ADB)'
    $st = Adb-State
    if ($st -notin @('ok', 'recovery')) { WARN 'ADB مش متصل أو مش مسموح — فعّل «تصحيح USB» ووافق على الكمبيوتر مرة وحدة'; return }
    $r = Adb-Run 'shell svc usb setFunctions mtp,adb' -Quiet -TimeoutSec 20
    Start-Sleep -Seconds 3
    $r2 = Adb-Run 'shell getprop sys.usb.config' -Quiet -TimeoutSec 10
    $cfg = "$(@($r2.Lines) -join ' ')".Trim()
    if ($cfg -match 'mtp') { OK ('الجوال صار بوضع نقل الملفات (' + $cfg + ')'); Start-Sleep -Seconds 2; $n = Phone-NameAll; if ($n) { OK ('اسم الجوال ظهر على ' + $n + ' واجهة') } }
    else { WARN ('الجوال رفض التبديل (' + $cfg + ') — بعض الأجهزة بتطلب فتح القفل مرة') }
}


# ------------------------------------------------------------------
#  EXPORT - a ready copy for any (freshly formatted) PC:
#    ALYMAN.cmd + the shop's driver vault + icon/guides + shop settings.
#  Never: customer logs, backups, job records, firmware.
# ------------------------------------------------------------------
function T-Export {
    Head 'تصدير نسخة جاهزة لأي كمبيوتر'
    $cmd = Join-Path $Root 'ALYMAN.cmd'
    if (-not (Test-Path -LiteralPath $cmd)) { BAD ('ما لقيت ALYMAN.cmd بـ ' + $Root); return }
    $stamp = Get-Date -Format 'yyyy-MM-dd'
    $parent = Split-Path $Root -Parent; if (-not $parent) { $parent = $Root }
    $out = Join-Path $parent ('ALYMAN-Portable_' + $stamp)
    $zip = $out + '.zip'
    try { if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force -ErrorAction Stop } } catch { }
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    Copy-Item -LiteralPath $cmd -Destination $out -Force
    Prog 'نسخ خزنة التعاريف…'
    if (Test-Path -LiteralPath $DrvDir) { Copy-Item -LiteralPath $DrvDir -Destination (Join-Path $out 'Drivers') -Recurse -Force }
    $docs = Join-Path $Root 'Docs'
    if (Test-Path -LiteralPath $docs) { New-Item -ItemType Directory -Path (Join-Path $out 'Docs') -Force | Out-Null; Get-ChildItem -LiteralPath $docs -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in '.ico', '.html', '.txt' } | Copy-Item -Destination (Join-Path $out 'Docs') -Force }
    $cfg = Join-Path $LogDir 'ALYMAN-Config.json'
    if (Test-Path -LiteralPath $cfg) { New-Item -ItemType Directory -Path (Join-Path $out 'Logs') -Force | Out-Null; Copy-Item -LiteralPath $cfg -Destination (Join-Path $out 'Logs') -Force }
    $readme = @(
        'ALYMAN TECH — نسخة جاهزة لأي كمبيوتر   (' + $stamp + ')',
        '',
        '١. انسخ هالمجلد كامل لأي قرص بالكمبيوتر الجديد (مثلاً D:\ALYMAN TOOL\).',
        '٢. دبل كليك على ALYMAN.cmd ← وافق على صلاحيات المسؤول.',
        '   بتنعمل أيقونة «Alyman tech» على سطح المكتب لحالها.',
        '٣. أول تشغيل على كمبيوتر جديد بيطلعلك «جهّز هالكمبيوتر» ← اضغطه:',
        '   تعاريف الكمبيوتر من Windows Update + تعاريف الورشة (بدون نت) + الناقص من مكتبة مايكروسوفت',
        '   + تعاريف كل أوضاع الجوال + برامج الفني + إعدادات التفليش + فحص الفيروسات.',
        '',
        'إذا الكمبيوتر ما فيه إنترنت (كرت الشبكة بلا تعريف):',
        '   وصّل جوال أندرويد بالـ USB ← الإعدادات ← نقطة الاتصال ← «ربط USB» (USB tethering).',
        '   ويندوز بيعرّفه لحاله وبيصير عندك نت، وبعدها الأداة بتجيب باقي التعاريف.',
        '',
        'ما بالنسخة (عن قصد): سجل الزبائن · النسخ الاحتياطية · الفيرموير · السجلات.'
    )
    [System.IO.File]::WriteAllLines((Join-Path $out 'ابدأ-هنا.txt'), $readme, (New-Object System.Text.UTF8Encoding $true))
    Prog 'ضغط النسخة…'
    try { if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }; Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal -ErrorAction Stop } catch { WARN ('الضغط ما زبط: ' + $_.Exception.Message + ' — المجلد جاهز وبتقدر تنسخه متل ما هو') }
    Prog ''
    $sz = [math]::Round(((Get-ChildItem -LiteralPath $out -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
    $n = @(Get-ChildItem -LiteralPath (Join-Path $out 'Drivers') -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue).Count
    OK ('النسخة جاهزة: ' + $out + '   (' + $sz + ' MB · ' + $n + ' ملف تعريف)')
    if (Test-Path -LiteralPath $zip) { OK ('ونسخة مضغوطة: ' + $zip + '   (' + [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1) + ' MB)') }
    NOTE 'انسخها على فلاشة، وعلى الكمبيوتر التاني افتح ALYMAN.cmd'
    Emit 'open' $(if (Test-Path -LiteralPath $zip) { $zip } else { $out })
}


# the "new PC" banner: remembered per computer once the setup starts (or "later")
function T-PcSeen {
    $f = Join-Path $LogDir ('PC-' + $env:COMPUTERNAME + '.seen')
    try { [System.IO.File]::WriteAllText($f, (Get-Date).ToString('s')) } catch { }
    if ("$TaskArg" -eq 'setup') { try { [System.IO.File]::WriteAllText($f + '.setup', (Get-Date).ToString('s')) } catch { }; OK ('تجهيز ' + $env:COMPUTERNAME + ' بلّش — 6 مراحل بالدور') }
    else { NOTE 'تمام — الزر موجود دايماً بالإعدادات: «تجهيز نسخة الفني (بعد الفورمات)»' }
}

# ------------------------------------------------------------ the dispatcher
$AllTasks = @{
    'full'         = { T-FullCheck };      'hardware'  = { T-Hardware };     'yellow'   = { T-Yellow }
    'usb'          = { T-Usb };            'ports'     = { T-Ports };        'security' = { T-Security }
    'disk'         = { T-Disk };           'battery'   = { T-Battery };      'net'      = { T-Net }
    'fixnow'       = { T-FixNow };         'repair'    = { T-Repair };       'wureset'  = { T-WUReset }
    'netreset'     = { T-NetReset };       'timesync'  = { T-TimeSync };     'spooler'  = { T-Spooler }
    'iconcache'    = { T-IconCache };      'flash'     = { T-Flash };        'win11'    = { T-Win11 }
    'winold'       = { T-WinOld };         'perf'      = { T-Perf };         'startup'  = { T-StartupClean }
    'install'      = { T-Install };        'upgrade'   = { T-Upgrade };      'pins'     = { T-Pins }
    'autoupd'      = { T-AutoUpd };        'drivers'   = { T-Drivers };      'drvbackup'= { T-DrvBackup }
    'drvrestore'   = { T-DrvRestore };     'drvpacks'  = { T-DrvPacks };     'cleanold' = { T-CleanOld }
    'readdev'      = { T-ReadDevice };     'fbinfo'    = { T-FbInfo };       'adb'      = { T-AdbCmd }
    'screenshot'   = { T-Screenshot };     'scrcpy'    = { T-Scrcpy };       'drvpage'  = { T-DrvOpenPage }
    'fixmtp'       = { T-FixMtp };         'watcher'   = { T-InstallWatcher };'unwatch' = { T-Unwatch }
    'fbflash'      = { T-FbFlash };
    'samfix'       = { T-SamsungFix };
    'modewatch'    = { T-ModeWatch };
    'drvhealth'    = { T-DriverHealth };
    'drvfix'       = { T-DriverFix };
    'usbdk'        = { T-UsbDk };          'backup'    = { T-Backup };       'buildexe' = { T-BuildExe }
    'setup'        = { T-Flash; $script:TaskArg='all'; T-Install; T-FixMtp }
    'doctor'       = { T-Doctor };         'devdoctor' = { T-DevDoctor };    'devfix'   = { T-DevFix }
    'filterfix'    = { T-FilterFix };      'av'        = { T-Av };           'restorepoint' = { T-RestorePoint }
    'threats'      = { T-Threats };         'threatlist' = { T-Threats };     'threatclean' = { T-Threats };   'drvclean'  = { T-DrvClean }
    'preformat'    = { T-PreFormat };      'provision' = { T-Provision };    'debloat'  = { T-Debloat }
    'winupdate'    = { T-WinUpdate };      'devheal'   = { T-DevHeal };       'drvweb'   = { T-DrvWeb }
    'drvmodes'     = { T-DrvModes };      'drvbind'   = { T-DrvBind }
    'usbmtp'       = { T-UsbMtp };        'export'    = { T-Export };        'pcseen'   = { T-PcSeen }
}
function Invoke-Task([string]$key, [string]$arg) {
    $script:TaskArg = $arg
    Emit 'busy' $true
    Write-MainLog "task: $key $arg" 'STEP'
    if ($AllTasks.ContainsKey($key)) {
        try { & $AllTasks[$key] }
        catch { BAD ('خطأ غير متوقّع: ' + $_.Exception.Message + '   [سطر ' + $_.InvocationInfo.ScriptLineNumber + ']'); Write-MainLog "error in $key : $($_.Exception.Message)" 'ERR' }
    } else { BAD ("إجراء غير معروف: " + $key) }
    Write-MainLog "done: $key" 'OK'
    Emit 'busy' $false
    Emit 'done' $key
}
}  # end $Engine

# ==================================================================
#  FAULT REFERENCE DATA  (embedded - one file, no side data files)
# ==================================================================
$FaultJson = @'
{"version":"2.0","pc":[{"cat":"الدونجلات والبوكسات","sub":"عام","title":"الدونجل غير مكتشف / Smart card missing","cause":"خدمة البطاقة الذكية متوقفة، أو تعريف قارئ البطاقة ناقص، أو الدونجل على هاب غير مغذّى.","symptoms":["Please insert dongle","Smart card not found","Missing smart card","Please use Card Manager"],"steps":["الخيار [إعادة ضبط إعدادات الفلاش] يضبط خدمتَي SCardSvr و ScDeviceEnum على تلقائي","تحقق: Device Manager ← Smart card readers ← يجب أن يظهر الدونجل","ثبّت تعريف قارئ البطاقة من موقع الأداة الرسمي","دونجل واحد لكل منفذ — ولا تركّبه على هاب بلا تغذية","حدّث برنامج الدونجل بعد أول تشغيل"],"sev":3,"tool":[],"tip":"","warn":"","refs":["GSM-Forum: UMT smart card","GsmDuniya"]},{"cat":"الدونجلات والبوكسات","sub":"عام","title":"الدونجل يُكتشف ثم يختفي أثناء العمل","cause":"إدارة طاقة USB تُطفئ المنفذ، أو الدونجل على منفذ أمامي.","symptoms":["Dongle disconnected","الأداة تتوقف وسط العملية","صوت فصل USB"],"steps":["الخيار [إعادة ضبط إعدادات الفلاش] يعطّل توفير طاقة USB","انقل الدونجل لمنفذ خلفي USB 2.0 مباشر على اللوحة","لا تضع الدونجل والجوال على نفس الهاب"],"sev":3,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]},{"cat":"الدونجلات والبوكسات","sub":"Chimera","title":"The current UsbDk driver did not originate from Chimera","cause":"تعريف UsbDk موجود لكنه ليس نسخة Chimera (تعريف يتيم بعد حذف البرنامج) فمثبّت Chimera يتخطّى تركيب نسخته.","symptoms":["رسالة UsbDk عند فتح Chimera","MTK BootROM inaccessible"],"steps":["افتح Chimera بـ Run as administrator ← Settings ← Drivers ← Install (بدون صلاحية يفشل بصمت)","إن استمرت: [إعادة ضبط UsbDk] يزيله بأمان ثم أعد التشغيل وثبّت التعاريف من Chimera","الرسالة تخصّ MTK BootROM فقط — بقية الأوضاع تعمل"],"sev":2,"tool":[],"tip":"","warn":"","refs":["ChimeraTool docs","daynix/UsbDk"]},{"cat":"الدونجلات والبوكسات","sub":"Chimera","title":"Chimera: License / Credits لا تظهر أو 0 CRD","cause":"مشكلة اتصال بالسيرفر أو وقت الجهاز خاطئ أو الحساب يحتاج تجديد.","symptoms":["0 CRD","لا تظهر الأرصدة","Login failed"],"steps":["صحّح تاريخ ووقت الجهاز أولاً","سجّل خروج ثم دخول","افحص hosts وجدار الحماية ([فحص أمني])","تحقق من الرصيد على chimeratool.com"],"sev":2,"tool":[],"tip":"","warn":"","refs":["ChimeraTool"]},{"cat":"الدونجلات والبوكسات","sub":"DFT Pro","title":"DFT Pro: الدونجل غير مقروء أو رسالة Update Dongle","cause":"برنامج الدونجل قديم أو خدمة البطاقة متوقفة.","symptoms":["Dongle not found","Please update dongle","Card error"],"steps":["شغّل DFT Pro كمسؤول","حدّث الدونجل من داخل الأداة (Dongle Update)","تأكد من خدمة SCardSvr ([إعادة ضبط إعدادات الفلاش])","جرّب منفذ USB خلفي آخر"],"sev":2,"tool":[],"tip":"","warn":"","refs":["dftpro.com"]},{"cat":"الدونجلات والبوكسات","sub":"EFT","title":"EFT Pro: Dongle not detected / Smart card reader error","cause":"قارئ البطاقة الذكية داخل الدونجل يحتاج خدمة SCardSvr وتعريف CCID.","symptoms":["EFT dongle not detected","Reader error","SCard error"],"steps":["[إعادة ضبط إعدادات الفلاش] لتشغيل خدمات البطاقة","تحقق أن الدونجل ظاهر تحت Smart card readers","حدّث برنامج EFT ثم الدونجل من داخله","استخدم منفذ خلفي"],"sev":2,"tool":[],"tip":"","warn":"","refs":["eftprodongle.com"]},{"cat":"الدونجلات والبوكسات","sub":"TR Tools","title":"TR Tools PRO: License bound to another PC / تفعيل مرفوض بعد فورمات","cause":"الترخيص مربوط بجهاز واحد، والفورمات أو تغيير عتاد يغيّر بصمة الجهاز.","symptoms":["License already activated","HWID mismatch","Activation failed"],"steps":["لا تكرّر محاولة التفعيل — قد تُحرق المحاولات","راسل الدعم الرسمي واطلب إعادة ربط HWID","بعد الموافقة فعّل مرة واحدة على الجهاز النهائي"],"sev":3,"tool":[],"tip":"","warn":"","refs":["trtools.pro"]},{"cat":"الدونجلات والبوكسات","sub":"UMT / Z3X / Infinity","title":"UMT/Z3X: Please use Card Manager / Card not activated","cause":"الكرت يحتاج تحديث عبر Card Manager الخاص بالأداة، أو التعريف العام للبطاقة الذكية غير مثبّت.","symptoms":["Please use UMT Card Manager","Card not activated","Z3X card missing"],"steps":["ثبّت Smart Card driver العام (Generic EMV / CCID)","افتح Card Manager الخاص بالأداة وحدّث الكرت","تأكد من خدمة SCardSvr","جرّب منفذ آخر بدون هاب"],"sev":2,"tool":[],"tip":"","warn":"","refs":["GSM-Forum UMT","XDAROM"]},{"cat":"نظام ويندوز","sub":"الحماية والفحص","title":"Defender يحذف أو يمنع أداة الفلاش","cause":"أدوات الفلاش تُصنّف false positive لتعاملها مع الذاكرة منخفضة المستوى. النسخ المكركة قد تكون مصابة فعلاً.","symptoms":["ملف يختفي بعد التحميل","This app has been blocked","Threat found","الأداة تفتح وتُغلق فوراً"],"steps":["أضف مجلد الأداة للاستثناءات: Windows Security ← Virus & threat protection ← Exclusions","إذا حُذف الملف: Protection history ← Allow on device ← Restore","لا تُطفئ الحماية كلياً","حمّل من المصدر الرسمي فقط"],"sev":3,"tool":[],"tip":"","warn":"","refs":["Microsoft Learn: false positives"]},{"cat":"نظام ويندوز","sub":"الحماية والفحص","title":"SmartScreen يمنع تشغيل ملف الأداة (Windows protected your PC)","cause":"الملف غير موقّع رقمياً — طبيعي لأغلب أدوات GSM.","symptoms":["Windows protected your PC","Unknown publisher","Don't run"],"steps":["اضغط More info ← Run anyway (فقط إن كان المصدر رسمياً)","زر يمين على الملف ← Properties ← Unblock ← Apply","لا تعطّل SmartScreen كلياً"],"sev":1,"tool":[],"tip":"","warn":"","refs":["Microsoft"]},{"cat":"نظام ويندوز","sub":"التعاريف والتوقيع","title":"التعريف غير موقّع / Code 52 / يُرفض على ويندوز 11","cause":"ويندوز 11 يفرض توقيع التعاريف، وبعض تعاريف الفلاش القديمة غير موقّعة.","symptoms":["Windows cannot verify the digital signature","Code 52","التعريف يُرفض بصمت"],"steps":["عطّل Memory Integrity ([تحسين ويندوز 11])","أعد التشغيل بلا فرض توقيع: [إعادة تشغيل متقدمة] ← Startup Settings ← 7","ثبّت التعريف فوراً في هذه الجلسة","للحل الدائم: عطّل Secure Boot ثم bcdedit /set testsigning on — بحذر"],"sev":3,"tool":[],"tip":"","warn":"","refs":["Microsoft Learn: Test Signing"]},{"cat":"نظام ويندوز","sub":"التعاريف والتوقيع","title":"Windows Update يستبدل تعريف الفلاش بتعريف عام","cause":"ويندوز يبحث تلقائياً عن تعاريف ويستبدل تعاريف الفلاش.","symptoms":["9008 يتحوّل لـ Unknown بعد التحديث","تعريف MTK يختفي بعد إعادة التشغيل"],"steps":["[إعادة ضبط إعدادات الفلاش] يمنع Windows Update من التعاريف","أعد تثبيت التعريف من داخل الأداة","استخدم [تحديث التعاريف تلقائياً] فقط — يفلتر تعاريف الجوالات"],"sev":3,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]},{"cat":"نظام ويندوز","sub":"التعاريف والتوقيع","title":"Code 10 / Code 43: الجهاز لا يمكن تشغيله","cause":"تعريف تالف أو تعارض بين تعريفين، أو كابل/منفذ.","symptoms":["This device cannot start (Code 10)","Code 43","USB device malfunctioned"],"steps":["احذف الجهاز من Device Manager مع Delete driver software ثم افصل ووصّل","[تشخيص USB] لتنظيف الأشباح المتعارضة","جرّب كابلاً وخلفياً آخر","ثبّت التعريف من الأداة الرسمية"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Microsoft"]},{"cat":"نظام ويندوز","sub":"USB والطاقة","title":"الجهاز ينقطع ويعود أثناء الفلاش — خطر موت الجهاز","cause":"إدارة طاقة USB تُطفئ المنفذ، أو منفذ أمامي عبر كابل داخلي طويل يهبط فولتيته.","symptoms":["USB disconnect صوت متكرر","العملية تتوقف في المنتصف","COM يختفي بعد ثوانٍ"],"steps":["[إعادة ضبط إعدادات الفلاش] يعطّل Selective Suspend ويمنع إطفاء الهابات","منفذ USB 2.0 خلفي مباشر — لا أمامي ولا هاب","كابل بيانات أصلي قصير","عطّل Fast Startup"],"sev":3,"tool":[],"tip":"","warn":"","refs":["Guiding Tech","WindowsForum"]},{"cat":"نظام ويندوز","sub":"USB والطاقة","title":"المنافذ الأمامية لا تعمل أو ضعيفة","cause":"كابل البانل غير مثبّت، سنّ معوّج، أو وحدة بانل تالفة.","symptoms":["فلاشة لا تُكتشف أمامياً","شحن فقط بلا بيانات"],"steps":["[مراقب المنافذ الحي] لتحديد هل هناك تلامس كهربائي أصلاً","أعد تثبيت كابل F_USB على اللوحة (والجهاز مطفأ)","اختبار التبديل: F_USB1 ↔ F_USB2 — إن انتقلت المشكلة فالعطل بمدخل اللوحة","للفلاش استخدم الخلفية دائماً"],"sev":2,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]},{"cat":"نظام ويندوز","sub":"USB والطاقة","title":"Fast Startup يمنع دخول EDL/Download بعد الإطفاء","cause":"Fast Startup يحفظ حالة النواة ويترك منافذ USB معلّقة.","symptoms":["الجوال لا يدخل EDL بعد إطفاء الكمبيوتر","المنفذ معلّق بعد الإقلاع"],"steps":["[إعادة ضبط إعدادات الفلاش] يعطّله","استخدم Restart بدل Shut down عند الشك"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Microsoft"]},{"cat":"نظام ويندوز","sub":"الترقية والأداء","title":"بطء شديد بعد ترقية ويندوز 11 / 24H2","cause":"الترقية تعيد تفعيل VBS و Memory Integrity و Fast Startup وتستهلك ذاكرة أكثر.","symptoms":["الجهاز ثقيل بعد الترقية","الذاكرة 85%+","VBS مفعّل"],"steps":["[تحسين ويندوز 11] ثم إعادة تشغيل","[إعادة ضبط إعدادات الفلاش]","احكم على السرعة بعد 48 ساعة","الحل الجذري لـ 8 غيغا: سطيحة رام ثانية"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Tom's Hardware VBS"]},{"cat":"نظام ويندوز","sub":"الترقية والأداء","title":"الذاكرة ممتلئة وتقطيع عند فتح أداة + متصفح","cause":"رام قليلة و/أو سطيحة واحدة (single channel).","symptoms":["استهلاك رام 85%+","تبديل على القرص","تجمّد قصير"],"steps":["[تحسين الأداء] للتنظيف والتوصيات","أغلق المتصفح أثناء الفلاش","أضف سطيحة رام ثانية مطابقة"],"sev":2,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]},{"cat":"نظام ويندوز","sub":"الترقية والأداء","title":"أداة قديمة ضبابية أو مقصوصة على شاشة عالية الدقة","cause":"الأداة لا تدعم DPI scaling.","symptoms":["نص ضبابي","أزرار مقصوصة","الواجهة أكبر من الشاشة"],"steps":["زر يمين على ملف الأداة ← Properties ← Compatibility ← Change high DPI settings","فعّل Override high DPI scaling ← System","أو Compatibility mode: Windows 8"],"sev":1,"tool":[],"tip":"","warn":"","refs":["WiseChecker"]},{"cat":"نظام ويندوز","sub":"مكتبات التشغيل","title":"MSVCP140.dll / VCRUNTIME140.dll مفقود","cause":"مكتبات Visual C++ ناقصة — الأدوات 32-بت تحتاج x86 حتى على 64-بت.","symptoms":["MSVCP140.dll was not found","VCRUNTIME140.dll is missing"],"steps":["[تجهيز كامل] أو [إعادة ضبط إعدادات الفلاش] يثبّت كل الحزم 2005–2022 x86+x64","أعد فتح الأداة"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Beebom"]},{"cat":"نظام ويندوز","sub":"مكتبات التشغيل","title":"الأداة تطلب .NET Framework 3.5 أو 4.x","cause":"أدوات قديمة (SPD/بعض الفلاشرات) تعمل على 3.5 فقط.","symptoms":[".NET Framework 3.5 required","Application requires .NET"],"steps":["[إعادة ضبط إعدادات الفلاش] يفعّل .NET 3.5","أو Windows Features ← .NET Framework 3.5 ← OK (يحتاج إنترنت)"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Microsoft"]},{"cat":"نظام ويندوز","sub":"الشبكة والترخيص","title":"الأداة لا تتصل بالسيرفر / License error (والنت شغّال)","cause":"وقت الجهاز خاطئ (TLS يفشل)، أو hosts معدّل، أو جدار الحماية/المضاد يحجب.","symptoms":["Connection to server failed","No internet connection","License check error"],"steps":["صحّح التاريخ والوقت أولاً — أشهر سبب","[فحص أمني] يعرض hosts — احذف أي سطر يوجّه سيرفر الأداة","اسمح للأداة في جدار الحماية","جرّب شبكة أخرى (بيانات الجوال)","حدّث لآخر نسخة رسمية"],"sev":2,"tool":[],"tip":"","warn":"","refs":["mobikin","code-gsm"]},{"cat":"نظام ويندوز","sub":"الشبكة والترخيص","title":"تنزيل الفيرموير بطيء أو ينقطع","cause":"تعريف الشبكة قديم، أو DNS بطيء، أو مدير تحميل غائب.","symptoms":["التنزيل يتوقف","سرعة منخفضة داخل الأداة"],"steps":["حدّث تعريف Realtek LAN من صفحة اللوحة","استخدم DNS سريع (1.1.1.1 / 8.8.8.8)","استخدم Free Download Manager للملفات الكبيرة (يدعم الاستئناف)"],"sev":1,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]},{"cat":"نظام ويندوز","sub":"ملفات النظام","title":"ويندوز يعطي أخطاء عشوائية / ملفات نظام تالفة","cause":"تلف في مخزن المكوّنات أو ملفات النظام.","symptoms":["أخطاء غريبة","Explorer يتوقف","تحديثات تفشل"],"steps":["[إصلاح ملفات ويندوز] — DISM ثم SFC ثم فحص القرص","أعد التشغيل إن أصلح شيئاً","افحص صحة الأقراص في التقرير"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Microsoft Learn: SFC/DISM"]}],"phone":[{"cat":"الجوال","sub":"MediaTek","title":"الآيمي = 0 بعد فلاش (MTK)","cause":"مسح nvram/nvdata أثناء الفلاش","sev":3,"tool":["DFT Pro","TR Tools"],"symptoms":["IMEI 0 بعد التفليش","لا شبكة"],"steps":["إرجاع نسخة nvram المحفوظة (الأنظف)","إذا ما في نسخة: Write/Repair IMEI من الملصق","ريستارت و *#06#"],"tip":"temp root يكتب NV بدون فك بوتلودر ولا مسح بيانات.","warn":"","refs":["أرشيف اليمان: moon"]},{"cat":"الجوال","sub":"MediaTek","title":"إصلاح آيمي — Dimensity حديث (Patch Cert)","cause":"secure boot يمنع الكتابة العادية","sev":3,"tool":["DFT Pro"],"symptoms":["IMEI لا يُكتب على دايمنسيتي حديث"],"steps":["حدّث DFT لـ v7.0.9+ (فيه Patch Cert 2026)","تعريف MediaTek VCOM","وصّل Meta/BROM — USB2.0 خلفي","باكب nvram/protect","Repair IMEI + Patch Cert ← من الملصق"],"tip":"AT+EGMR/SN Write ما بتشتغل على دايمنسيتي حديث.","warn":"تأكد الفيرموير مطابق للموديل تماماً.","refs":["أرشيف اليمان: goya"]},{"cat":"الجوال","sub":"Qualcomm","title":"ترجيع الآيمي الأصلي (Qualcomm)","cause":"فقدان الآيمي من NV/QCN","sev":3,"tool":["DFT Pro","Chimera"],"symptoms":["IMEI مفقود على كوالكوم"],"steps":["فعّل Diag: كود HyperOS *#*#73694364#*#* أو عبر الأداة/ADB","تأكد ظهور Qualcomm HS-USB DIAG","باكب QCN","DFT ← Qualcomm ← Repair Original IMEI (Locked Bootloader/Without Credit) ← من الملصق","*#06#"],"tip":"مو لازم فك بوتلودر — DFT عنده طريقة للمقفول وبدون كريدت.","warn":"لازم تعريف Qualcomm Diag.","refs":["أرشيف اليمان: ishtar"]},{"cat":"الجوال","sub":"الشبكة","title":"Baseband unknown / لا شبكة","cause":"تلف مودم/nvram أو فيرموير مو مطابق","sev":2,"tool":["DFT Pro","TR Tools","Chimera"],"symptoms":["Baseband unknown","لا شبكة نهائياً"],"steps":["إرجاع نسخة nvram/QCN","إذا ما زبط: فلاش الفيرموير الكامل المطابق تماماً ثم إصلاح الآيمي"],"tip":"","warn":"أشهر سبب: فيرموير قريب مو نفس كود الموديل.","refs":[]},{"cat":"الجوال","sub":"IMEI","title":"سيم وحدة بعد Dual","cause":"IMEI2 صار 0","sev":2,"tool":["DFT Pro","TR Tools"],"symptoms":["الخط الثاني لا يعمل"],"steps":["كتابة IMEI2 من الباركود الثاني","أو إرجاع النسخة"],"tip":"","warn":"","refs":[]},{"cat":"الجوال","sub":"الإقلاع","title":"Dead Boot / لا يقلع","cause":"تلف الإقلاع بعد فلاش خاطئ","sev":3,"tool":["DFT Pro","Chimera","TR Tools"],"symptoms":["شاشة سوداء","لا يقلع نهائياً"],"steps":["MTK: BROM (test point) وفلاش preloader+كامل","Qualcomm: EDL 9008 (test point) + firehose مطابق"],"tip":"","warn":"منفذ USB2.0 خلفي وكابل أصلي قصير.","refs":[]},{"cat":"الجوال","sub":"البوتلودر","title":"فك البوتلودر — شاومي HyperOS","cause":"مطلوب للفلاش بطرق الفاستبوت","sev":2,"tool":["Mi Unlock (رسمي)"],"symptoms":["مطلوب فك البوتلودر"],"steps":["حساب Mi مربوط بالجهاز وعمر كافٍ","سيم+بيانات موبايل شغالة","OEM unlocking + USB debugging","Mi Unlock ← انتظر الحصة"],"tip":"","warn":"يمسح البيانات · المفكوك ما يوصله تحديث HyperOS · لا أتمتة.","refs":[]},{"cat":"الجوال","sub":"الروم","title":"تحويل صيني ← عالمي + ARB","cause":"فلاش روم عالمية على جهاز صيني","sev":3,"tool":["Mi Flash","fastboot"],"symptoms":["جهاز صيني يحتاج روم عالمية"],"steps":["افحص: fastboot getvar anti","فاضي/NIL=آمن · رقم=ARB فعّال","قارن CURRENT_ANTI_VER بالروم","افلش ARB يساوي أو أعلى فقط"],"tip":"","warn":"ARB أقل = هارد بريك (EDL فقط) · لا TWRP للروم الرسمية.","refs":[]},{"cat":"الجوال","sub":"IMEI","title":"لا شبكة بعد تبديل بورد","cause":"nvram/مودم البورد الجديد مو متطابق أو عطل مقاومة","sev":2,"tool":["DFT Pro","TR Tools"],"symptoms":["لا شبكة بعد تبديل بورد","خط أول ميّت"],"steps":["إرجاع نسخة الجهاز الأصلية إن وُجدت","إعادة بناء الآيمي الأصلي من الملصق","إذا الخط الأول ميّت: فتّش مقاومة مسار الآيمي وبدّلها"],"tip":"درس أرشيف (garnet): IMEI1 كان عطل مقاومة مو سوفتوير.","warn":"","refs":["أرشيف اليمان: garnet"]},{"cat":"الجوال","sub":"التعاريف","title":"جهاز MTP علامة صفراء (Code 19)","cause":"تعريف/فلتر MTP تالف بالريجستري — مو تعريف ناقص","sev":2,"tool":["Windows","Samsung USB Driver"],"symptoms":["علامة صفراء على SAMSUNG_Android/MTP","Code 19"],"steps":["الجوال ← «إصلاح MTP والحارس» (إلغاء+إعادة فحص+خدمات تلقائياً)","ثبّت Samsung USB Driver الرسمي (الحل الدائم) أو Smart Switch","تأكد من Media Feature Pack (Optional Features)","آخر حل: فلاتر USB class {36FC9E60...} — احذف الغريب فقط بعد باكب"],"tip":"","warn":"لا تحذف UsbDk من الفلاتر — Chimera بيحتاجه.","refs":[]},{"cat":"الجوال","sub":"التعاريف","title":"إشارة صفراء HDB Interface (هواوي)","cause":"تعريف HDB ناقص أو غير مصرّح","sev":2,"tool":["HiSuite (رسمي)"],"symptoms":["إشارة صفراء HDB Interface"],"steps":["ثبّت HiSuite الرسمي (يثبّت HDB)","على الجهاز: فعّل HDB وامنح التصريح","إذا ضلّت صفراء: Update driver ← مجلد HiSuite"],"tip":"HDB = ADB عند هواوي — بدونه ولا أداة بتشوف الجهاز.","warn":"","refs":[]},{"cat":"الجوال","sub":"ملاحظة","title":"FRP / تخطي حساب — ملاحظة","cause":"قفل مكافحة سرقة (جوجل/هواوي/سامسونج)","sev":1,"tool":["أداتك المرخّصة"],"symptoms":["مطلوب تخطي حساب بعد ريسيت"],"steps":["تأكّد من ملكية الزبون أولاً (فاتورة/هوية) — يحميك قانونياً","نفّذ من أداتك المرخّصة (EFT/DFT/Chimera) بعد إثبات الملكية"],"tip":"","warn":"الأداة ما بتأتمت التخطي — بيضل بإيدك أنت + إثبات الملكية.","refs":[]},{"cat":"المعالجات","sub":"MediaTek","title":"لا يدخل BROM / Preloader غير مكتشف","cause":"نافذة BROM قصيرة (~0.3 ث)، أو منفذ USB 3.0، أو تعارض تعاريف.","symptoms":["Handshake failed after retries","No device detected","المنفذ يظهر ثانية ويختفي"],"steps":["الجهاز مطفأ، أمسك Vol Up+Vol Down ثم وصّل الكابل","منفذ USB 2.0 خلفي حصراً","ثبّت MediaTek USB VCOM + Preloader driver","أجهزة V6 الحديثة: وصّل بدون أزرار أو adb reboot edl","إن استمر: test point"],"sev":3,"tool":[],"tip":"","warn":"","refs":["mtkclient","XDA MTK"]},{"cat":"المعالجات","sub":"MediaTek","title":"تعارض UsbDk/libusb بين mtkclient والأدوات التجارية","cause":"mtkclient يحتاج UsbDk/libusb والأدوات التجارية تحتاج VCOM — تنازع على نفس الجهاز.","symptoms":["mtkclient backend error","libusb-1.0.dll not found","الأداة التجارية تعمل وmtkclient لا"],"steps":["أداة واحدة على المنفذ في كل مرة","لـ mtkclient: UsbDk الرسمي أو libusb عبر Zadig (WinUSB)","للتجارية: VCOM","افصل ووصّل بعد التبديل"],"sev":2,"tool":[],"tip":"","warn":"","refs":["mtkclient README"]},{"cat":"المعالجات","sub":"MediaTek","title":"SP Flash Tool: S_BROM_CMD_STARTCMD_FAIL (2005 / 0xC0060001)","cause":"الجهاز اشتغل قبل بدء الفلاش أو VCOM ناقص أو الأزرار مضغوطة.","symptoms":["يتوقف عند 0%","STARTCMD_FAIL"],"steps":["الجهاز مطفأ ببطارية مشحونة — بلا أزرار","VCOM مثبّت + الأداة كمسؤول","منفذ/كابل آخر","قد تحتاج DA مخصص"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Hovatek"]},{"cat":"المعالجات","sub":"MediaTek","title":"SP Flash Tool: S_FT_DA_NO_RESPONSE (4001 / 0xFA1)","cause":"انقطاع بعد تحميل DA — منفذ أو كابل أو تعريف.","symptoms":["DA_NO_RESPONSE"],"steps":["منفذ خلفي 2.0","كمسؤول","التعريف الصحيح للمعمارية","كابل آخر"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Hovatek"]},{"cat":"المعالجات","sub":"MediaTek","title":"SP Flash Tool: AUTH_FILE_NEEDED / SLA / DAA (5000 / 6004)","cause":"الجهاز محمي Secure Boot ويحتاج Auth أو DA مخصص.","symptoms":["STATUS_SEC_AUTH_FILE_NEEDED","SLA_FAIL"],"steps":["ملف Auth الخاص بالموديل مع DA المطابق","جرّب MTK_AllInOne_DA.bin","Tecno/Infinix/Itel: أداة Software Download","فيرموير رسمي موقّع"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Hovatek"]},{"cat":"المعالجات","sub":"MediaTek","title":"SP Flash Tool: Scatter file invalid / Initialize scatter failed","cause":"مسار فيه أحرف غير إنكليزية، أو الملف معدّل.","symptoms":["STATUS_SCATTER_FILE_INVALID","5011","Initialize scatter failed"],"steps":["انقل الفيرموير لمجلد إنكليزي قصير على سطح المكتب","لا تعيد تسمية الـ scatter","تحقق بـ Notepad++ أن أول سطر General Setting"],"sev":1,"tool":[],"tip":"","warn":"","refs":["Hovatek"]},{"cat":"المعالجات","sub":"MediaTek","title":"SP Flash Tool: S_CHKSUM_ERROR (1041 / 0x411)","cause":"ملف checksum لا يطابق.","symptoms":["CHKSUM_ERROR"],"steps":["احذف ملفات checksum من مجلد الفيرموير","Options ← أزل Da DL all with checksum"],"sev":1,"tool":[],"tip":"","warn":"","refs":["Hovatek"]},{"cat":"المعالجات","sub":"MediaTek","title":"SP Flash Tool: S_STORAGE_NOT_MATCH / CHIP_TYPE_NOT_MATCH","cause":"الفيرموير لموديل/نسخة أخرى.","symptoms":["3182","3183","STORAGE_NOT_MATCH"],"steps":["روم للموديل والإصدار نفسه بالضبط","لا تضع علامة على ملفات بلا مسار","جرّب نسخة أعلى من الأداة"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Hovatek"]},{"cat":"المعالجات","sub":"Qualcomm","title":"9008 غير مكتشف / يظهر QHSUSB_BULK بعلامة صفراء","cause":"تعريف EDL ناقص أو الفرض الأمني يمنعه على ويندوز 11.","symptoms":["QHSUSB_BULK","QUSB_BULK","Unknown device"],"steps":["ثبّت Qualcomm HS-USB QDLoader 9008 من Drivers داخل أداتك","ويندوز 11: [تحسين ويندوز 11] ثم [إعادة تشغيل متقدمة] ← 7","يجب أن يظهر تحت Ports","منفذ خلفي 2.0"],"sev":3,"tool":[],"tip":"","warn":"","refs":["Droidwin"]},{"cat":"المعالجات","sub":"Qualcomm","title":"9008 يُكتشف لكن Sahara/Firehose fail","cause":"Loader/Programmer غير مطابق للجهاز أو المنفذ ينقطع.","symptoms":["Sahara fail","Firehose error","Auth fail"],"steps":["استخدم loader الصحيح للموديل (يُقدَّم من الأداة)","افصل ووصّل وأعد دخول EDL","منفذ خلفي 2.0 وكابل قصير","[إعادة ضبط إعدادات الفلاش] لمنع انقطاع الطاقة"],"sev":2,"tool":[],"tip":"","warn":"","refs":["XDA"]},{"cat":"المعالجات","sub":"Qualcomm","title":"منفذ COM مشغول / Access denied / رقم COM كبير","cause":"برنامج آخر يمسك المنفذ، أو رقم COM أعلى مما تدعمه الأداة.","symptoms":["Failed to open COM","Port busy","Access is denied"],"steps":["أغلق أي أداة أخرى","Device Manager ← Ports ← Advanced ← COM Port Number ← رقم منخفض (COM3–9)","[تشخيص USB] لتنظيف المنافذ الشبح"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Microsoft Learn"]},{"cat":"المعالجات","sub":"Unisoc / SPD","title":"SPD: جهاز غير مكتشف في Research Download / SCI USB2Serial","cause":"تعريف SPD ناقص أو الأداة تحتاج .NET 3.5.","symptoms":["SCI USB2Serial بعلامة صفراء","Research Download لا يرى الجهاز"],"steps":["ثبّت SPD Driver (SCI USB2Serial + Diag)","[إعادة ضبط إعدادات الفلاش] لتفعيل .NET 3.5","أمسك Vol Down ثم وصّل"],"sev":2,"tool":[],"tip":"","warn":"","refs":["XDA SPD"]},{"cat":"المعالجات","sub":"Samsung","title":"Odin لا يكتشف وضع Download / ID:COM فارغ","cause":"تعريف Samsung USB ناقص أو كابل/منفذ أو Odin بلا صلاحية.","symptoms":["ID:COM فارغ","لا يظهر الجهاز في Odin"],"steps":["Samsung USB Driver الرسمي (developer.samsung.com)","Odin كمسؤول","منفذ خلفي 2.0 وكابل أصلي","Download mode: Vol Down + Bixby/Power ثم Vol Up"],"sev":2,"tool":[],"tip":"","warn":"","refs":["XDA Odin"]},{"cat":"المعالجات","sub":"Samsung","title":"Odin: FAIL! (Auth) / SW REV CHECK FAIL","cause":"الفيرموير أقدم من حماية الجهاز (Binary) أو غير موقّع.","symptoms":["FAIL! (Auth)","SW REV CHECK FAIL","Binary is not signed"],"steps":["استخدم فيرموير بنفس رقم Binary أو أعلى (U/S رقم)","استخدم CSC الصحيح للمنطقة","أعد الدخول لوضع Download"],"sev":2,"tool":[],"tip":"","warn":"","refs":["XDA"]},{"cat":"أندرويد","sub":"ADB","title":"adb devices يظهر unauthorized أو offline","cause":"مفتاح RSA غير مقبول على الجوال أو USB debugging غير مفعّل.","symptoms":["unauthorized","offline","device not found"],"steps":["فعّل USB debugging من خيارات المطوّر","افصل ووصّل — اضغط Always allow على الجوال","adb kill-server ثم adb start-server ([أدوات سريعة])","إن بقي: Revoke USB debugging authorizations"],"sev":1,"tool":[],"tip":"","warn":"","refs":["Droidwin"]},{"cat":"أندرويد","sub":"ADB","title":"adb لا يرى الجهاز أصلاً (لا يظهر في القائمة)","cause":"تعريف ADB ناقص أو وضع USB على Charging only.","symptoms":["List of devices attached فارغة"],"steps":["على الجوال: وضع File Transfer / MTP","Device Manager ← الجهاز ← Update driver ← Android ADB Interface","ثبّت Google USB Driver","[إصلاح MTP] للتعريف العام"],"sev":2,"tool":[],"tip":"","warn":"","refs":["getandora"]},{"cat":"أندرويد","sub":"Fastboot","title":"fastboot عالق على < waiting for device >","cause":"fastboot يحتاج Android Bootloader Interface — تعريف مختلف عن ADB.","symptoms":["waiting for device","ADB يعمل لكن fastboot لا"],"steps":["Device Manager ← الجهاز الأصفر ← Update ← Let me pick ← Android Bootloader Interface","ثبّت Google USB Driver","CMD كمسؤول","منفذ خلفي 2.0","ويندوز 11: قد يلزم تعطيل فرض التوقيع"],"sev":2,"tool":[],"tip":"","warn":"","refs":["Droidwin","Beebom"]},{"cat":"أندرويد","sub":"Fastboot","title":"Xiaomi: fastboot يخرج فوراً أو Press any key to shutdown","cause":"الجهاز يطفئ وضع fastboot عند غياب أمر خلال ثوانٍ، أو تعريف خاطئ.","symptoms":["الجوال يطفئ نفسه في fastboot","Press any key to shutdown"],"steps":["ثبّت Xiaomi USB driver / MiFlash","وصّل أولاً ثم ادخل fastboot","استخدم منفذ خلفي 2.0 وكابل أصلي"],"sev":1,"tool":[],"tip":"","warn":"","refs":["xiaomi.eu"]},{"cat":"أندرويد","sub":"MTP","title":"علامة صفراء على MTP عند توصيل أي جوال","cause":"كل جوال يأتي بـ Hardware ID مختلف والتعريف لا ينتقل تلقائياً.","symptoms":["MTP بعلامة صفراء","الجوال لا يظهر كوسيط تخزين"],"steps":["[إصلاح MTP] يفرض التعريف ويثبّت الحارس الدائم","بعدها كل جوال يُتعرَّف تلقائياً","تأكد من وضع File Transfer على الجوال"],"sev":2,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]},{"cat":"أندرويد","sub":"MTP","title":"الجوال يظهر ثم يختفي من This PC","cause":"حارس MTP غير مركّب أو الجوال بوضع شحن فقط.","symptoms":["يظهر ويختفي","لا تفتح مجلداته"],"steps":["[إصلاح MTP] وتأكد أن الحارس يعمل (لوحة التحكم)","غيّر وضع USB على الجوال إلى File Transfer","كابل بيانات (بعض كابلات الشحن بلا خطوط بيانات)"],"sev":1,"tool":[],"tip":"","warn":"","refs":["تجربة المحل"]}],"devices":[{"n":"Xiaomi 13 Ultra","code":"ishtar","chip":"Snapdragon 8 Gen 2","plat":"qc","tools":["DFT Pro","Chimera"]},{"n":"Redmi Note 13 Pro 5G","code":"garnet","chip":"Snapdragon 7s Gen 2","plat":"qc","tools":["DFT Pro","Chimera"]},{"n":"Redmi Note 13 4G","code":"sapphire","chip":"Snapdragon 685","plat":"qc","tools":["DFT Pro","Chimera"]},{"n":"Redmi 13 4G","code":"moon","chip":"Helio G91 Ultra","plat":"mtk","tools":["DFT Pro","TR Tools"]},{"n":"Xiaomi 15T","code":"goya","chip":"Dimensity 8400 Ultra","plat":"mtk","tools":["DFT Pro","TR Tools"]},{"n":"Huawei Mate 40 Pro 5G","code":"NOH-AN00","chip":"Kirin 9000","plat":"kirin","tools":["EFT Pro"]}],"drivers":[{"brand":"MediaTek","t":"MediaTek VCOM · CDC · Preloader","u":"https://www.hovatek.com/forum/thread-16640.html"},{"brand":"Qualcomm","t":"Qualcomm QDLoader 9008","u":"https://www.hovatek.com/forum/thread-16965.html"},{"brand":"Unisoc/SPD","t":"Unisoc SPD · SPRD · SCI","u":"https://www.hovatek.com/forum/thread-16832.html"},{"brand":"Samsung","t":"Samsung Android USB (رسمي)","u":"https://developer.samsung.com/android-usb-driver"},{"brand":"Google","t":"Google USB Driver (رسمي)","u":"https://developer.android.com/studio/run/win-usb"},{"brand":"Huawei","t":"HiSuite / HDB (رسمي)","u":"https://consumer.huawei.com/en/support/hisuite/"},{"brand":"Xiaomi","t":"Mi USB / حسب الشيبست","u":"https://www.hovatek.com/forum/thread-16640.html"}]}
'@
$Fault = $FaultJson | ConvertFrom-Json

# ==================================================================
#  THE WINDOW  (HTML + CSS + JS, served only to 127.0.0.1)
# ==================================================================
$UiHtml = @'
<!doctype html>
<html lang="ar" dir="rtl" translate="no" data-theme="civic">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="google" content="notranslate">
<meta name="color-scheme" content="dark light">
<title>ALYMAN TECH</title>
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Crect width='64' height='64' rx='15' fill='%232fd0bf'/%3E%3Cpath d='M12 34h10l5-14 9 26 6-18 3 6h7' fill='none' stroke='%2303211d' stroke-width='5' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E">
<style>
:root{
  --bg:#0a0f13; --panel:#0f171d; --card:#141e26; --card2:#1a2630; --hover:#1f2d39; --line:#22323e; --line2:#2d404e;
  --text:#eaf0f4; --muted:#9aabb7; --dim:#687a87;
  --accent:#2fd0bf; --accent2:#58e0d2; --accent-ink:#03211d; --accent-soft:rgba(47,208,191,.13); --accent-line:rgba(47,208,191,.38);
  --ok:#4fca8f; --ok-soft:rgba(79,202,143,.14); --warn:#eaae52; --warn-soft:rgba(234,174,82,.14);
  --bad:#f0707f; --bad-soft:rgba(240,112,127,.14); --info:#6fb0ff; --info-soft:rgba(111,176,255,.14);
  --shadow:0 18px 50px rgba(0,0,0,.45); --r:14px; --r2:10px;
  --font:"Segoe UI Variable Text","Segoe UI",Tahoma,"Noto Sans Arabic","DejaVu Sans",sans-serif;
  --mono:"Cascadia Mono","Cascadia Code",Consolas,"DejaVu Sans Mono",monospace;
}
:root[data-theme="light"]{
  --bg:#eef2f5; --panel:#ffffff; --card:#ffffff; --card2:#f2f6f8; --hover:#e8eff3; --line:#d9e2e8; --line2:#c5d2da;
  --text:#0f1f29; --muted:#4d606d; --dim:#8696a2;
  --accent:#0b9485; --accent2:#0b9485; --accent-ink:#ffffff; --accent-soft:rgba(11,148,133,.10); --accent-line:rgba(11,148,133,.35);
  --ok:#17935a; --ok-soft:rgba(23,147,90,.11); --warn:#b97810; --warn-soft:rgba(185,120,16,.12);
  --bad:#d23f52; --bad-soft:rgba(210,63,82,.10); --info:#2f74d0; --info-soft:rgba(47,116,208,.10);
  --shadow:0 18px 50px rgba(20,40,60,.18);
}
:root[data-theme="ocean"]{
  --bg:#07111f; --panel:#0b1828; --card:#0f2034; --card2:#142840; --hover:#1a3150; --line:#1d3350; --line2:#284566;
  --text:#e8f1fb; --muted:#93a9c2; --dim:#64809e;
  --accent:#4ba3ff; --accent2:#7cbcff; --accent-ink:#04182e; --accent-soft:rgba(75,163,255,.14); --accent-line:rgba(75,163,255,.4);
}
:root[data-theme="amber"]{
  --bg:#110d08; --panel:#18120b; --card:#20180f; --card2:#2a1f13; --hover:#332617; --line:#3a2b19; --line2:#4d3920;
  --text:#f7eee2; --muted:#c1ad93; --dim:#8e7a62;
  --accent:#f2a33a; --accent2:#ffbe63; --accent-ink:#2a1700; --accent-soft:rgba(242,163,58,.14); --accent-line:rgba(242,163,58,.4);
}
:root[data-theme="violet"]{
  --bg:#0e0b16; --panel:#15101f; --card:#1b1528; --card2:#231b34; --hover:#2b2140; --line:#2f2545; --line2:#3e3159;
  --text:#f0ebfa; --muted:#ada3c4; --dim:#7d7395;
  --accent:#a77bff; --accent2:#c3a3ff; --accent-ink:#1a0b38; --accent-soft:rgba(167,123,255,.15); --accent-line:rgba(167,123,255,.42);
}
:root[data-theme="sand"]{
  --bg:#f5f0e8; --panel:#fffdf9; --card:#fffdf9; --card2:#f3ece1; --hover:#ece3d5; --line:#e2d7c6; --line2:#d3c4ae;
  --text:#2b2116; --muted:#6b5b48; --dim:#9a8a75;
  --accent:#b5651d; --accent2:#a35a17; --accent-ink:#ffffff; --accent-soft:rgba(181,101,29,.10); --accent-line:rgba(181,101,29,.35);
  --ok:#2e8b57; --ok-soft:rgba(46,139,87,.11); --warn:#b97810; --warn-soft:rgba(185,120,16,.12);
  --bad:#c0392b; --bad-soft:rgba(192,57,43,.10); --info:#2f74d0; --info-soft:rgba(47,116,208,.10);
  --shadow:0 18px 50px rgba(60,40,20,.16);
}
:root[data-theme="sand"] input[type=date].in{color-scheme:light}
/* ===== v10.11 — «حضاري»: هادئ، مسطّح، واضح. شريط جانبي كحلي + محتوى فاتح ===== */
:root[data-theme="civic"]{
  --bg:#f3f5f8; --panel:#ffffff; --card:#ffffff; --card2:#f2f5f8; --hover:#e9eef3; --line:#e2e7ed; --line2:#ccd6df;
  --text:#132231; --muted:#4f6070; --dim:#8796a4;
  --accent:#0c8378; --accent2:#0a7066; --accent-ink:#ffffff; --accent-soft:rgba(12,131,120,.09); --accent-line:rgba(12,131,120,.32);
  --ok:#17834f; --ok-soft:rgba(23,131,79,.10); --warn:#a96a06; --warn-soft:rgba(169,106,6,.11);
  --bad:#c23347; --bad-soft:rgba(194,51,71,.09); --info:#2a68c2; --info-soft:rgba(42,104,194,.09);
  --shadow:0 12px 36px rgba(16,36,58,.14); --r:12px; --r2:9px;
}
:root[data-theme="civicdark"]{
  --bg:#0f1720; --panel:#0b131b; --card:#151f2a; --card2:#1a2733; --hover:#213140; --line:#233344; --line2:#2e4155;
  --text:#e5ecf2; --muted:#9daebd; --dim:#6d8091;
  --accent:#3bc2b4; --accent2:#5cd2c6; --accent-ink:#052420; --accent-soft:rgba(59,194,180,.12); --accent-line:rgba(59,194,180,.36);
  --ok:#4cc48a; --ok-soft:rgba(76,196,138,.13); --warn:#e2a64a; --warn-soft:rgba(226,166,74,.13);
  --bad:#ee6d7c; --bad-soft:rgba(238,109,124,.13); --info:#6aa9f5; --info-soft:rgba(106,169,245,.13);
  --shadow:0 14px 40px rgba(0,0,0,.42); --r:12px; --r2:9px;
}
:root[data-theme="civic"] input[type=date].in{color-scheme:light}
:root[data-theme="civic"] #side{background:#10243a;border-color:#10243a}
:root[data-theme="civic"] .brand b{color:#fff}
:root[data-theme="civic"] .brand small,:root[data-theme="civic"] .navh,:root[data-theme="civic"] .sidefoot{color:#8ea4b8}
:root[data-theme="civic"] .sidefoot{border-color:rgba(255,255,255,.08)}
:root[data-theme="civic"] .navi{color:#c3d0dc}
:root[data-theme="civic"] .navi:hover{background:rgba(255,255,255,.06);color:#fff}
:root[data-theme="civic"] .navi.on{background:rgba(255,255,255,.11);color:#fff}
:root[data-theme="civic"] .navi.on::before{background:#3bc2b4}
:root[data-theme^="civic"] body{font-size:15px}
:root[data-theme^="civic"] .brand .logo{background:var(--accent);box-shadow:none}
:root[data-theme^="civic"] .hero{background:var(--card)}
:root[data-theme^="civic"] .card,:root[data-theme^="civic"] .act{box-shadow:0 1px 2px rgba(16,36,58,.05)}
:root[data-theme^="civic"] .act:hover{transform:none;box-shadow:0 3px 12px rgba(16,36,58,.09)}
:root[data-theme^="civic"] .act .ib{border-color:transparent;background:var(--accent-soft);color:var(--accent)}
:root[data-theme^="civic"] .page{animation:none}
:root[data-theme^="civic"] h2.sec{color:var(--text);font-size:14px}
.thm{display:grid;grid-template-columns:repeat(auto-fill,minmax(112px,1fr));gap:8px}
.thm button{display:flex;align-items:center;gap:8px;padding:8px 10px;border-radius:10px;border:1px solid var(--line);background:var(--card2);color:var(--muted);font-size:12.5px;font-weight:600}
.thm button.on{border-color:var(--accent);color:var(--text)}
.langbtn{font:700 12px var(--font);min-width:34px}
html[dir=ltr] .navi.on::before{inset-inline-start:-10px}
.thm i{width:18px;height:18px;border-radius:50%;flex:none;box-shadow:inset 0 0 0 2px rgba(255,255,255,.25)}
*{box-sizing:border-box}
html,body{height:100%;margin:0}
body{background:var(--bg);color:var(--text);font:14.5px/1.55 var(--font);overflow:hidden;-webkit-font-smoothing:antialiased;
  display:grid;grid-template-columns:232px minmax(0,1fr);grid-template-rows:58px minmax(0,1fr) auto}
button,input,textarea,select{font:inherit;color:inherit}
button{cursor:pointer;border:0;background:none;padding:0}
::selection{background:var(--accent-soft)}
::-webkit-scrollbar{width:10px;height:10px}
::-webkit-scrollbar-thumb{background:var(--line2);border-radius:8px;border:2px solid transparent;background-clip:content-box}
::-webkit-scrollbar-thumb:hover{background:var(--dim);background-clip:content-box;border:2px solid transparent}
.ltr{direction:ltr;unicode-bidi:isolate;text-align:start}
.mono{font-family:var(--mono)}
svg.ic{width:18px;height:18px;flex:none;stroke:currentColor;fill:none;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round}
:focus-visible{outline:2px solid var(--accent);outline-offset:2px;border-radius:8px}

/* ---------- sidebar ---------- */
#side{grid-row:1/4;background:var(--panel);border-inline-end:1px solid var(--line);display:flex;flex-direction:column;min-height:0}
.brand{padding:16px 18px 12px;display:flex;align-items:center;gap:11px}
.brand .logo{width:38px;height:38px;border-radius:11px;background:linear-gradient(145deg,var(--accent),#1a8f86);display:grid;place-items:center;color:var(--accent-ink);box-shadow:0 6px 18px rgba(47,208,191,.25)}
.brand .logo svg{width:22px;height:22px;stroke-width:2.2}
.brand b{display:block;font-size:15px;letter-spacing:.2px}
.brand small{display:block;color:var(--dim);font-size:11.5px;margin-top:-2px}
#nav{flex:1;overflow:auto;padding:4px 10px 12px}
.navh{color:var(--dim);font-size:11px;font-weight:700;padding:14px 10px 5px;letter-spacing:.3px}
.navi{width:100%;display:flex;align-items:center;gap:10px;padding:8px 10px;border-radius:9px;color:var(--muted);text-align:start;font-size:13.8px;position:relative}
.navi:hover{background:var(--card2);color:var(--text)}
.navi.on{background:var(--accent-soft);color:var(--accent2);font-weight:600}
.navi.on::before{content:"";position:absolute;inset-inline-start:-10px;top:8px;bottom:8px;width:3px;border-radius:3px;background:var(--accent)}
.navi .badge{margin-inline-start:auto}
.sidefoot{border-top:1px solid var(--line);padding:10px 16px;color:var(--dim);font-size:11.5px;display:flex;justify-content:space-between;align-items:center}
.dot{width:8px;height:8px;border-radius:50%;background:var(--ok);display:inline-block;box-shadow:0 0 0 3px var(--ok-soft)}
.dot.off{background:var(--bad);box-shadow:0 0 0 3px var(--bad-soft)}

/* ---------- top bar ---------- */
#top{display:flex;align-items:center;gap:12px;padding:0 20px;border-bottom:1px solid var(--line);background:var(--bg);min-width:0}
.search{flex:1;max-width:560px;display:flex;align-items:center;gap:10px;height:38px;padding:0 13px;border-radius:11px;background:var(--card);border:1px solid var(--line);color:var(--dim);font-size:13.5px;text-align:start}
.search:hover{border-color:var(--line2);color:var(--muted)}
.search kbd,.kbd{margin-inline-start:auto;font:11px var(--mono);border:1px solid var(--line2);border-radius:6px;padding:1px 6px;color:var(--dim);direction:ltr}
#live{display:flex;gap:8px;min-width:0;overflow:hidden;margin-inline-start:auto}
.chip{display:inline-flex;align-items:center;gap:6px;padding:4px 10px;border-radius:999px;font-size:12px;font-weight:600;white-space:nowrap;background:var(--card2);color:var(--muted);border:1px solid var(--line)}
.chip.ok{background:var(--ok-soft);color:var(--ok);border-color:transparent}
.chip.warn{background:var(--warn-soft);color:var(--warn);border-color:transparent}
.chip.bad{background:var(--bad-soft);color:var(--bad);border-color:transparent}
.chip.info{background:var(--info-soft);color:var(--info);border-color:transparent}
.chip.acc{background:var(--accent-soft);color:var(--accent2);border-color:transparent}
.chip svg.ic{width:13px;height:13px}
.iconbtn{width:36px;height:36px;border-radius:10px;display:grid;place-items:center;color:var(--muted);flex:none}
.iconbtn:hover{background:var(--card2);color:var(--text)}

/* ---------- main ---------- */
#main{overflow:auto;padding:22px 26px 30px;min-width:0;scroll-behavior:smooth}
.page{max-width:1240px;margin:0 auto;animation:fade .18s ease}
@keyframes fade{from{opacity:0;transform:translateY(4px)}to{opacity:1;transform:none}}
.ph{display:flex;align-items:flex-end;gap:14px;margin-bottom:18px}
.ph h1{font-size:23px;margin:0;font-weight:700;letter-spacing:-.2px}
.ph p{margin:2px 0 0;color:var(--muted);font-size:13.5px}
.ph .acts{margin-inline-start:auto;display:flex;gap:8px;flex-wrap:wrap}
h2.sec{font-size:13px;color:var(--accent2);font-weight:700;margin:22px 0 10px;display:flex;align-items:center;gap:8px}
h2.sec::after{content:"";flex:1;height:1px;background:var(--line)}
.grid{display:grid;gap:12px;grid-template-columns:repeat(auto-fill,minmax(248px,1fr))}
.card{background:var(--card);border:1px solid var(--line);border-radius:var(--r);padding:16px}
.act{display:flex;gap:12px;align-items:flex-start;text-align:start;background:var(--card);border:1px solid var(--line);border-radius:var(--r);padding:14px 14px;transition:.14s;min-height:72px;width:100%}
.act:hover{border-color:var(--accent-line);background:var(--card2);transform:translateY(-1px)}
.act:active{transform:none}
.act .ib{width:36px;height:36px;border-radius:10px;background:var(--card2);display:grid;place-items:center;color:var(--accent2);flex:none;border:1px solid var(--line)}
.act:hover .ib{background:var(--accent-soft);border-color:transparent}
.act b{display:block;font-size:14.2px;font-weight:600}
.act span{display:block;color:var(--muted);font-size:12.3px;margin-top:1px}
.act.danger .ib{color:var(--warn)}
.act.ext .ib{color:var(--info)}
.btn{display:inline-flex;align-items:center;justify-content:center;gap:8px;height:36px;padding:0 14px;border-radius:10px;background:var(--card2);border:1px solid var(--line);color:var(--text);font-size:13.5px;font-weight:600;white-space:nowrap}
.btn:hover{background:var(--hover);border-color:var(--line2)}
.btn.pri{background:var(--accent);color:var(--accent-ink);border-color:transparent}
.btn.pri:hover{background:var(--accent2);filter:brightness(1.05)}
.btn.soft{background:var(--accent-soft);color:var(--accent2);border-color:transparent}
.btn.soft:hover{background:var(--accent-line)}
.btn.warn{background:var(--warn-soft);color:var(--warn);border-color:transparent}
.btn.bad{background:var(--bad-soft);color:var(--bad);border-color:transparent}
.btn.sm{height:30px;padding:0 10px;font-size:12.5px;border-radius:8px}
.btn.lg{height:46px;padding:0 22px;font-size:15.5px;border-radius:12px}
.btn[disabled]{opacity:.5;pointer-events:none}
.muted{color:var(--muted)} .dim{color:var(--dim)} .small{font-size:12.3px}
.row{display:flex;align-items:center;gap:10px} .wrap{flex-wrap:wrap} .grow{flex:1;min-width:0} .sp{margin-inline-start:auto}
.empty{padding:34px 16px;text-align:center;color:var(--dim);border:1px dashed var(--line2);border-radius:var(--r)}
.empty svg.ic{width:30px;height:30px;margin-bottom:6px;opacity:.6}

/* ---------- home / doctor ---------- */
.hero{display:grid;grid-template-columns:auto minmax(0,1fr);gap:26px;align-items:center;padding:22px 24px;border-radius:18px;border:1px solid var(--line);
  background:radial-gradient(900px 260px at 100% 0,var(--accent-soft),transparent 60%),var(--card)}
.ring{position:relative;width:148px;height:148px}
.ring>svg{width:148px;height:148px;transform:rotate(-90deg)}
.ring circle{fill:none;stroke-width:11;stroke-linecap:round}
.ring .tr{stroke:var(--card2)}
.ring .vl{transition:stroke-dashoffset 1s cubic-bezier(.2,.8,.2,1),stroke .4s}
.ring .num{position:absolute;inset:0;display:grid;place-items:center;text-align:center}
.ring .num b{font-size:40px;line-height:1;font-weight:800;letter-spacing:-1px}
.ring .num small{display:block;color:var(--muted);font-size:11.5px;margin-top:3px}
.ring.scan>svg{animation:spin 1.3s linear infinite}
@keyframes spin{to{transform:rotate(270deg)}}
.hero h1{margin:0 0 4px;font-size:24px;font-weight:800}
.hero p{margin:0 0 14px;color:var(--muted)}
.spark{height:34px;width:150px;opacity:.9}
.homecols{display:grid;grid-template-columns:minmax(0,1.55fr) minmax(280px,1fr);gap:16px;margin-top:16px}
.find{display:flex;gap:12px;align-items:center;padding:11px 14px;border-radius:12px;background:var(--card);border:1px solid var(--line);margin-bottom:8px}
.find .si{width:32px;height:32px;border-radius:9px;display:grid;place-items:center;flex:none}
.find.crit .si{background:var(--bad-soft);color:var(--bad)} .find.warn .si{background:var(--warn-soft);color:var(--warn)}
.find.info .si{background:var(--info-soft);color:var(--info)} .find.ok .si{background:var(--ok-soft);color:var(--ok)}
.find.crit{border-inline-start:3px solid var(--bad)} .find.warn{border-inline-start:3px solid var(--warn)}
.find b{font-weight:600;font-size:14px} .find .d{color:var(--muted);font-size:12.5px;margin-top:1px}
.find .tag{font-size:11px;color:var(--dim);margin-inline-end:6px}
.oklist{display:flex;flex-wrap:wrap;gap:6px}
.tiles{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}
.tile{padding:10px 12px;border-radius:11px;background:var(--card2);text-align:start;border:1px solid transparent}
.tile:hover{border-color:var(--line2)}
.tile small{display:block;color:var(--muted);font-size:11.5px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.tile b{font-size:15.5px}
.tile.s1 b{color:var(--ok)} .tile.s2 b{color:var(--warn)} .tile.s0 b{color:var(--bad)}
.devrow{display:flex;gap:10px;align-items:center;padding:8px 10px;border-radius:10px;background:var(--card2);margin-bottom:6px}
.devrow b{font-size:13px;font-weight:600;display:block}
.devrow small{color:var(--dim);font-size:11.3px;display:block}
.cardh{display:flex;align-items:center;gap:8px;margin-bottom:10px;font-weight:700;font-size:13.5px}
.cardh svg.ic{color:var(--accent2)}
.cardh .sp{font-weight:400}

/* ---------- lists / rows ---------- */
.lrow{display:flex;gap:12px;align-items:center;padding:12px 14px;border-radius:12px;background:var(--card);border:1px solid var(--line);margin-bottom:8px}
.lrow.ok{border-inline-start:3px solid var(--ok)} .lrow.bad{border-inline-start:3px solid var(--bad)} .lrow.warn{border-inline-start:3px solid var(--warn)} .lrow.info{border-inline-start:3px solid var(--line2)}
.lrow .mk{width:26px;height:26px;border-radius:50%;display:grid;place-items:center;flex:none}
.lrow.ok .mk{color:var(--ok);background:var(--ok-soft)} .lrow.bad .mk{color:var(--bad);background:var(--bad-soft)} .lrow.warn .mk{color:var(--warn);background:var(--warn-soft)} .lrow.info .mk{color:var(--dim);background:var(--card2)}
.lrow b{font-weight:600} .lrow .d{color:var(--muted);font-size:12.5px}
.code{font:600 11.5px var(--mono);padding:2px 7px;border-radius:6px;background:var(--card2);color:var(--muted);direction:ltr;display:inline-block}
.kv{display:grid;grid-template-columns:repeat(auto-fill,minmax(190px,1fr));gap:10px}
.kv .k{padding:11px 13px;border-radius:12px;background:var(--card);border:1px solid var(--line)}
.kv small{display:block;color:var(--muted);font-size:11.5px}
.kv b{font-size:14.5px;font-weight:600;word-break:break-word}
table.t{width:100%;border-collapse:collapse;font-size:13px}
table.t th{color:var(--dim);font-weight:600;text-align:start;padding:6px 10px;font-size:11.8px;border-bottom:1px solid var(--line)}
table.t td{padding:9px 10px;border-bottom:1px solid var(--line);vertical-align:top}
table.t tr:last-child td{border-bottom:0}

/* ---------- reference ---------- */
.split{display:grid;grid-template-columns:330px minmax(0,1fr);gap:14px;height:calc(100vh - 58px - 150px);min-height:380px}
.split .lst{overflow:auto;padding-inline-end:4px}
.split .det{overflow:auto}
.ritem{width:100%;text-align:start;padding:10px 12px;border-radius:11px;border:1px solid var(--line);background:var(--card);margin-bottom:6px;display:block}
.ritem:hover,.ritem.on{border-color:var(--accent-line);background:var(--card2)}
.ritem b{font-size:13.2px;font-weight:600} .ritem small{display:block;color:var(--dim);font-size:11.3px;margin-top:2px}
.blk{border-radius:12px;background:var(--card2);padding:12px 15px;margin-bottom:10px;border-inline-start:3px solid var(--line2)}
.blk h4{margin:0 0 6px;font-size:12.3px} .blk.a{border-color:var(--accent)} .blk.a h4{color:var(--accent2)}
.blk.w{border-color:var(--warn)} .blk.w h4{color:var(--warn)} .blk.r{border-color:var(--bad)} .blk.r h4{color:var(--bad)} .blk.g{border-color:var(--ok)} .blk.g h4{color:var(--ok)}
.blk ol{margin:0;padding-inline-start:20px} .blk li{margin-bottom:4px}
input.in,textarea.in,select.in{width:100%;background:var(--bg);border:1px solid var(--line);border-radius:10px;padding:8px 11px;outline:none}
input.in:focus,textarea.in:focus{border-color:var(--accent)}
textarea.in{resize:vertical;min-height:46px}
label.f{display:block;font-size:12px;color:var(--muted);margin:0 0 3px}
.fg{margin-bottom:8px}
.cols2{display:grid;grid-template-columns:1fr 1fr;gap:10px}
.seg{display:flex;gap:6px;flex-wrap:wrap}
.seg button{padding:5px 12px;border-radius:999px;border:1px solid var(--line);background:var(--card2);color:var(--muted);font-size:12.5px;font-weight:600}
.seg button.on{background:var(--accent-soft);color:var(--accent2);border-color:transparent}

/* ---------- jobs board ---------- */
.stats{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:10px;margin-bottom:14px}
.stat{padding:12px 14px;border-radius:13px;background:var(--card);border:1px solid var(--line)}
.stat small{color:var(--muted);font-size:12px;display:block} .stat b{font-size:21px;font-weight:800} .stat em{font-style:normal;color:var(--dim);font-size:12px;margin-inline-start:8px}
.board{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:12px;align-items:start}
.col{background:var(--panel);border:1px solid var(--line);border-radius:14px;padding:10px;min-height:120px}
.col>h3{margin:2px 4px 10px;font-size:13px;display:flex;align-items:center;gap:8px}
.col>h3 i{width:9px;height:9px;border-radius:50%;display:inline-block}
.col>h3 em{margin-inline-start:auto;font-style:normal;color:var(--dim);font-weight:400}
.job{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:11px 12px;margin-bottom:8px}
.job .hd{display:flex;align-items:center;gap:8px}
.job .hd b{font-size:14px} .job .id{font:600 11.5px var(--mono);color:var(--dim);direction:ltr}
.job .m{color:var(--muted);font-size:12.3px;margin-top:2px}
.job .ft{display:flex;flex-wrap:wrap;gap:6px;margin-top:9px}
.job .al{font-size:11.8px;margin-top:5px}

/* ---------- console dock ---------- */
#dock{grid-column:2;background:var(--panel);border-top:1px solid var(--line);display:flex;flex-direction:column;min-width:0}
#dockbar{height:42px;display:flex;align-items:center;gap:10px;padding:0 16px;cursor:pointer;user-select:none}
#dockbar .tt{font-weight:600;font-size:13px;white-space:nowrap}
#prog{color:var(--muted);font-size:12.3px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:0;flex:1;direction:ltr;text-align:end;font-family:var(--mono)}
.spinner{width:15px;height:15px;border-radius:50%;border:2px solid var(--line2);border-top-color:var(--accent);animation:sp .7s linear infinite;flex:none}
@keyframes sp{to{transform:rotate(360deg)}}
.pbar{height:2px;background:transparent;overflow:hidden}
.pbar.on{background:var(--line)}
.pbar.on::after{content:"";display:block;height:100%;width:34%;background:var(--accent);animation:pb 1.25s ease-in-out infinite}
@keyframes pb{0%{transform:translateX(120%)}100%{transform:translateX(-320%)}}
#log{height:0;overflow:auto;background:var(--bg);font:12.6px/1.62 var(--mono);padding:0 16px;transition:height .18s ease;direction:ltr}
#dock.open #log{height:232px;padding:10px 16px;border-top:1px solid var(--line)}
#dock.tall #log{height:46vh}
#log div{white-space:pre-wrap;word-break:break-word;unicode-bidi:plaintext;text-align:start;min-height:1.2em}
#log .h{color:var(--accent2);font-weight:700;margin-top:4px} #log .ok{color:var(--ok)} #log .warn{color:var(--warn)} #log .err{color:var(--bad)} #log .dim{color:var(--dim)} #log .i{color:var(--muted)}

/* ---------- overlays ---------- */
.ov{position:fixed;inset:0;background:rgba(3,8,12,.62);backdrop-filter:blur(3px);display:grid;place-items:start center;padding-top:6vh;z-index:50;animation:fade .12s}
.modal{width:min(560px,92vw);background:var(--panel);border:1px solid var(--line2);border-radius:16px;box-shadow:var(--shadow);overflow:hidden}
.modal.wide{width:min(820px,94vw)}
.modal .mh{padding:16px 20px 0;font-size:17px;font-weight:700;display:flex;align-items:center;gap:10px}
.modal .mb{padding:12px 20px 4px;color:var(--muted);white-space:pre-line;max-height:74vh;overflow:auto}
.modal .mb.form{color:var(--text);white-space:normal}
.modal .mf{padding:14px 20px 18px;display:flex;gap:8px;justify-content:flex-start;flex-wrap:wrap}
.pal{width:min(660px,92vw);background:var(--panel);border:1px solid var(--line2);border-radius:16px;box-shadow:var(--shadow);overflow:hidden}
.pal input{width:100%;height:54px;border:0;background:none;outline:none;padding:0 20px;font-size:16.5px;border-bottom:1px solid var(--line)}
.pal .res{max-height:52vh;overflow:auto;padding:8px}
.pal .it{display:flex;gap:12px;align-items:center;padding:9px 12px;border-radius:10px;width:100%;text-align:start}
.pal .it.on{background:var(--accent-soft)}
.pal .it b{font-weight:600;font-size:14px} .pal .it small{color:var(--muted);font-size:12px;display:block}
.pal .it .ty{margin-inline-start:auto;font-size:11px;color:var(--dim);white-space:nowrap}
.pal .hint{padding:8px 16px;border-top:1px solid var(--line);color:var(--dim);font-size:11.5px;display:flex;gap:14px}
#toasts{position:fixed;inset-inline-end:18px;bottom:62px;display:flex;flex-direction:column;gap:8px;z-index:60;width:340px;pointer-events:none}
.toast{pointer-events:auto;background:var(--panel);border:1px solid var(--line2);border-radius:13px;padding:11px 13px;box-shadow:var(--shadow);display:flex;gap:10px;align-items:flex-start;animation:tin .22s cubic-bezier(.2,.9,.3,1.2)}
@keyframes tin{from{opacity:0;transform:translateY(12px) scale(.97)}to{opacity:1;transform:none}}
.toast.ok{border-inline-start:3px solid var(--ok)} .toast.warn{border-inline-start:3px solid var(--warn)} .toast.bad{border-inline-start:3px solid var(--bad)} .toast.acc{border-inline-start:3px solid var(--accent)}
.toast b{display:block;font-size:13.5px} .toast small{display:block;color:var(--muted);font-size:12.2px}
#offline{position:fixed;inset:0;background:var(--bg);z-index:99;display:none;place-items:center;text-align:center}
#offline.on{display:grid}
pre.rep{margin:0;font:12.6px/1.65 var(--mono);white-space:pre-wrap;word-break:break-word}
pre.rep div{unicode-bidi:plaintext;text-align:start;min-height:1.2em}
@media (max-width:1100px){.homecols{grid-template-columns:1fr}.board{grid-template-columns:1fr}.stats{grid-template-columns:repeat(2,1fr)}.split{grid-template-columns:1fr;height:auto}}
@media (max-width:820px){body{grid-template-columns:64px minmax(0,1fr)}.brand div,.navi span,.navh,.sidefoot span{display:none}.navi{justify-content:center}.hero{grid-template-columns:1fr}}
#last{color:var(--dim);font:12.3px var(--mono);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:0;flex:1;text-align:end;unicode-bidi:plaintext}
[data-ic]{display:inline-grid;place-items:center}
.search [data-ic]{color:var(--dim)}
input[type=date].in{color-scheme:dark}
:root[data-theme="light"] input[type=date].in{color-scheme:light}
.modal .mb .blk{white-space:normal}

.pklist{max-height:52vh;overflow:auto;border:1px solid var(--line);border-radius:10px}
.pk{display:flex;gap:10px;align-items:flex-start;padding:9px 12px;border-bottom:1px solid var(--line);cursor:pointer}
.pk:last-child{border-bottom:0}
.pk:hover{background:var(--hover)}
.pk input{margin-top:3px;accent-color:var(--accent)}
.pk select{background:var(--card2);color:var(--text);border:1px solid var(--line);border-radius:8px;padding:4px 6px;font:inherit;font-size:12.5px}
.pkd{word-break:break-all;margin-top:2px}

</style>
</head>
<body>
<aside id="side">
  <div class="brand">
    <div class="logo"><svg class="ic" viewBox="0 0 24 24"><path d="M2 13h4l2.5-7 4.5 13 3-9 1.5 3H22"/></svg></div>
    <div><b class="ltr">ALYMAN TECH</b><small>محطة فني السوفتوير</small></div>
  </div>
  <nav id="nav"></nav>
  <div class="sidefoot"><span><span class="dot" id="conn"></span>&nbsp; <span class="ltr" id="host"></span></span><span class="ltr" id="ver"></span></div>
</aside>
<header id="top">
  <button class="search" id="bsearch"><span data-ic="search"></span><span>ابحث عن إجراء · عطل · كود خطأ…</span><kbd>Ctrl K</kbd></button>
  <div id="live"></div>
  <button class="iconbtn langbtn" id="blang" title="English / العربية">EN</button>
  <button class="iconbtn" id="bthm" title="داكن / فاتح"></button>
</header>
<main id="main"></main>
<footer id="dock">
  <div class="pbar" id="pbar"></div>
  <div id="dockbar" title="اضغط لفتح أو إغلاق السجل الحي">
    <span class="spinner" id="dspin" style="display:none"></span>
    <span class="tt" id="dtitle">جاهز</span>
    <span id="last"></span>
    <span id="prog" style="display:none"></span>
    <button class="btn sm bad" id="bstop" style="display:none"><span data-ic="stop"></span><span>إيقاف</span></button>
    <button class="iconbtn" id="bcopy" title="نسخ السجل" data-ic="copy"></button>
    <button class="iconbtn" id="bclear" title="مسح السجل" data-ic="trash"></button>
    <span class="iconbtn" data-ic="terminal" title="السجل الحي"></span>
  </div>
  <div id="log"></div>
</footer>
<div id="toasts"></div>
<div id="offline"><div><div style="font-size:44px;margin-bottom:8px">⚠</div><h2 style="margin:0 0 6px">انقطع الاتصال بمحرك الأداة</h2><p class="muted" style="margin:0 0 16px">المحرك توقّف أو أُغلق. أغلق هذه النافذة وشغّل ALYMAN من جديد.</p><button class="btn pri" onclick="location.reload()">أعد المحاولة</button></div></div>
<script>
/* ---------- language · font · size ---------- */
const I18N_EN = {"·  الباقي": "·  Remaining", "·  المقبوض": "·  Received", ".NET 3.5 وغيرها": ".NET 3.5 and others", ".\n\nأي فلاش أو فورمات قد يمسح IMEI و NVRAM/EFS — وبدون نسخة لا يرجعان كما كانا.": ".\n\nAny flash or format may erase IMEI and NVRAM/EFS — without a backup they cannot be restored.", "3uTools (آيفون)": "3uTools (iPhone)", ">بالمحل منذ": ">In shop for", "ADB · Scrcpy · تعاريف الشركات": "ADB · Scrcpy · Vendor drivers", "ADB لاسلكي": "Wireless ADB", "BCD أو القرص. يُصلح من بيئة الاسترداد.": "BCD or disk. Fix from the recovery environment.", "DISM + SFC + القرص — قد يأخذ نصف ساعة": "DISM + SFC + disk — may take half an hour", "DISM أو .NET 3.5 لا يجد ملفاته. يلزم انترنت أو ملف ISO.": "DISM or .NET 3.5 can't find its files. Requires internet or an ISO file.", "HWiNFO · Dism++ · تقسيم · باكب": "HWiNFO · Dism++ · Partitioning · Backup", "IMEI (من الملصق أو *#06#)": "IMEI (from the label or *#06#)", "Mi Unlock (شاومي)": "Mi Unlock (Xiaomi)", "Microsoft Defender — فحص، تحديث، وسجل التهديدات من مكان واحد": "Microsoft Defender — scan, update, and threat history in one place", "Ping مستمر 8.8.8.8": "Continuous ping 8.8.8.8", "Preloader (ميت مود) · BROM · DA · META": "Preloader (dead mode) · BROM · DA · META", "Scrcpy — للشاشات المكسورة": "Scrcpy — for broken screens", "VBS · الإضافات · التتبع": "VBS · Add-ons · Tracking", "الحل:": "Solution:", "السبب:": "Cause:", "السعر المتفق:": "Agreed price:", "الضمان:": "Warranty:", "العطل:": "Fault:", "العمل:": "Work:", "المبلغ:": "Amount:", "ضمان جهازك": "Your device warranty", "لا تنسَ الإيصال.": "Don't forget the receipt.", "نرسل لك رسالة فور جاهزيته.": "We'll message you as soon as it's ready.", "adb غير موجود": "adb not found", "getvar all — البوتلودر و ARB": "getvar all — bootloader and ARB", "sfc dism تالف": "sfc dism corrupted", "· التعريفات": "· Drivers", "،\nاستلمنا جهازك": "،\nWe received your device", "،\nجهازك": "،\nYour device", "آخر فحص سريع قبل": "Last quick scan", "آخر فحص سريع: اليوم": "Last quick scan: today", "آخر فحص كامل قبل": "Last full scan", "آخر فحص:": "Last scan:", "أجهزة فيها مشكلة + الحل": "Devices with problems + fix", "أداة مايكروسوفت MRT": "Microsoft MRT tool", "أدوات": "Tools", "أدوات الفلاش تُصنَّف أحياناً إنذاراً كاذباً. لا تُطفئ الحماية كلها — استثنِ مجلد المحطة فقط من «التحسين ← إعدادات الفلاش». النسخ المكركة قد تكون مصابة فعلاً.": "Flash tools are sometimes flagged as false positives. Don't turn off protection entirely — exclude only the station folder via «Optimization ← Flash settings». Cracked copies may actually be infected.", "أدوات رسمية": "Official tools", "أدوات عامة": "General tools", "أدوات ويندوز": "Windows tools", "أرسل واتساب": "Send WhatsApp", "أزرق ليلي": "Night blue", "أصلح": "Fix", "أعد الفحص": "Rescan", "أعطال الجوال": "Phone faults", "أمن ويندوز": "Windows Security", "أندرويد": "Android", "أهلاً أبو الزين": "Welcome Abu Al-Zain", "أو": "or", "إجراءات": "Actions", "إجراءات على الجوال": "Phone actions", "إدارة الأقراص": "Disk management", "إدارة وفلاشة آيفون": "iPhone management and flashing", "إذا النسخة على فلاشة أو قرص خارجي": "If the backup is on a flash drive or external disk", "إزالة الحارس": "Remove guard", "إزالة برنامج": "Uninstall program", "إصلاح MTP + الحارس": "Fix MTP + guard", "إصلاح UsbDk لـ Chimera": "Fix UsbDk for Chimera", "إصلاح الأيقونات": "Fix icons", "إصلاح الاتصال": "Fix connection", "إصلاح البنود الآمنة": "Fix safe items", "إصلاح الشبكة": "Fix network", "إصلاح الفلاتر وإعادة التعريف": "Fix filters and reinstall driver", "إصلاح المشاكل الشائعة": "Fix common problems", "إصلاح سامسونج / MTP الجذري": "Fix Samsung / root MTP", "إصلاح كل الأجهزة المعطوبة الآن": "Fix all faulty devices now", "إصلاح ملفات ويندوز": "Fix Windows files", "إصلاح:": "Fix:", "إصلاحات آمنة — كل خطوة تطبع سبب نجاحها أو فشلها": "Safe fixes — each step prints why it succeeded or failed", "إصلاحات النظام": "System fixes", "إصلاحات سريعة": "Quick fixes", "إعادة اتصال": "Reconnect", "إعادة بناء الكاش": "Rebuild cache", "إعادة تشغيل ADB": "Restart ADB", "إعادة تشغيل الجهاز": "Restart device", "إعادة تشغيل الجوال": "Restart phone", "إعادة تشغيل الكمبيوتر": "Restart computer", "إعادة تشغيل متقدمة": "Advanced restart", "إعادة تعريف": "Reinstall driver", "إعادة تعريف الجهاز": "Reinstall device driver", "إعادة تعريف:": "Reinstall driver:", "إعداد أو قسم تالف — غالباً أثناء تثبيت/نسخ. افحص القرص.": "Corrupted setting or partition — usually during install/copy. Check the disk.", "إعدادات البروكسي": "Proxy settings", "إعدادات الراوتر": "Router settings", "إعدادات الفلاش": "Flash settings", "إغلاق": "Close", "إلغاء": "Cancel", "إلغاء الكل": "Cancel all", "إنشاء نقطة استعادة الآن": "Create restore point now", "إيصال": "Receipt", "إيصال #": "Receipt #", "ا": "A", "ابحث عن تعريفه": "Find its driver", "ابحث: اسم · هاتف · موديل · IMEI · رقم الإيصال": "Search: name · phone · model · IMEI · receipt number", "ابحث: موديل · اسم برمجي · عرَض · رسالة خطأ…": "Search: model · codename · symptom · error message…", "ابدأ بالأحمر — كل بند جنبه زر إصلاحه.": "Start with red — each item has a fix button next to it.", "ابدأ من هنا": "Start here", "اتصال بالجوال بدون كابل — مفيد عندما يكون منفذ USB معطّلاً": "Connect to the phone without a cable — useful when the USB port is disabled", "اتصالات الشبكة": "Network connections", "اختار": "Choose", "اختبار الذاكرة": "Memory test", "اختبار الذاكرة (RAM)": "Memory test (RAM)", "اختبار المداخل الأمامية والخلفية": "Test front and rear ports", "اختر تقريراً لعرضه": "Choose a report to view", "اختر عطلاً من القائمة، أو ابحث بالموديل / الاسم البرمجي / رسالة الخطأ": "Choose a fault from the list, or search by model / codename / error message", "اختراق تجسس": "Hacking / spyware", "اختصارات يحتاجها الفني يومياً": "Shortcuts the technician needs daily", "اربطه ADB": "Link it to ADB", "اربطه COM": "Link it to COM", "اربطه MTP": "Link it to MTP", "استرجاع التعاريف (آخر نسخة)": "Restore drivers (latest backup)", "استرجاع من مجلد آخر": "Restore from another folder", "استعادة النظام": "System Restore", "استلام": "Receive", "استلام · إيصال · واتساب": "Receive · Receipt · WhatsApp", "اسم الزبون": "Customer name", "اسم المحل": "Shop name", "اشتراك": "Subscription", "اشتراكات الأدوات المدفوعة": "Paid tool subscriptions", "اشتُغل بدون نسخة احتياطية": "Worked without a backup", "اضغط «افحص الآن» ليعطيك الطبيب درجة صحة الجهاز وقائمة مرتّبة بكل مشكلة مع زر إصلاحها.": "Press «Scan now» and the Doctor will give you the device health score and a sorted list of every problem with a fix button.", "اضغط «افحص التعاريف» لمعرفة الناقص": "Press «Scan drivers» to find what's missing", "اطبع الإيصال": "Print receipt", "افتح «أمن ويندوز» وفعّل الحماية": "Open «Windows Security» and enable protection", "افحص الآن": "Scan now", "افحص الأجهزة": "Scan devices", "افحص التعاريف": "Scan drivers", "اقتران بالـ QR": "Pair via QR", "اقتران برمز 6 أرقام": "Pair with 6-digit code", "اكتب اسم الزبون أو الموديل على الأقل": "Enter at least the customer name or model", "اكتب رقم الكود في البحث (Ctrl+K) مثل": "Type the code number in search (Ctrl+K), e.g.", "الأجهزة المتصلة": "Connected devices", "الأجهزة والخدمات": "Devices and services", "الأداء والتفليش": "Performance and flashing", "الأداة بدون صلاحيات المسؤول": "The tool is not running with administrator rights", "الأداة ملف واحد: ALYMAN.cmd — انسخه لأي كمبيوتر وشغّله.": "The tool is a single file: ALYMAN.cmd — copy it to any computer and run it.", "الأدوات المجرَّبة عليه:": "Tools tried on it:", "الأعراض": "Symptoms", "الأمان: الأداة لا تطلب كلمات سر، لا تتخطى أقفال الحماية (FRP / iCloud)، وتدعم استرجاع الآيمي الأصلي للجهاز فقط. الواجهة تتصل بمحرك محلي على هذا الكمبيوتر فقط (127.0.0.1) بمفتاح عشوائي لكل تشغيل.": "Security: the tool never asks for passwords, does not bypass protection locks (FRP / iCloud), and supports restoring only the device's original IMEI. The interface connects only to a local engine on this computer (127.0.0.1) with a random key per run.", "الإصدار": "Version", "الإصلاح": "Fix", "الإصلاح التلقائي للأجهزة والتعاريف": "Auto-fix for devices and drivers", "الإعدادات": "Settings", "الاسم البرمجي": "Codename", "الاسم التجاري": "Trade name", "الاشتراكات": "Subscriptions", "البرامج": "Programs", "البرامج والميزات": "Programs and Features", "البطارية": "Battery", "البناء": "Build", "البوتلودر": "Bootloader", "التاريخ": "Date", "التاريخ والوقت خاطئان غالباً.": "Date and time are probably wrong.", "التحديث والقفل": "Update and lock", "التحسين": "Optimization", "التحضير": "Preparation", "التطبيق لا يبدأ (0xc000007b)": "App fails to start (0xc000007b)", "التطبيق لم يتهيّأ": "App failed to initialize", "التعاريف · التخزين · الحماية · الشبكة · ويندوز · جاهزية الورشة": "Drivers · Storage · Protection · Network · Windows · Shop readiness", "التعاريف المتضاربة بين البوكسات": "Conflicting drivers between boxes", "التعاريف والتحديثات": "Drivers and updates", "التعريف محمَّل ✔": "Driver loaded ✔", "التعريف ناقص": "Driver missing", "التعريف ناقص (Code": "Driver missing (Code", "التعريف ✔": "Driver ✔", "التعريفات محدّثة اليوم": "Drivers updated today", "التعريفات: غير معروف": "Drivers: unknown", "التقارير": "Reports", "التنظيف النهائي": "Final cleanup", "التهديد": "Threat", "التهديدات — الحالة الحقيقية": "Threats — actual status", "الجمعة 03:00": "Friday 03:00", "الجهاز": "Device", "الجهاز offline": "Device offline", "الجهاز بأفضل حال": "Device in best condition", "الجهاز جاهز": "Device ready", "الجهاز جيد —": "Device is good —", "الجهاز محمي": "Device protected", "الجوال": "Phone", "الحالة": "Status", "الحزم المقفولة لا تُلمس": "Locked packages are not touched", "الحل المقترح": "Suggested solution", "الحل خطوة بخطوة": "Step-by-step solution", "الحماية": "Protection", "الحماية الفورية شغّالة": "Real-time protection is on", "الحماية الفورية مطفأة": "Real-time protection is off", "الحماية عبر برنامج آخر": "Protection via another program", "الحماية والفيروسات": "Protection and viruses", "الخدمات": "Services", "الخروج من Fastboot": "Exit Fastboot", "الخطورة": "Severity", "الدونغلات وويندوز": "Dongles and Windows", "الديون": "Debts", "الذاكرة لا تكفي": "Not enough memory", "الذاكرة وبدء التشغيل — دقائق": "Memory and startup — minutes", "الرابط غير مسموح": "Link not allowed", "الرام أو ملف الصفحة ممتلئ. أغلق البرامج ونظّف.": "RAM or page file is full. Close programs and clean up.", "الروت": "Root", "الزبون": "Customer", "السبب": "Cause", "السرعة والتفليش": "Speed and flashing", "السعر": "Price", "السعر المتفق": "Agreed price", "السيريال": "Serial", "الشبكة": "Network", "الضمان": "Warranty", "الضمان بالأيام (يبدأ من التسليم)": "Warranty in days (starts from delivery)", "الضمان ساري — يبقى": "Warranty valid — remaining", "الطبيب الذكي": "Smart Doctor", "الطبيب الذكي — إعادة الفحص": "Smart Doctor — rescan", "الطبيب يفحص الجهاز…": "Doctor is scanning the device…", "العطل": "Fault", "العمل": "Work", "العملية لم ترد بالوقت — خدمة عالقة أو انترنت بطيء.": "Operation timed out — stuck service or slow internet.", "العنوان": "Address", "الفحص": "Scan", "الفحص الذاتي": "Self-test", "القائمة الكاملة": "Full list", "القرص ممتلئ.": "Disk is full.", "الكمبيوتر": "Computer", "الكمبيوتر سيُعاد تشغيله الآن إلى بيئة فحص معزولة (حوالي 15 دقيقة) ثم يرجع لويندوز.\n\nاحفظ شغلك وأغلق أدوات الفلاش أولاً.": "The computer will now restart into an isolated scan environment (about 15 minutes), then return to Windows.\n\nSave your work and close flash tools first.", "اللوحة": "Board", "الماركة": "Brand", "المبلغ": "Amount", "المتفق": "Agreed", "المجلد غير موجود": "Folder not found", "المحل": "Shop", "المحل اليوم": "Shop today", "المسار غير موجود": "Path not found", "المصادر:": "Sources:", "المظهر والتنبيهات": "Appearance and notifications", "المظهر:": "Theme:", "المعنى": "Meaning", "المقبوض": "Received", "الملحقات": "Accessories", "الملحقات المستلمة (شاحن · كفر · شريحة)": "Accessories received (charger · case · SIM)", "الملحقات:": "Accessories:", "الملف": "File", "الملف أو المجلد تالف": "File or folder is corrupted", "الملف غير موجود": "File not found", "المنتج": "Product", "المنصّة": "Platform", "المنطقة": "Region", "الموجود فعلاً على القرص + السجل القديم · إنت بتختار شو تعالج": "What's actually on disk + old log · you choose what to fix", "الموديل": "Model", "المُسلَّمة": "Delivered", "النسخة": "Version", "النسخة الاحتياطية": "Backup", "النسخة تُربط بالعملية #": "Backup is linked to job #", "النسخة مربوطة بالعملية #": "Backup is linked to job #", "النظام": "System", "الهاتف": "Phone", "الوحدة غير موجودة": "Module not found", "الوصول مرفوض (Access denied)": "Access denied", "الوضع": "Mode", "الوضع ظهر": "Mode appeared", "انترنت · DNS · ساعة الترخيص": "Internet · DNS · license clock", "انترنت ضعيف أو محجوب.": "Weak or blocked internet.", "انترنت، بروكسي، أو ساعة الجهاز خاطئة.": "Internet, proxy, or device clock is wrong.", "انتهاك وصول للذاكرة": "Memory access violation", "انتهت المهلة": "Timed out", "انتهت النسخة الاحتياطية": "Backup finished", "انتهت مهلة الاتصال": "Connection timed out", "انتهى الضمان": "Warranty expired", "انتهى فحص الطبيب": "Doctor scan finished", "انحفظت العملية #": "Job # saved", "انربط فوراً:": "Linked immediately:", "باقي": "Remaining", "بالطابور)": "in queue)", "بتطلعلك القائمة الحقيقية — وإنت بتختار شو ينشال": "The real list will appear — and you choose what to remove", "بحث عن إجراء أو كود خطأ": "Search for an action or error code", "بحث عن تحديثات التعاريف": "Check for driver updates", "بدء التشغيل · مهام · خدمات · hosts · بروكسي": "Startup · Tasks · Services · hosts · Proxy", "بدء العمل": "Start work", "بدون": "None", "بدون صوت": "Silent", "بدّل الكابل أو اضغط «إعادة تشغيل ADB»": "Replace the cable or press «Restart ADB»", "برامج الجوال": "Phone software", "برامج الفني": "Technician software", "بروكسي أو DNS أو جدار حماية.": "Proxy, DNS, or firewall.", "بضغطة واحدة — بدون اقتران": "One click — no pairing", "بضغطة وحدة: مفاتيح BitLocker · حالة التفعيل · قائمة البرامج · نسخ بيانات المحل كلها بمجلد واحد — وقائمة الملفات التنفيذية اللي ما لازم تنسخها.": "One click: BitLocker keys · activation status · program list · copy all shop data into one folder — plus the list of executables you must not copy.", "بطاقة الجهاز": "Device card", "بطاقة الجهاز و ADB": "Device card and ADB", "بعد": "After", "بعد الفورمات — بضغطة وحدة، الشبكة أول": "After format — one click, network first", "بند آمن دفعة واحدة": "Safe items in one batch", "بنفسجي": "Purple", "بيانات المحل · المظهر · الاشتراكات": "Shop data · Appearance · Subscriptions", "بيانات المحل — للإيصال والواتساب": "Shop data — for receipt and WhatsApp", "تأجيل تجهيز الكمبيوتر": "Postpone computer setup", "تابع بدون نسخة (هاردوير / لا يقلع)": "Continue without backup (hardware / won't boot)", "تاريخ الانتهاء بصيغة yyyy-MM-dd — ينبّهك الطبيب قبل الانتهاء بأسبوع": "Expiry date in yyyy-MM-dd format — the Doctor alerts you a week before expiry", "تتحوّل العملية «قيد العمل» عند انتهاء النسخة": "Job becomes «In progress» when the backup finishes", "تثبيت": "Install", "تثبيت INF من مجلد Drivers": "Install INF from Drivers folder", "تثبيت البرامج (winget)": "Install programs (winget)", "تثبيت التعريف": "Install driver", "تثبيت المنفذ 5555": "Pin port 5555", "تثبيت تحديثات التعاريف": "Install driver updates", "تثبيت تعريف": "Install driver", "تثبيت دفعة واحدة بعد الفورمات · معرّفات winget موثّقة": "Install in one batch after format · documented winget IDs", "تثبيت كل البرامج": "Install all programs", "تثبيت مكتبات التشغيل": "Install runtime libraries", "تجهيز الكمبيوتر": "Prepare computer", "تجهيز ما قبل الفورمات": "Pre-format preparation", "تجهيز نسخة الفني (بعد الفورمات)": "Prepare technician build (after format)", "تحديث windows update": "Update windows update", "تحديث أو .NET فشل تثبيته. أصلح ملفات النظام ثم أعد المحاولة.": "Update or .NET failed to install. Repair system files and try again.", "تحديث الحالة": "Refresh status", "تحديث تعريفات الفيروسات": "Update virus definitions", "تحديث تلقائي أسبوعي": "Weekly auto-update", "تحديث سابق ناقص": "Previous update incomplete", "تحديث كل البرامج": "Update all programs", "تحديث ونسخ التعاريف": "Update and copy drivers", "تحديد الكل": "Select all", "تحذير": "Warning", "تحسين الأداء": "Performance optimization", "تحسين ويندوز 11": "Windows 11 optimization", "تحكّم بالجوال من الكمبيوتر": "Control phone from computer", "تحميل تعاريف الشركات (رسمي / موثّق)": "Download vendor drivers (official / verified)", "تدقيق أمني": "Security audit", "ترسل واتساب للزبون أن جهازه جاهز؟": "Send WhatsApp to the customer that their device is ready?", "ترقيع الأمان": "Security patching", "تركيب حارس MTP": "Install MTP guard", "تسليم للزبون": "Deliver to customer", "تسليم — الباقي على الزبون:": "Delivery — remaining due from customer:", "تشخيص USB": "USB diagnostics", "تشخيص USB وتنظيف الأشباح": "USB diagnostics and ghost cleanup", "تصدير CSV": "Export CSV", "تصدير نسخة جاهزة": "Export ready copy", "تصفير طابور الطباعة": "Clear print queue", "تصفير ويندوز أبديت": "Reset Windows Update", "تطبع إيصال الاستلام؟ (نسخة للمحل ونسخة للزبون)": "Print the receipt? (shop copy and customer copy)", "تعاريف الجوال": "Phone drivers", "تعاريف كل أوضاع الجوال — من الإنترنت": "Drivers for all phone modes — from the internet", "تعديل": "Edit", "تعديل العملية #": "Edit job #", "تعذّر الحفظ": "Save failed", "تعذّر الفتح": "Open failed", "تعذّر تشغيل المهمة": "Failed to run task", "تعذّر حفظ العملية": "Failed to save job", "تعذّر فتح التقرير": "Failed to open report", "تعذّر فتح واتساب": "Failed to open WhatsApp", "تعذّرت الطباعة": "Print failed", "تعريف": "Driver", "تعريف أو ملف نظام تالف.": "Corrupted driver or system file.", "تعريف تخزين (SATA/NVMe) قديم أو قرص SSD بفيرموير قديم.": "Outdated storage driver (SATA/NVMe) or SSD with old firmware.", "تعريف تلقائي عند التوصيل": "Auto driver on connect", "تعريف غير متوافق أوقف الترقية. حدّث التعاريف وافصل الأجهزة الزائدة.": "Incompatible driver stopped the upgrade. Update drivers and disconnect extra devices.", "تعريف لا يستجيب عند النوم/الاستيقاظ — غالباً شبكة أو كرت شاشة أو USB.": "Driver not responding on sleep/wake — usually network, graphics card, or USB.", "تعريف معطوب (شبكة غالباً).": "Faulty driver (usually network).", "تعريف من الإنترنت:": "Driver from the internet:", "تعريف من مجلدك ← التعريف الرسمي من مايكروسوفت ← تأكيد من مدير الأجهزة": "Driver from your folder ← official Microsoft driver ← confirm from Device Manager", "تفعيل الجهاز": "Activate device", "تفليش boot.img": "Flash boot.img", "تفليش recovery.img": "Flash recovery.img", "تقرير البطارية": "Battery report", "تقرير العتاد والتعاريف": "Hardware and drivers report", "تقرير تفصيلي بكل شيء": "Detailed report of everything", "تقرير محفوظ": "Saved report", "تلف في نظام الملفات أو ملف التثبيت.": "File system or installer file corruption.", "تلقائي — أي جهاز بيوصل معطوب بيتصلّح لحاله": "Automatic — any device that connects faulty gets fixed by itself", "تلقائياً": "Automatically", "تمام": "OK", "تمسح الرمز فقط — بدون IP ولا منفذ": "Scans the code only — no IP or port", "تنظيف + ضبط + توصيات": "Cleanup + tuning + recommendations", "تنظيف الفلاتر اليتيمة": "Clean orphaned filters", "تنظيف القرص (ويندوز)": "Disk cleanup (Windows)", "تنظيف بدء التشغيل": "Clean up startup", "تنظيف بطء ثقيل": "Heavy slowdown cleanup", "تنظيف فلاتر USB اليتيمة": "Clean orphaned USB filters", "تنظيف وتحسين": "Clean and optimize", "تنفيذ": "Execute", "تنفيذ المحدد": "Run selected", "تنقّل": "Navigation", "توصيات مبنية على جهازك": "Recommendations based on your device", "توقيع الزبون: ..................": "Customer signature: ..................", "توقيع المحل: ..................": "Shop signature: ..................", "تُحفظ في Backups\\\\Customer": "Saved in Backups\\\\Customer", "ث)": "s)", "ثانية": "second", "ثانية فقط": "Just a second", "ثبّت تعريف": "Install driver", "ثبّته من: البرامج ← «برامج الجوال»": "Install it from: Programs ← «Phone software»", "جاري الفحص…": "Scanning…", "جاري القراءة…": "Reading…", "جاري قراءة حالة الحماية…": "Reading protection status…", "جاري قراءة مدير الأجهزة…": "Reading Device Manager…", "جاهز": "Ready", "جاهز للاستلام": "Ready for pickup", "جاهز للتسليم": "Ready for delivery", "جاهز منذ": "Ready for", "جاهز ينتظر الزبون": "Ready, waiting for customer", "جاهز ✓": "Ready ✓", "جذر المحطة": "Station root", "جلب التعريف الناقص من الإنترنت": "Fetch missing driver from the internet", "جهاز": "Device", "جهاز معطوب:": "Faulty device:", "جهّز هالكمبيوتر": "Set up this computer", "جهّزني للفورمات": "Prepare me for format", "جوال اقترن سابقاً": "Previously paired phone", "جوال جديد (اقتران مرة واحدة)": "New phone (one-time pairing)", "جيب تعريفه من الإنترنت": "Get its driver from the internet", "حارس النسخة الاحتياطية": "Backup guard", "حالة الجهاز": "Device status", "حالة الجهاز عند الاستلام": "Device condition on receipt", "حذف Windows.old": "Delete Windows.old", "حرارة · ساعات · اهتراء": "Temperature · hours · wear", "حرج": "Critical", "حفظ التعديل": "Save changes", "حفظ التواريخ": "Save dates", "حفظ العملية": "Save job", "حفظ بيانات المحل": "Save shop data", "حل التوقيع الرقمي": "Digital signature solution", "حلول مجرّبة بالأداة والطريقة": "Solutions tested with tool and method", "حلول موثّقة بالأداة والطريقة والمخاطر — من أرشيف اليمان والمصادر": "Documented solutions with tool, method, and risks — from the ALYMAN archive and sources", "حلّال التعاريف": "Driver Solver", "حماية التعاريف · USB · Defender": "Driver protection · USB · Defender", "حماية العبث مفعّلة": "Tamper protection is on", "حُفظت": "Saved", "خدمات · USB · تعاريف عالقة": "Services · USB · stuck drivers", "خذ نسخة": "Take backup", "خذ نسخة الآن": "Take backup now", "خطأ أمان بالاتصال": "Connection security error", "خطأ إدخال/إخراج بالقرص": "Disk I/O error", "خطأ غير محدَّد": "Unspecified error", "خلّي أداة الفلاش جاهزة (Start) قبل توصيل الجوال": "Have the flash tool ready (Start) before connecting the phone", "خيارات الطاقة": "Power options", "دخل:": "Entered:", "دخول Fastboot": "Enter Fastboot", "دخول Recovery": "Enter Recovery", "درجة صحة + قائمة مشاكل مع زر إصلاح": "Health score + problem list with fix button", "درجة صحة الجهاز:": "Device health score:", "دليل تثبيت تعريف غير موقّع": "Unsigned driver installation guide", "ديون على الزبائن": "Customer debts", "رأي ثانٍ وحالات صعبة": "Second opinion and hard cases", "رام أو تعريف أو برنامج حماية.": "RAM, driver, or protection software.", "رام معطوبة أو تعريف أو برنامج يتعارض.": "Faulty RAM, driver, or conflicting software.", "رام معطوبة أو غير متوافقة. اختبر الرام.": "Faulty or incompatible RAM. Test the RAM.", "رجوع": "Back", "رجوع لنقطة قبل ظهور المشكلة": "Roll back to a point before the problem appeared", "رقم الهاتف": "Phone number", "رقم الهاتف غير صالح": "Invalid phone number", "رمز القفل": "Lock code", "رمز القفل ••••": "Lock code ••••", "رمز القفل:": "Lock code:", "رمز قفل الشاشة — اختياري (يظهر بنسخة المحل فقط ويُمسح تلقائياً عند التسليم)": "Screen lock code — optional (shown in the shop copy only and cleared automatically on delivery)", "رملي فاتح": "Light sand", "زبون": "Customer", "ساعه": "hour", "سجل Defender فارغ": "Defender log is empty", "سجل التهديدات": "Threat log", "سجل الحماية والحجر": "Protection and quarantine log", "سجل الزبائن": "Customer log", "سجل الموثوقية": "Reliability history", "سليم": "Healthy", "سيُثبَّت كل البرامج بكل المجموعات — قد يأخذ ساعة ويحتاج انترنت.": "All programs will be installed in all groups — may take an hour and needs internet.", "سيُحذف مجلد Windows.old نهائياً.\nبعدها لا يمكن الرجوع لنسخة ويندوز السابقة.": "The Windows.old folder will be permanently deleted.\nYou won't be able to roll back to the previous Windows version.", "سيُزال تعريف UsbDk الحالي بأمان (مع تنظيف الفلتر).\nبعدها: أعد التشغيل ← افتح Chimera كمسؤول ← Settings ← Drivers ← ثبّت UsbDk.": "The current UsbDk driver will be safely removed (with filter cleanup).\nThen: restart ← open Chimera as administrator ← Settings ← Drivers ← install UsbDk.", "سيُعاد تشغيل الكمبيوتر الآن إلى الخيارات المتقدمة.\nTroubleshoot ← Advanced options ← Startup Settings ← Restart ← 7": "The computer will now restart into Advanced options.\nTroubleshoot ← Advanced options ← Startup Settings ← Restart ← 7", "سيُعاد تشغيل الكمبيوتر الآن إلى الخيارات المتقدمة.\nTroubleshoot ← Advanced options ← Startup Settings ← Restart ← 7\n\nاحفظ شغلك أولاً.": "The computer will now restart into Advanced options.\nTroubleshoot ← Advanced options ← Startup Settings ← Restart ← 7\n\nSave your work first.", "سيُعاد ضبط إعدادات الشبكة (DNS و Winsock و TCP/IP).\nقد ينقطع الانترنت لحظات ويلزم إعادة تشغيل.": "Network settings will be reset (DNS, Winsock, and TCP/IP).\nInternet may drop briefly and a restart is required.", "سيُفلَّش القسم boot بالملف:\n{p}\n\nتأكد أن الملف لنفس الموديل والإصدار تماماً — ملف خاطئ قد يمنع الإقلاع.\nخذ نسخة احتياطية أولاً.": "The boot partition will be flashed with the file:\n{p}\n\nMake sure the file is for exactly the same model and version — a wrong file may prevent booting.\nTake a backup first.", "سيُفلَّش القسم recovery بالملف:\n{p}\n\nتأكد أن الملف لنفس الموديل تماماً.": "The recovery partition will be flashed with the file:\n{p}\n\nMake sure the file is for exactly the same model.", "سيُنفَّذ بالترتيب ثم يُعاد الفحص:": "Will run in order, then rescan:", "شاشة زرقاء: عملية نظام توقفت": "Blue screen: system process stopped", "شروط نسخة الزبون (كل سطر بند)": "Customer copy terms (one item per line)", "شغّل نقل الملفات من الكمبيوتر": "Enable file transfer from computer", "شكراً": "Thank you", "صارت «قيد العمل»": "Became «In progress»", "صحة الأقراص": "Disk health", "صحة الأقراص (SMART)": "Disk health (SMART)", "صحة تعاريف الجوال": "Phone driver health", "صدّر نسخة جاهزة لأي كمبيوتر": "Export a ready copy for any computer", "صفحة": "Page", "صلاحيات المسؤول": "Administrator rights", "صلاحيات ناقصة أو برنامج حماية يمنع العملية. شغّل كمسؤول، وعطّل الحماية الطرف الثالث مؤقتاً.": "Missing permissions or security software blocking the operation. Run as administrator and temporarily disable third-party protection.", "صلّحه": "Fix it", "صوت عند دخول الجوال وضع الفلاش": "Sound when the phone enters flash mode", "صيانة وتشخيص": "Maintenance and diagnostics", "صُدِّر": "Exported", "ضبط الجهاز لعمل الورشة والفلاش": "Set up device for shop work and flashing", "ضبط الوقت والتاريخ": "Set time and date", "ضع تعاريفك بالمجلد أولاً": "Put your drivers in the folder first", "ضع فيه التعاريف التي تنزّلها": "Put the drivers you download in it", "ضغطة وحدة: تعاريف الكمبيوتر من Windows Update · تعاريف الورشة بدون نت · الناقص من مكتبة مايكروسوفت · كل أوضاع الجوال · برامج الفني · إعدادات التفليش · فحص الفيروسات": "One click: computer drivers from Windows Update · shop drivers offline · missing ones from the Microsoft library · all phone modes · technician software · flashing settings · virus scan", "طابعه": "Printer", "عارض الأحداث": "Event Viewer", "عام": "General", "عام جداً: صلاحيات، ملف مقفول، أو مشاركة شبكة. جرّب كمسؤول وافحص ملفات النظام.": "Very general: permissions, locked file, or network share. Try as administrator and scan system files.", "عرض": "View", "عرض شاشة الجوال": "Show phone screen", "عطل": "Fault", "عطل عتاد: حرارة، فولتية، معالج أو رام.": "Hardware fault: temperature, voltage, processor, or RAM.", "علاج Code 19 / 31 / 39": "Fix Code 19 / 31 / 39", "عم صلّح:": "Fixing:", "عمر التعريفات": "Driver age", "عمليات هذا الشهر": "This month's jobs", "عملية جديدة": "New job", "عندما لا ينفع شيء": "When nothing works", "غير مُصرَّح": "Unauthorized", "فاتح": "Light", "فتح المجلد": "Open folder", "فتح الملف": "Open file", "فتح مجلد التعاريف": "Open drivers folder", "فتحه بالمفكرة": "Open in Notepad", "فحص 30 ثانية يعطيك الصورة كاملة": "A 30-second scan gives you the full picture", "فحص أمني سريع": "Quick security scan", "فحص الشبكة والوقت": "Network and time check", "فحص العلامات الصفراء": "Check yellow marks", "فحص الفلاشات": "Scan flash drives", "فحص الفيروسات": "Virus scan", "فحص الفيروسات الكامل": "Full virus scan", "فحص خارج ويندوز": "Scan outside Windows", "فحص سريع": "Quick scan", "فحص سريع · كامل · فلاشات": "Quick · full · flash drives", "فحص سريع صحه": "Quick health scan", "فحص شامل للجهاز": "Full device scan", "فحص كامل": "Full scan", "فحص مجلد محدّد": "Scan a specific folder", "فحص مستقل للعائلات الخبيثة المنتشرة": "Standalone scan for widespread malware families", "فحوصات شاملة": "Comprehensive checks", "فحوصات مركّزة": "Focused checks", "فشل التثبيت": "Installation failed", "فشل تثبيت التحديث": "Update installation failed", "فشل ترقية ويندوز بسبب تعريف": "Windows upgrade failed due to a driver", "فشل تنزيل التحديث": "Update download failed", "فك بوتلودر رسمي": "Official bootloader unlock", "فلاشه فيروس": "Virus flash drive", "فلترة التعاريف المتضاربة والأجهزة الشبح": "Filter conflicting drivers and ghost devices", "فيروزي داكن": "Dark turquoise", "فيروس": "Virus", "فيروس virus": "Virus virus", "فيروس سجل": "Registry virus", "فُتح بالمتصفح": "Opened in browser", "فُتح واتساب": "WhatsApp opened", "فُتح:": "Opened:", "قبل أي تغيير كبير": "Before any major change", "قبل الفحص": "Before scan", "قبل الفورمات — مع فحص سلامة كل ملف": "Before format — with integrity check of every file", "قراءة الجهاز": "Read device", "قراءة الجوال": "Read phone", "قراءة جوال": "Read phone", "قرص أو فلاشة أو كابل يتلف. افحص SMART فوراً.": "Disk, flash drive, or cable is failing. Check SMART immediately.", "قسم النظام المحجوز ممتلئ أو لا اتصال بخوادم التحديث.": "System reserved partition is full or no connection to update servers.", "قطع الاتصالات اللاسلكية": "Disable wireless connections", "قفل الحزم الحسّاسة": "Lock sensitive packages", "قيد الإصلاح الآن": "Being fixed now", "قيد العمل": "In progress", "قُرئ الجهاز": "Device read", "كاش التحديث تالف.": "Corrupted update cache.", "كاشف وضع الفلاش": "Flash mode detector", "كل الأقراص الخارجية الموصولة": "All connected external disks", "كل الأقراص — ساعة أو أكثر": "All disks — an hour or more", "كل الأوضاع اللي بالمكتبة": "All modes in the library", "كل الأوضاع لكل الشرائح": "All modes for all chipsets", "كل العمليات": "All jobs", "كل الماركات + Recovery Sideload": "All brands + Recovery Sideload", "كل المجموعات دفعة واحدة": "All groups in one batch", "كل تقارير الفحص والإصلاح — من الأحدث": "All scan and fix reports — newest first", "كل جهاز عليه علامة صفراء: معنى الكود بالعربي + زر الحل المناسب له": "Every device with a yellow mark: the meaning of the code in Arabic + the right fix button", "كل خيارات الوحدة": "All module options", "كل علامة صفراء مع سببها وحلّها": "Every yellow mark with its cause and fix", "كل فحص يكتب تقريراً يُحفظ في «التقارير»، والنتيجة الحيّة تظهر بالشريط السفلي": "Every scan writes a report saved in «Reports», and the live result appears in the bottom bar", "كل ما فُحص سليم وجاهز للشغل.": "Everything scanned is healthy and ready for work.", "كل ملفات التعريف بالمجلد": "All driver files in the folder", "كمبيوتر جديد — أول تشغيل للأداة هون (": "New computer — first run of the tool here (", "كهرماني": "Amber", "كود خطأ": "Error code", "لأي جوال أو قطعة — مكتبة تعاريف مايكروسوفت الرسمية، موقّع ومطابق لرقم الجهاز": "For any phone or part — official Microsoft driver library, signed and matched to the device ID", "لا توجد تقارير بعد — شغّل أي فحص": "No reports yet — run any scan", "لا توجد عمليات": "No jobs", "لا توجد مساحة كافية": "Not enough space", "لا توجد نسخة احتياطية لهذا الجهاز": "No backup for this device", "لا توجد نسخة احتياطية — يسألك الحارس عند الحفظ": "No backup — the guard will ask you on save", "لا شيء حرج. الملاحظات الصفراء ترفع الأداء والثبات.": "Nothing critical. The yellow notes improve performance and stability.", "لا نتائج": "No results", "لا نتائج — جرّب كلمة أخرى": "No results — try another word", "لا يمكن الاتصال بالخادم": "Cannot connect to the server", "لا يوجد": "None", "لا يوجد أي جهاز فيه مشكلة تعريف": "No device has a driver problem", "لا يوجد برنامج حماية فعّال": "No active protection software", "لا يوجد تهديدات مسجّلة": "No threats recorded", "لا يوجد جهاز عبر ADB": "No device via ADB", "لا يوجد جوال أو دونغل متصل": "No phone or dongle connected", "لا يوجد ما يُصدَّر": "Nothing to export", "لا — شغّل كمسؤول": "No — run as administrator", "لا — يبقى ديناً": "No — stays as debt", "لتثبيت تعريف غير موقّع (Code 52)": "To install an unsigned driver (Code 52)", "لتعطيل فرض توقيع التعاريف (خيار 7)": "To disable driver signature enforcement (option 7)", "لثقتك بنا.": "For your trust in us.", "لفيروس يرجع بعد كل تنظيف — يعيد التشغيل": "For a virus that returns after every cleanup — restarts it", "لقطة شاشة": "Screenshot", "للابتوبات — نسبة الاهتراء": "For laptops — wear level", "للتحديثات العالقة أو الفاشلة": "For stuck or failed updates", "للطابعة العالقة": "For a stuck printer", "لم يُجرَ فحص سريع": "No quick scan was run", "لم يُجرَ فحص كامل": "No full scan was run", "لم يُقرأ جوال بعد — اضغط «قراءة الجهاز»": "No phone read yet — press «Read device»", "لو الجوال على «شحن فقط» أو مقفول — عن طريق ADB": "If the phone is on «charge only» or locked — via ADB", "لون الواجهة": "Interface color", "ليظهر معناه وحلّه فوراً.": "To show its meaning and fix instantly.", "ما اخترت شي": "You didn't choose anything", "ما المثبّت وما الناقص لكل شركة — وزر تثبيت جنب كل ناقص": "What's installed and what's missing for each vendor — with an install button next to each missing item", "ما تم عمله": "What was done", "متابعة": "Continue", "متصفحات · ضغط · ريموت · حرق USB": "Browsers · Compression · Remote · USB burning", "متوسط": "Medium", "متى بدأ العطل وماذا تغيّر يومها": "When the fault started and what changed that day", "مثلاً مجلد التنزيلات أو فيرموير": "For example the Downloads folder or firmware", "مجلد التحديث تالف. صفّر ويندوز أبديت.": "Update folder is corrupted. Reset Windows Update.", "مجلد التقارير": "Reports folder", "مجلد المحطة": "Station folder", "مجلد النسخ الاحتياطية": "Backups folder", "محدد": "Selected", "محرر الريجستري": "Registry Editor", "مخزن المكوّنات تالف": "Component store is corrupted", "مخزن المكوّنات فيه حزمة مفقودة.": "Component store has a missing package.", "مدير الأجهزة": "Device Manager", "مدير الأجهزة نظيف": "Device Manager is clean", "مدير الأجهزة — Code": "Device Manager — Code", "مدير المهام": "Task Manager", "مرآة الشاشة (Scrcpy)": "Screen mirror (Scrcpy)", "مراقب المنافذ الحي": "Live port monitor", "مراقب الموارد": "Resource Monitor", "مرجع الأعطال": "Fault reference", "مرحباً": "Hello", "مسدَّد": "Paid", "مش هلّق": "Not now", "مشكلة تحتاج حلاً الآن": "Problem that needs a fix now", "معامل غير صحيح": "Incorrect parameter", "معروف بأرشيف المحل": "Known in shop archive", "معظم الإصلاحات لن تعمل — أغلقها وشغّلها من ALYMAN.bat": "Most fixes won't work — close it and run it from ALYMAN.bat", "معلومات Fastboot": "Fastboot info", "معلومات المحطة": "Station info", "معلومات النظام": "System information", "معلومة": "Info", "مفلتر — يحمي تعاريف الجوال": "Filtered — protects phone drivers", "مكتبات VC++ / DirectX ناقصة أو خلط 32/64 بت.": "VC++ / DirectX libraries missing or 32/64-bit mix.", "مكتبات التشغيل": "Runtime libraries", "مكتبة تالفة أو برنامج حماية يحقن DLL.": "Corrupted library or protection software injecting a DLL.", "ملاحظة الورشة": "Shop note", "ملاحظة تقنية": "Technical note", "ملاحظة للتحسين": "Optimization note", "ملف hosts": "hosts file", "ملف إقلاع مفقود": "Boot file missing", "ملف الإقلاع BCD تالف": "BCD boot file corrupted", "ملف مصاب موجود على الجهاز": "Infected file found on the device", "ملف نظام تالف أو قرص يتلف.": "Corrupted system file or failing disk.", "ملفات الأداة": "Tool files", "ملفات المصدر غير موجودة": "Source files not found", "ملفات تحديث ناقصة أو مسار خاطئ. صفّر ويندوز أبديت.": "Update files missing or wrong path. Reset Windows Update.", "ملفات نظام تالفة أو تحديث فاشل.": "Corrupted system files or failed update.", "ملفات نظام لازمة للتحديث تالفة.": "System files required for the update are corrupted.", "من": "From", "من 100": "out of 100", "من Windows Update — بعد البحث": "From Windows Update — after search", "من الاستلام إلى التسليم — إيصال مطبوع، واتساب، وضمان": "From receipt to delivery — printed receipt, WhatsApp, and warranty", "منافذ COM شبح · هابات": "Ghost COM ports · hubs", "منتهٍ": "Expired", "منفذ": "Port", "موديل الجهاز": "Device model", "موصول الآن": "Connected now", "ميت مود · BROM · META · EDL 9008 · SPD · ADB · Fastboot · Odin — موقّعة ومطابقة": "Dead mode · BROM · META · EDL 9008 · SPD · ADB · Fastboot · Odin — signed and matched", "ميزات ويندوز": "Windows features", "مُسلَّم": "Delivered", "ن": "N", "نافذة لمراقبة ثبات الانترنت": "A window to monitor internet stability", "نت انترنت": "Net internet", "نت واي فاي": "Net Wi-Fi", "نسخ": "Copy", "نسخ الحل": "Copy solution", "نسخ المعرّف": "Copy ID", "نسخ كل التعاريف": "Copy all drivers", "نسخة احتياطية ·": "Backup ·", "نسخة احتياطية للزبون": "Customer backup", "نسخة الزبون": "Customer copy", "نسخة الفني": "Technician build", "نسخة المحل": "Shop copy", "نعم": "Yes", "نعم — سجّل مسدَّد": "Yes — record as paid", "نفّذ": "Run", "نُسخ": "Copied", "ه": "H", "هابات · طاقة · أشباح": "Hubs · Power · Ghosts", "هارد ssd": "SSD hard drive", "هل الأداة والورشة جاهزتان للعمل؟": "Are the tool and shop ready for work?", "هل دفع الزبون الباقي؟": "Did the customer pay the remainder?", "هوية الجهاز + NVRAM/EFS إن وُجد روت": "Device identity + NVRAM/EFS if rooted", "واتساب": "WhatsApp", "وافق على «السماح بتصحيح USB» على شاشة الجوال": "Accept «Allow USB debugging» on the phone screen", "وصّل الجوال بأي وضع (BROM · Preloader · EDL 9008 · Download · Fastboot · ADB) — يظهر هنا فوراً مع المنفذ وحالة التعريف، وتسمع تنبيهاً.": "Connect the phone in any mode (BROM · Preloader · EDL 9008 · Download · Fastboot · ADB) — it appears here instantly with the port and driver status, and you hear an alert.", "وصّل الجوال وفعّل «تصحيح USB» ثم اضغط قراءة الجهاز": "Connect the phone and enable «USB debugging», then press Read device", "وصّل الجوال وفعّل تصحيح USB": "Connect the phone and enable USB debugging", "وصّل الجوال ومكّن تصحيح USB من خيارات المطوّر": "Connect the phone and enable USB debugging from Developer options", "وضع SATA تغيّر (AHCI/RAID) أو تعريف التخزين ناقص أو القرص يتلف.": "SATA mode changed (AHCI/RAID), storage driver missing, or disk failing.", "ويندوز أبديت لا يتصل": "Windows Update won't connect", "ي": "Y", "يبقى": "Remaining", "يبقى الاتصال حتى إعادة تشغيل الجوال": "Connection stays until the phone restarts", "يتحدّث لحاله": "Updates itself", "يتحقق من البوتلودر أولاً": "Checks the bootloader first", "يجد الجوال لوحده، تكتب الرمز فقط": "Finds the phone itself, you only type the code", "يجد السبب ويزيله + تقرير": "Finds the cause and removes it + report", "يحتاج إعادة تشغيل": "Needs restart", "يحتاج انتباهك": "Needs your attention", "يحل العلامة الصفراء ويركّب الحارس": "Fixes the yellow mark and installs the guard", "يدوي": "Manual", "يراقب دائماً": "Always monitoring", "يزيل النسخة الغريبة بأمان": "Safely removes the foreign copy", "يفتح صفحة الراوتر تلقائياً": "Opens the router page automatically", "يفحص الآن": "Scanning now", "يفحص…": "Scanning…", "يمنع توقف كل المنافذ (Code 19 / 39)": "Prevents all ports from stopping (Code 19 / 39)", "يمنع فشل تراخيص الأدوات": "Prevents tool license failures", "يوفّر مساحة بعد الترقية": "Frees space after upgrade", "يوقف تشغيل المتصفحات التلقائي": "Stops browsers from auto-starting", "يوم": "day", "يوم لغاية": "days until", "يوم من يوم الاستلام": "days since receipt", "يوم من يوم التسليم": "days since delivery", "يوم ولم يُستلم — ذكّر الزبون": "days and not picked up — remind the customer", "يُحدَّث…": "Updating…", "يُحل من BIOS": "Fix from BIOS", "يُحمَّل…": "Loading…", "يُصلح من بيئة الاسترداد: bootrec /rebuildbcd.": "Fix from the recovery environment: bootrec /rebuildbcd.", "— المتبقّي:": "— Remaining:", "— تنفيذ المحدد (": "— Run selected (", "— رقم الإيصال #": "— Receipt #", "— طلب الإيقاف —": "— Stop requested —", "— مسدَّد": "— Paid", "— منفذ COM جاهز": "— COM port ready", "… الملف أطول — افتحه كاملاً من «فتح الملف»": "… File is longer — open it fully via «Open file»", "▲ دخل": "▲ Connected", "▼ انفصل:": "▼ Disconnected:", "▼ خرج": "▼ Left", "✂ قص هنا": "✂ Cut here", "✔ مأخوذة:": "✔ Taken:", "اللغة": "Language", "نوع الخط": "Font", "حجم الخط والواجهة": "Text & interface size", "Cairo · Tajawal · Noto Naskh · IBM Plex بتنزل من الإنترنت أول مرة — بدون نت بيرجع للخط الأساسي": "Cairo · Tajawal · Noto Naskh · IBM Plex download the first time — offline, the default font is used", "المظهر: ": "Theme: ", "أعد المحاولة": "Retry", "إيقاف": "Stop", "ابحث عن إجراء · عطل · كود خطأ…": "Search an action · fault · error code…", "المحرك توقّف أو أُغلق. أغلق هذه النافذة وشغّل ALYMAN من جديد.": "The engine stopped or was closed. Close this window and start ALYMAN again.", "انقطع الاتصال بمحرك الأداة": "Lost connection to the tool engine", "محطة فني السوفتوير": "Software technician station"};

const FONTS = [
  ['segoe', 'Segoe UI', '"Segoe UI Variable Text","Segoe UI",Tahoma,"Noto Sans Arabic",sans-serif'],
  ['dubai', 'Dubai', 'Dubai,"Segoe UI",Tahoma,sans-serif'],
  ['tahoma', 'Tahoma', 'Tahoma,"Segoe UI",sans-serif'],
  ['cairo', 'Cairo', 'Cairo,"Segoe UI",Tahoma,sans-serif', 'Cairo:wght@400;600;700'],
  ['tajawal', 'Tajawal', 'Tajawal,"Segoe UI",Tahoma,sans-serif', 'Tajawal:wght@400;500;700'],
  ['naskh', 'Noto Naskh', '"Noto Naskh Arabic","Segoe UI",Tahoma,serif', 'Noto+Naskh+Arabic:wght@400;600;700'],
  ['ibm', 'IBM Plex Arabic', '"IBM Plex Sans Arabic","Segoe UI",Tahoma,sans-serif', 'IBM+Plex+Sans+Arabic:wght@400;500;700']
];
function loadFontCss(f) {      // web fonts load when online; offline the next font in the stack is used
  if (!f[3] || document.getElementById('gf-' + f[0])) return;
  const l = document.createElement('link'); l.id = 'gf-' + f[0]; l.rel = 'stylesheet';
  l.href = 'https://fonts.googleapis.com/css2?family=' + f[3] + '&display=swap'; document.head.appendChild(l);
}
function setFont(k) {
  const f = FONTS.find(x => x[0] === k) || FONTS[0];
  loadFontCss(f);
  document.documentElement.style.setProperty('--font', f[2]);
}
function setScale(s) { s = Math.max(80, Math.min(140, +s || 100)); document.body.style.zoom = (s / 100).toString(); return s; }
// English: translate every text node and label as it appears (the engine's live log stays as the engine writes it)
let _i18nObs = null;
function trNode(n) {
  if (n.nodeType === 3) { const t = n.nodeValue, k = t.trim(); if (k && I18N_EN[k]) n.nodeValue = t.replace(k, I18N_EN[k]); return; }
  if (n.nodeType !== 1 || n.closest && n.closest('#log,.nolang')) return;
  for (const a of ['placeholder', 'title', 'aria-label']) { const v = n.getAttribute && n.getAttribute(a); if (v && I18N_EN[v.trim()]) n.setAttribute(a, I18N_EN[v.trim()]); }
  if (n.tagName === 'INPUT' && (n.type === 'button' || n.type === 'submit') && I18N_EN[n.value]) n.value = I18N_EN[n.value];
  const w = document.createTreeWalker(n, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT);
  let c; while ((c = w.nextNode())) { if (c.nodeType === 3) { const t = c.nodeValue, k = t.trim(); if (k && I18N_EN[k]) c.nodeValue = t.replace(k, I18N_EN[k]); } else if (c.id !== 'log') { for (const a of ['placeholder', 'title']) { const v = c.getAttribute(a); if (v && I18N_EN[v.trim()]) c.setAttribute(a, I18N_EN[v.trim()]); } } }
}
function setLang(l) {
  const en = l === 'en';
  document.documentElement.lang = en ? 'en' : 'ar'; document.documentElement.dir = en ? 'ltr' : 'rtl';
  if (_i18nObs) { _i18nObs.disconnect(); _i18nObs = null; }
  if (!en) return;
  trNode(document.body);
  _i18nObs = new MutationObserver(ms => { for (const m of ms) { if (m.type === 'characterData') trNode(m.target); else m.addedNodes.forEach(trNode); } });
  _i18nObs.observe(document.body, { childList: true, subtree: true, characterData: true });
}
function L(ar, enTxt) { return (S.cfg && S.cfg.lang === 'en') ? enTxt : ar; }

'use strict';
/* ALYMAN TECH v10 — window logic. Talks to the local engine over 127.0.0.1 only. */
const $ = (s, r) => (r || document).querySelector(s);
const $$ = (s, r) => Array.from((r || document).querySelectorAll(s));
const esc = s => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
const num = v => { const n = parseFloat(String(v == null ? '' : v).replace(/[^\d.\-]/g, '')); return isFinite(n) ? n : 0; };
const norm = s => String(s || '').toLowerCase().replace(/[ً-ْـ]/g, '').replace(/[أإآ]/g, 'ا').replace(/ى/g, 'ي').replace(/ة/g, 'ه').replace(/\s+/g, ' ').trim();

const ICONS = {
  pulse: '<path d="M22 12h-4l-3 9L9 3l-3 9H2"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m21 21-4.3-4.3"/>',
  monitor: '<rect x="2" y="3" width="20" height="14" rx="2"/><path d="M8 21h8M12 17v4"/>',
  wrench: '<path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/>',
  zap: '<path d="M13 2 3 14h9l-1 8 10-12h-9l1-8z"/>',
  package: '<path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"/><path d="M3.27 6.96 12 12.01l8.73-5.05M12 22.08V12"/>',
  cpu: '<rect x="4" y="4" width="16" height="16" rx="2"/><rect x="9" y="9" width="6" height="6"/><path d="M9 1v3M15 1v3M9 20v3M15 20v3M20 9h3M20 14h3M1 9h3M1 14h3"/>',
  shield: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>',
  shieldok: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/><path d="m9 12 2 2 4-4"/>',
  phone: '<rect x="5" y="2" width="14" height="20" rx="2.5"/><path d="M12 18h.01"/>',
  usb: '<path d="M12 22v-5M9 8V2M15 8V2M18 8v5a4 4 0 0 1-4 4h-4a4 4 0 0 1-4-4V8z"/>',
  wifi: '<path d="M5 12.55a11 11 0 0 1 14.08 0M1.42 9a16 16 0 0 1 21.16 0M8.53 16.11a6 6 0 0 1 6.95 0M12 20h.01"/>',
  book: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20"/><path d="M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2z"/>',
  clipboard: '<path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/>',
  file: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6M16 13H8M16 17H8"/>',
  gear: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 0 1 0 2.83 2 2 0 0 1-2.83 0l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-2 2 2 2 0 0 1-2-2v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 0 1-2.83 0 2 2 0 0 1 0-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1-2-2 2 2 0 0 1 2-2h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 0 1 0-2.83 2 2 0 0 1 2.83 0l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 2-2 2 2 0 0 1 2 2v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 0 1 2.83 0 2 2 0 0 1 0 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 2 2 2 2 0 0 1-2 2h-.09a1.65 1.65 0 0 0-1.51 1z"/>',
  check: '<path d="M20 6 9 17l-5-5"/>',
  alert: '<path d="M10.29 3.86 1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z"/><path d="M12 9v4M12 17h.01"/>',
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  info: '<circle cx="12" cy="12" r="10"/><path d="M12 16v-4M12 8h.01"/>',
  play: '<path d="M6 4l13 8-13 8V4z"/>',
  stop: '<rect x="5" y="5" width="14" height="14" rx="2"/>',
  copy: '<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
  trash: '<path d="M3 6h18M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
  up: '<path d="m18 15-6-6-6 6"/>', down: '<path d="m6 9 6 6 6-6"/>',
  sun: '<circle cx="12" cy="12" r="5"/><path d="M12 1v2M12 21v2M4.22 4.22l1.42 1.42M18.36 18.36l1.42 1.42M1 12h2M21 12h2M4.22 19.78l1.42-1.42M18.36 5.64l1.42-1.42"/>',
  moon: '<path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/>',
  printer: '<path d="M6 9V2h12v7M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2"/><rect x="6" y="14" width="12" height="8"/>',
  msg: '<path d="M21 11.5a8.38 8.38 0 0 1-.9 3.8 8.5 8.5 0 0 1-7.6 4.7 8.38 8.38 0 0 1-3.8-.9L3 21l1.9-5.7a8.38 8.38 0 0 1-.9-3.8 8.5 8.5 0 0 1 4.7-7.6 8.38 8.38 0 0 1 3.8-.9h.5a8.48 8.48 0 0 1 8 8v.5z"/>',
  edit: '<path d="M11 4H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7"/><path d="M18.5 2.5a2.121 2.121 0 0 1 3 3L12 15l-4 1 1-4 9.5-9.5z"/>',
  folder: '<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>',
  refresh: '<path d="M23 4v6h-6M1 20v-6h6"/><path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15"/>',
  ext: '<path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6M15 3h6v6M10 14 21 3"/>',
  lock: '<rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
  spark: '<path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9z"/><path d="M19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z"/>',
  hdd: '<path d="M22 12H2M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11zM6 16h.01M10 16h.01"/>',
  globe: '<circle cx="12" cy="12" r="10"/><path d="M2 12h20M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"/>',
  battery: '<rect x="1" y="6" width="18" height="12" rx="2"/><path d="M23 13v-2"/>',
  clock: '<circle cx="12" cy="12" r="10"/><path d="M12 6v6l4 2"/>',
  download: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5 5-5M12 15V3"/>',
  camera: '<path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/>',
  power: '<path d="M18.36 6.64a9 9 0 1 1-12.73 0M12 2v10"/>',
  list: '<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>',
  eye: '<path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  minus: '<path d="M5 12h14"/>',
  terminal: '<path d="m4 17 6-6-6-6M12 19h8"/>',
  save: '<path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z"/><path d="M17 21v-8H7v8M7 3v5h8"/>',
  layers: '<path d="M12 2 2 7l10 5 10-5-10-5zM2 17l10 5 10-5M2 12l10 5 10-5"/>',
  bug: '<rect x="8" y="6" width="8" height="14" rx="4"/><path d="M19 7l-3 2M5 7l3 2M19 19l-3-2M5 19l3-2M20 13h-4M4 13h4M10 4l1 2M14 4l-1 2"/>',
  key: '<path d="M21 2l-2 2m-7.61 7.61a5.5 5.5 0 1 1-7.78 7.78 5.5 5.5 0 0 1 7.78-7.78zm0 0L15.5 7.5m0 0 3 3L22 7l-3-3m-3.5 3.5L19 4"/>',
  box: '<rect x="3" y="3" width="18" height="18" rx="3"/><path d="M3 9h18M9 21V9"/>'
};
const ic = n => '<svg class="ic" viewBox="0 0 24 24" aria-hidden="true">' + (ICONS[n] || ICONS.info) + '</svg>';

const S = { key: '', boot: null, cfg: {}, jobs: [], fault: { pc: [], phone: [], devices: [], drivers: [] }, kb: null, page: 'home', seq: 0, queue: [], busy: false,
  doctor: null, hist: [], status: [], devices: [], av: null, devprob: null, selfcheck: null, card: null, drvhealth: null, lastBackup: null, pendingBackupJob: null,
  usbLog: [], fails: 0, started: {}, reports: null, jobTab: 'board', jobQ: '', refTab: 'phone', refQ: '' };

/* ---------- transport ---------- */
async function api(path, body) {
  const opt = { method: body === undefined ? 'GET' : 'POST', headers: { 'X-Alyman': S.key }, cache: 'no-store' };
  if (body !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
  const r = await fetch(path, opt);
  if (!r.ok) throw new Error('HTTP ' + r.status);
  return r.json();
}
const bg = k => api('/api/bg', { k }).catch(() => { });
function run(k, a, title) {
  return api('/api/run', { k, a: a || '', t: title || k }).then(() => { if (k !== 'doctor') openDock(); }).catch(e => toast('تعذّر تشغيل المهمة', String(e.message || e), 'bad'));
}
async function pollLoop() {
  for (;;) {
    try {
      const r = await api('/api/ev?since=' + S.seq);
      S.fails = 0; $('#offline').classList.remove('on'); $('#conn').classList.remove('off');
      for (const it of r.items) { S.seq = it.s; try { onEvent(it); } catch (e) { console.error(e); } }
    } catch (e) {
      S.fails++;
      if (S.fails >= 2) $('#conn').classList.add('off');
      if (S.fails >= 6) $('#offline').classList.add('on');
      await sleep(900);
    }
  }
}

/* ---------- events from the engine ---------- */
function onEvent(it) {
  const d = it.d;
  switch (it.k) {
    case 'line': logLine(it.t, it.l); break;
    case 'prog': $('#prog').textContent = d || ''; break;
    case 'busy': S.busy = !!d; paintDock(); break;
    case 'task': S.queue.push(d); S.busy = true; paintDock(); if (d.k === 'doctor' && S.page === 'home') show('home'); break;
    case 'done':
      S.queue.shift(); S.busy = S.queue.length > 0; $('#prog').textContent = ''; paintDock();
      if (S.page === 'home') bg('status');
      if (d === 'doctor' && S.page === 'home' && !S.queue.some(q => q.k === 'doctor')) show('home');
      break;
    case 'doctor': S.doctor = d; S.hist.push({ d: d.when, s: d.score }); navBadges();
      toast('انتهى فحص الطبيب', 'درجة صحة الجهاز: ' + d.score + ' / 100', d.score >= 85 ? 'ok' : d.score >= 60 ? 'warn' : 'bad'); break;
    case 'status': S.status = d || []; if (S.page === 'home') paintHomeSide(); break;
    case 'devices': S.devices = d || []; paintLive(); if (S.page === 'home') paintHomeSide(); if (S.page === 'ph_card') paintModes(); break;
    case 'av': S.av = d; navBadges(); if (S.page === 'sec') show('sec'); break;
    case 'devprob': S.devprob = d || []; navBadges(); if (S.page === 'pc_drv') show('pc_drv'); break;
    case 'selfcheck': S.selfcheck = d || []; if (S.page === 'selfcheck') show('selfcheck'); break;
    case 'drvhealth': S.drvhealth = d || []; if (S.page === 'ph_drv') show('ph_drv'); break;
    case 'devcard': S.card = d; if (S.page === 'ph_card') show('ph_card'); else if (d && d.state === 'ok') toast('قُرئ الجهاز', (d.market || d.name || d.model || ''), 'ok', { label: 'بطاقة الجهاز', fn: () => show('ph_card') }); prefillFromCard(); break;
    case 'backup': onBackup(d); break;
    case 'usbev': onUsb(d); break;
    case 'heal': if (d.fixed) { toast('انربط فوراً: ' + (d.name || 'منفذ'), (d.mode || '') + ' — منفذ COM جاهز', 'ok'); break; } toast((S.cfg.autoheal !== false ? 'عم صلّح: ' : 'جهاز معطوب: ') + (d.name || 'جهاز'), 'Code ' + d.code + (d.mode ? ' · ' + d.mode : ''), 'warn', S.cfg.autoheal === false ? { label: 'صلّحه', fn: () => run('devheal', d.id, 'إصلاح: ' + (d.name || '')) } : null); break;
    case 'report': toast('تقرير محفوظ', String(d || '').split(/[\\/]/).pop(), 'acc', { label: 'عرض', fn: () => { S.openReport = String(d || '').split(/[\\/]/).pop(); show('reports'); } }); S.reports = null; break;
    case 'kb': S.kb = d; break;
    case 'jobs': S.jobs = d || []; navBadges(); if (S.page === 'jobs') show('jobs'); break;
    case 'job': upsertJob(d); break;
    case 'pick': openPick(d); break;
    case 'stopped': S.queue = S.queue.slice(0, 1); paintDock(); break;
  }
}
function onUsb(d) {
  S.usbLog.unshift(d); if (S.usbLog.length > 12) S.usbLog.pop();
  if (d.ev === 'in') {
    const sub = (d.com ? d.com + '  ·  ' : '') + (d.ok ? 'التعريف محمَّل ✔' : 'التعريف ناقص (Code ' + d.code + ')');
    logLine(d.t + '  ▲ ' + d.mode + '   ·   ' + sub, d.ok ? 'ok' : 'err');
    toast('دخل: ' + d.mode, sub, d.ok ? 'ok' : 'bad', (!d.ok && d.fam) ? { label: 'ثبّت تعريف ' + (d.hint || ''), fn: () => run('drvfix', d.fam, 'تثبيت تعريف ' + (d.hint || d.fam)) } : null, 9000);
  } else {
    logLine(d.t + '  ▼ انفصل: ' + d.mode + (d.sec >= 0 ? '   بعد ' + d.sec + ' ثانية' : ''), 'warn');
    if (d.sec >= 0 && d.sec < 5 && /Preloader|BROM/.test(d.mode)) toast('الوضع ظهر ' + d.sec + ' ثانية فقط', 'خلّي أداة الفلاش جاهزة (Start) قبل توصيل الجوال', 'warn', null, 8000);
  }
  if (S.page === 'ph_card') paintModes();
}

/* ---------- console dock ---------- */
function logLine(t, l) {
  const log = $('#log'); const near = log.scrollHeight - log.scrollTop - log.clientHeight < 60;
  const div = document.createElement('div'); div.className = l || 'i'; div.textContent = t == null ? '' : t; log.appendChild(div);
  while (log.childElementCount > 1600) log.removeChild(log.firstChild);
  if (near) log.scrollTop = log.scrollHeight;
  if (t && String(t).trim()) $('#last').textContent = String(t).trim().slice(0, 140);
}
function paintDock() {
  const cur = S.queue[0];
  $('#dspin').style.display = S.busy ? '' : 'none';
  $('#dtitle').textContent = cur ? cur.t + (S.queue.length > 1 ? '   (+' + (S.queue.length - 1) + ' بالطابور)' : '') : 'جاهز';
  $('#pbar').classList.toggle('on', S.busy);
  $('#bstop').style.display = S.busy ? '' : 'none';
  $('#last').style.display = S.busy ? 'none' : '';
  $('#prog').style.display = S.busy ? '' : 'none';
  document.title = (S.busy && cur ? '⏳ ' + cur.t + ' — ' : '') + 'ALYMAN TECH';
}
function openDock() { $('#dock').classList.add('open'); const l = $('#log'); setTimeout(() => { l.scrollTop = l.scrollHeight; }, 200); }
function toggleDock() { const d = $('#dock'); if (!d.classList.contains('open')) d.classList.add('open'); else if (!d.classList.contains('tall')) d.classList.add('tall'); else d.classList.remove('open', 'tall'); }

/* ---------- toasts / modals ---------- */
function toast(title, sub, kind, action, ms) {
  const t = document.createElement('div'); t.className = 'toast ' + (kind || '');
  t.innerHTML = '<div class="grow"><b>' + esc(title) + '</b>' + (sub ? '<small>' + esc(sub) + '</small>' : '') + '</div>';
  if (action) { const b = document.createElement('button'); b.className = 'btn sm soft'; b.textContent = action.label; b.onclick = () => { t.remove(); action.fn(); }; t.appendChild(b); }
  const x = document.createElement('button'); x.className = 'iconbtn'; x.style.cssText = 'width:24px;height:24px'; x.innerHTML = ic('x'); x.onclick = () => t.remove(); t.appendChild(x);
  $('#toasts').appendChild(t); while ($('#toasts').childElementCount > 4) $('#toasts').firstChild.remove();
  setTimeout(() => t.remove(), ms || 5200);
}
function modal(o) {
  // o: { title, text | html, buttons:[{label, kind, value}], wide, icon }
  return new Promise(res => {
    const ov = document.createElement('div'); ov.className = 'ov';
    const m = document.createElement('div'); m.className = 'modal' + (o.wide ? ' wide' : '');
    m.innerHTML = '<div class="mh">' + (o.icon ? ic(o.icon) : '') + '<span>' + esc(o.title || '') + '</span></div><div class="mb' + (o.html ? ' form' : '') + '"></div><div class="mf"></div>';
    if (o.html) $('.mb', m).innerHTML = o.html; else $('.mb', m).textContent = o.text || '';
    const close = v => { ov.remove(); document.removeEventListener('keydown', onKey, true); res(v); };
    const onKey = e => { if (e.key === 'Escape') { e.stopPropagation(); close(null); } };
    (o.buttons || [{ label: 'تمام', kind: 'pri', value: true }]).forEach(b => {
      const el = document.createElement('button'); el.className = 'btn ' + (b.kind || ''); el.textContent = b.label;
      el.onclick = () => { if (b.onClick) { const r = b.onClick(m); if (r === false) return; close(r === undefined ? b.value : r); } else close(b.value); };
      $('.mf', m).appendChild(el);
    });
    ov.onmousedown = e => { if (e.target === ov) close(null); };
    document.addEventListener('keydown', onKey, true);
    ov.appendChild(m); document.body.appendChild(ov);
    if (o.onOpen) o.onOpen(m);
    const f = $('input,textarea', m) || $('.btn.pri', m); if (f) f.focus();
  });
}
/* ---------- pick list: the technician ticks what gets deleted ---------- */
function openPick(d) {
  const items = (d && d.items) || []; if (!items.length) return;
  const rows = items.map((it, i) => '<label class="pk"><input type="checkbox" data-i="' + i + '"' + (it.on ? ' checked' : '') + '><div class="grow"><b>' + esc(it.t) + '</b>' + (it.d ? '<div class="ltr small dim pkd">' + esc(it.d) + '</div>' : '') + '</div>' +
    (it.opts ? '<select data-o="' + i + '">' + it.opts.map(o => '<option value="' + esc(o.v) + '"' + (o.v === it.def ? ' selected' : '') + '>' + esc(o.label) + '</option>').join('') + '</select>' : '') + '</label>').join('');
  modal({ title: d.title || 'اختار', wide: true, icon: 'alert',
    html: (d.note ? '<p class="small dim" style="margin:0 0 8px">' + esc(d.note) + '</p>' : '') + '<div class="row" style="gap:8px;margin-bottom:8px"><button type="button" class="btn sm" data-all="1">تحديد الكل</button><button type="button" class="btn sm" data-all="0">إلغاء الكل</button><span class="small dim" id="pkn"></span></div><div class="pklist">' + rows + '</div>',
    onOpen: m => {
      const cnt = () => { $('#pkn', m).textContent = 'محدد ' + m.querySelectorAll('.pklist input:checked').length + ' من ' + items.length; };
      m.querySelectorAll('[data-all]').forEach(b => b.onclick = () => { m.querySelectorAll('.pklist input').forEach(c => c.checked = b.dataset.all === '1'); cnt(); });
      m.querySelectorAll('.pklist input').forEach(c => c.onchange = cnt); cnt();
    },
    buttons: [{ label: 'تنفيذ المحدد', kind: 'bad', onClick: m => {
      const ids = []; m.querySelectorAll('.pklist input:checked').forEach(c => { const i = +c.dataset.i, s = m.querySelector('select[data-o="' + i + '"]'); ids.push(items[i].id + (s ? ':' + s.value : '')); });
      if (!ids.length) { toast('ما اخترت شي', '', 'warn'); return false; } return ids; } }, { label: 'إلغاء', value: null }]
  }).then(ids => { if (ids && ids.length) run(d.k, 'apply|' + ids.join(','), (d.title || '').split('—')[0].trim() + ' — تنفيذ المحدد (' + ids.length + ')'); });
}
const confirmBox = (title, text, yes, kind) => modal({ title, text, icon: kind === 'bad' ? 'alert' : 'info', buttons: [{ label: yes || 'متابعة', kind: kind || 'pri', value: true }, { label: 'إلغاء', value: false }] });

/* ---------- actions ---------- */
async function doItem(it) {
  if (it.confirm && !(await confirmBox(it.t, it.confirm, it.yes || 'متابعة', it.danger ? 'warn' : 'pri'))) return;
  if (it.fn) return it.fn(it);
  if (it.go) return show(it.go);
  if (it.tool) return api('/api/tool', { id: it.tool }).then(() => toast('فُتح: ' + it.t, '', 'acc', null, 2200)).catch(() => toast('تعذّر الفتح', it.t, 'bad'));
  if (it.u) return api('/api/url', { u: it.u }).then(() => toast('فُتح بالمتصفح', it.t, 'acc', null, 2500)).catch(() => toast('الرابط غير مسموح', it.u, 'bad'));
  if (it.folder) return api('/api/open', { what: it.folder }).catch(() => { });
  if (it.mod !== undefined) return api('/api/module', { a: it.mod }).then(r => { if (!r.ok) toast('الوحدة غير موجودة', 'Tools\\Modules\\ADB-WIFI', 'bad'); });
  if (it.pick) {
    const r = await api('/api/pick', { kind: it.pick }); if (!r.path) return;
    if (it.pickConfirm && !(await confirmBox(it.t, it.pickConfirm.replace('{p}', r.path), 'متابعة', 'warn'))) return;
    return run(it.k, (it.a || '') + r.path, it.t);
  }
  if (it.k) return run(it.k, it.a, it.t);
}
function actCard(it) {
  const b = document.createElement('button'); b.className = 'act' + (it.danger ? ' danger' : '') + (it.u ? ' ext' : '');
  b.innerHTML = '<div class="ib">' + ic(it.ic || (it.u ? 'ext' : it.tool ? 'terminal' : 'play')) + '</div><div class="grow"><b>' + esc(it.t) + '</b>' + (it.d ? '<span>' + esc(it.d) + '</span>' : '') + '</div>';
  b.onclick = () => doItem(it); return b;
}
function actionGroups(host, groups) {
  groups.forEach(g => {
    const h = document.createElement('h2'); h.className = 'sec'; h.textContent = g.h; host.appendChild(h);
    const gr = document.createElement('div'); gr.className = 'grid'; g.items.forEach(it => gr.appendChild(actCard(it))); host.appendChild(gr);
  });
}
function pageHead(title, sub, acts) {
  const d = document.createElement('div'); d.className = 'ph';
  d.innerHTML = '<div><h1>' + esc(title) + '</h1>' + (sub ? '<p>' + esc(sub) + '</p>' : '') + '</div><div class="acts"></div>';
  (acts || []).forEach(a => { const b = document.createElement('button'); b.className = 'btn ' + (a.kind || ''); b.innerHTML = (a.ic ? ic(a.ic) : '') + '<span>' + esc(a.label) + '</span>'; b.onclick = a.fn; $('.acts', d).appendChild(b); });
  return d;
}

/* ---------- shell ---------- */
const NAV = [
  { k: 'home', t: 'الرئيسية', ic: 'pulse' }, { k: 'jobs', t: 'سجل الزبائن', ic: 'clipboard' },
  { h: 'الجوال' }, { k: 'ph_card', t: 'بطاقة الجهاز', ic: 'phone' }, { k: 'ph_drv', t: 'تعاريف الجوال', ic: 'usb' }, { k: 'ph_wifi', t: 'ADB لاسلكي', ic: 'wifi' }, { k: 'ph_ref', t: 'مرجع الأعطال', ic: 'book' },
  { h: 'الكمبيوتر' }, { k: 'pc_check', t: 'الفحص', ic: 'search' }, { k: 'pc_fix', t: 'الإصلاح', ic: 'wrench' }, { k: 'pc_drv', t: 'حلّال التعاريف', ic: 'cpu' },
  { k: 'sec', t: 'الحماية', ic: 'shield' }, { k: 'pc_opt', t: 'التحسين', ic: 'zap' }, { k: 'pc_soft', t: 'البرامج', ic: 'package' }, { k: 'pc_win', t: 'أدوات ويندوز', ic: 'terminal' },
  { h: 'النظام' }, { k: 'reports', t: 'التقارير', ic: 'file' }, { k: 'settings', t: 'الإعدادات', ic: 'gear' }, { k: 'selfcheck', t: 'الفحص الذاتي', ic: 'check' }
];
function buildNav() {
  const n = $('#nav'); n.innerHTML = '';
  NAV.forEach(x => {
    if (x.h) { const h = document.createElement('div'); h.className = 'navh'; h.textContent = x.h; n.appendChild(h); return; }
    const b = document.createElement('button'); b.className = 'navi'; b.dataset.k = x.k; b.innerHTML = ic(x.ic) + '<span>' + esc(x.t) + '</span><i class="badge"></i>'; b.onclick = () => show(x.k); n.appendChild(b);
  });
}
function navBadges() {
  const set = (k, n, kind) => { const b = $('.navi[data-k="' + k + '"] .badge'); if (b) b.innerHTML = n ? '<span class="chip ' + kind + '" style="padding:0 7px;font-size:11px">' + n + '</span>' : ''; };
  set('jobs', S.jobs.filter(j => jobState(j).k !== 'delivered').length, 'acc');
  set('pc_drv', S.devprob ? S.devprob.filter(d => d.code !== 22).length : 0, 'bad');
  set('sec', S.av && S.av.threats ? S.av.threats.filter(t => t.open).length : 0, 'bad');
  set('home', S.doctor ? S.doctor.crit : 0, 'bad');
}
function show(k) {
  S.page = k;
  $$('.navi').forEach(b => b.classList.toggle('on', b.dataset.k === k));
  const m = $('#main'); m.innerHTML = ''; const p = document.createElement('div'); p.className = 'page'; m.appendChild(p);
  (PAGES[k] || PAGES.home)(p); m.scrollTop = 0;
}
function paintLive() {
  const el = $('#live'); el.innerHTML = '';
  const ph = S.devices.filter(d => d.mode && !/UsbDk/.test(d.mode)).slice(0, 3);
  ph.forEach(d => { const c = document.createElement('span'); c.className = 'chip ' + (d.ok ? 'ok' : 'bad'); c.innerHTML = ic('phone') + '<span class="ltr">' + esc(d.mode.replace(/\s*\(.*\)\s*/, '')) + (d.com ? ' · ' + esc(d.com) : '') + '</span>'; c.title = d.name; el.appendChild(c); });
}
const THEMES = [['civic', 'حضاري (فاتح)', '#f3f5f8', '#10243a'], ['civicdark', 'حضاري (داكن)', '#0f1720', '#3bc2b4'], ['dark', 'فيروزي داكن', '#0a0f13', '#2fd0bf'], ['light', 'فاتح', '#eef2f5', '#0b9485'], ['sand', 'رملي فاتح', '#f5f0e8', '#b5651d']];
function setTheme(t) { if (!THEMES.some(x => x[0] === t)) t = 'civic'; document.documentElement.dataset.theme = t; $('#bthm').innerHTML = ic(t === 'light' || t === 'sand' || t === 'civic' ? 'moon' : 'sun'); }
function saveCfg(patch) { Object.assign(S.cfg, patch); return api('/api/cfg', S.cfg).then(r => { S.cfg = r.cfg; }).catch(() => toast('تعذّر الحفظ', '', 'bad')); }

/* ---------- command palette ---------- */
function paletteIndex() {
  const out = [];
  NAV.filter(x => x.k).forEach(x => out.push({ t: x.t, d: 'صفحة', ty: 'صفحة', ic: x.ic, fn: () => show(x.k), s: norm(x.t) }));
  Object.keys(CAT).forEach(pk => CAT[pk].groups.forEach(g => g.items.forEach(it => out.push({ t: it.t, d: it.d || g.h, ty: (NAV.find(n => n.k === pk) || {}).t || '', ic: it.ic || 'play', fn: () => doItem(it), s: norm(it.t + ' ' + (it.d || '') + ' ' + (it.kw || '') + ' ' + g.h) }))));
  ['phone', 'pc'].forEach(tab => (S.fault[tab] || []).forEach(f => out.push({ t: f.title, d: f.cat + ' › ' + f.sub, ty: 'عطل', ic: 'book', fn: () => { S.refTab = tab; S.refOpen = f; show('ph_ref'); }, s: norm(f.title + ' ' + (f.symptoms || []).join(' ') + ' ' + f.cause + ' ' + (f.tool || []).join(' ')) })));
  return out;
}
function openPalette() {
  if ($('.pal')) return;
  const idx = paletteIndex();
  const ov = document.createElement('div'); ov.className = 'ov';
  ov.innerHTML = '<div class="pal"><input placeholder="اكتب: إجراء · عطل · موديل · أو كود خطأ مثل  Code 43  أو  0x800f081f" /><div class="res"></div><div class="hint"><span><span class="kbd">↑↓</span> تنقّل</span><span><span class="kbd">Enter</span> تنفيذ</span><span><span class="kbd">Esc</span> إغلاق</span></div></div>';
  const inp = $('input', ov), res = $('.res', ov); let cur = 0, list = [];
  const close = () => ov.remove();
  const paint = () => {
    const q = norm(inp.value); const parts = q.split(' ').filter(Boolean);
    list = [];
    lookupCode(inp.value).forEach(c => list.push({ t: c.title, d: c.msg, ty: 'كود خطأ', ic: 'bug', fn: () => showCode(c) }));
    list = list.concat((parts.length ? idx.filter(x => parts.every(p => x.s.indexOf(p) >= 0)) : idx.filter(x => x.ty === 'صفحة')).slice(0, 40));
    cur = Math.min(cur, Math.max(0, list.length - 1));
    res.innerHTML = list.length ? '' : '<div class="empty" style="border:0">لا نتائج — جرّب كلمة أخرى</div>';
    list.forEach((x, i) => { const b = document.createElement('button'); b.className = 'it' + (i === cur ? ' on' : ''); b.innerHTML = '<span class="ib" style="color:var(--accent2)">' + ic(x.ic) + '</span><div class="grow"><b>' + esc(x.t) + '</b><small>' + esc(x.d || '') + '</small></div><span class="ty">' + esc(x.ty) + '</span>'; b.onmouseenter = () => { cur = i; $$('.it', res).forEach((e, j) => e.classList.toggle('on', j === i)); }; b.onclick = () => { close(); x.fn(); }; res.appendChild(b); });
    const on = $('.it.on', res); if (on) on.scrollIntoView({ block: 'nearest' });
  };
  inp.oninput = () => { cur = 0; paint(); };
  inp.onkeydown = e => {
    if (e.key === 'ArrowDown') { cur = Math.min(list.length - 1, cur + 1); paint(); e.preventDefault(); }
    else if (e.key === 'ArrowUp') { cur = Math.max(0, cur - 1); paint(); e.preventDefault(); }
    else if (e.key === 'Enter' && list[cur]) { close(); list[cur].fn(); }
    else if (e.key === 'Escape') close();
  };
  ov.onmousedown = e => { if (e.target === ov) close(); };
  document.body.appendChild(ov); paint(); inp.focus();
}

/* ---------- error-code knowledge ---------- */
const WIN_CODES = [
  ['0x80070005', 'الوصول مرفوض (Access denied)', 'صلاحيات ناقصة أو برنامج حماية يمنع العملية. شغّل كمسؤول، وعطّل الحماية الطرف الثالث مؤقتاً.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x80070002', 'الملف غير موجود', 'ملفات تحديث ناقصة أو مسار خاطئ. صفّر ويندوز أبديت.', { k: 'wureset', t: 'تصفير ويندوز أبديت' }],
  ['0x80070003', 'المسار غير موجود', 'مجلد التحديث تالف. صفّر ويندوز أبديت.', { k: 'wureset', t: 'تصفير ويندوز أبديت' }],
  ['0x8007000e', 'الذاكرة لا تكفي', 'الرام أو ملف الصفحة ممتلئ. أغلق البرامج ونظّف.', { k: 'perf', t: 'تحسين الأداء' }],
  ['0x80070057', 'معامل غير صحيح', 'إعداد أو قسم تالف — غالباً أثناء تثبيت/نسخ. افحص القرص.', { k: 'disk', t: 'صحة الأقراص' }],
  ['0x80070070', 'لا توجد مساحة كافية', 'القرص ممتلئ.', { k: 'perf', t: 'تنظيف وتحسين' }],
  ['0x8007045d', 'خطأ إدخال/إخراج بالقرص', 'قرص أو فلاشة أو كابل يتلف. افحص SMART فوراً.', { k: 'disk', t: 'صحة الأقراص' }],
  ['0x80070570', 'الملف أو المجلد تالف', 'تلف في نظام الملفات أو ملف التثبيت.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x80070643', 'فشل التثبيت', 'تحديث أو .NET فشل تثبيته. أصلح ملفات النظام ثم أعد المحاولة.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x800705b4', 'انتهت المهلة', 'العملية لم ترد بالوقت — خدمة عالقة أو انترنت بطيء.', { k: 'wureset', t: 'تصفير ويندوز أبديت' }],
  ['0x80004005', 'خطأ غير محدَّد', 'عام جداً: صلاحيات، ملف مقفول، أو مشاركة شبكة. جرّب كمسؤول وافحص ملفات النظام.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x800f081f', 'ملفات المصدر غير موجودة', 'DISM أو .NET 3.5 لا يجد ملفاته. يلزم انترنت أو ملف ISO.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x800f0922', 'فشل تثبيت التحديث', 'قسم النظام المحجوز ممتلئ أو لا اتصال بخوادم التحديث.', { k: 'wureset', t: 'تصفير ويندوز أبديت' }],
  ['0x800f0831', 'تحديث سابق ناقص', 'مخزن المكوّنات فيه حزمة مفقودة.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x80073712', 'مخزن المكوّنات تالف', 'ملفات نظام لازمة للتحديث تالفة.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x8024402c', 'ويندوز أبديت لا يتصل', 'بروكسي أو DNS أو جدار حماية.', { k: 'netreset', t: 'إصلاح الشبكة' }],
  ['0x80240034', 'فشل تنزيل التحديث', 'كاش التحديث تالف.', { k: 'wureset', t: 'تصفير ويندوز أبديت' }],
  ['0x80072ee2', 'انتهت مهلة الاتصال', 'انترنت ضعيف أو محجوب.', { k: 'net', t: 'فحص الشبكة والوقت' }],
  ['0x80072efd', 'لا يمكن الاتصال بالخادم', 'انترنت، بروكسي، أو ساعة الجهاز خاطئة.', { k: 'net', t: 'فحص الشبكة والوقت' }],
  ['0x80072f8f', 'خطأ أمان بالاتصال', 'التاريخ والوقت خاطئان غالباً.', { k: 'timesync', t: 'ضبط الوقت والتاريخ' }],
  ['0xc1900101', 'فشل ترقية ويندوز بسبب تعريف', 'تعريف غير متوافق أوقف الترقية. حدّث التعاريف وافصل الأجهزة الزائدة.', { go: 'pc_drv', t: 'حلّال التعاريف' }],
  ['0xc000007b', 'التطبيق لا يبدأ (0xc000007b)', 'مكتبات VC++ / DirectX ناقصة أو خلط 32/64 بت.', { k: 'install', a: 'runtime', t: 'تثبيت مكتبات التشغيل' }],
  ['0xc0000142', 'التطبيق لم يتهيّأ', 'مكتبة تالفة أو برنامج حماية يحقن DLL.', { k: 'install', a: 'runtime', t: 'تثبيت مكتبات التشغيل' }],
  ['0xc0000005', 'انتهاك وصول للذاكرة', 'رام معطوبة أو تعريف أو برنامج يتعارض.', { k: 'hardware', t: 'تقرير العتاد والتعاريف' }],
  ['0xc000021a', 'شاشة زرقاء: عملية نظام توقفت', 'ملفات نظام تالفة أو تحديث فاشل.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0xc0000225', 'ملف الإقلاع BCD تالف', 'يُصلح من بيئة الاسترداد: bootrec /rebuildbcd.', null],
  ['0xc000000f', 'ملف إقلاع مفقود', 'BCD أو القرص. يُصلح من بيئة الاسترداد.', null],
  ['0x0000007b', 'INACCESSIBLE_BOOT_DEVICE', 'وضع SATA تغيّر (AHCI/RAID) أو تعريف التخزين ناقص أو القرص يتلف.', { k: 'disk', t: 'صحة الأقراص' }],
  ['0x0000009f', 'DRIVER_POWER_STATE_FAILURE', 'تعريف لا يستجيب عند النوم/الاستيقاظ — غالباً شبكة أو كرت شاشة أو USB.', { go: 'pc_drv', t: 'حلّال التعاريف' }],
  ['0x000000d1', 'DRIVER_IRQL_NOT_LESS_OR_EQUAL', 'تعريف معطوب (شبكة غالباً).', { go: 'pc_drv', t: 'حلّال التعاريف' }],
  ['0x0000001a', 'MEMORY_MANAGEMENT', 'رام معطوبة أو غير متوافقة. اختبر الرام.', { tool: 'mdsched', t: 'اختبار الذاكرة' }],
  ['0x00000050', 'PAGE_FAULT_IN_NONPAGED_AREA', 'رام أو تعريف أو برنامج حماية.', { tool: 'mdsched', t: 'اختبار الذاكرة' }],
  ['0x00000124', 'WHEA_UNCORRECTABLE_ERROR', 'عطل عتاد: حرارة، فولتية، معالج أو رام.', { k: 'hardware', t: 'تقرير العتاد والتعاريف' }],
  ['0x0000003b', 'SYSTEM_SERVICE_EXCEPTION', 'تعريف أو ملف نظام تالف.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x000000ef', 'CRITICAL_PROCESS_DIED', 'ملف نظام تالف أو قرص يتلف.', { k: 'repair', t: 'إصلاح ملفات ويندوز' }],
  ['0x00000133', 'DPC_WATCHDOG_VIOLATION', 'تعريف تخزين (SATA/NVMe) قديم أو قرص SSD بفيرموير قديم.', { go: 'pc_drv', t: 'حلّال التعاريف' }]
];
const DEV_FIX_TXT = { reinstall: 'إعادة تعريف الجهاز', filters: 'إصلاح الفلاتر وإعادة التعريف', enable: 'تفعيل الجهاز', restart: 'إعادة تشغيل الجهاز', driver: 'تثبيت التعريف', sign: 'حل التوقيع الرقمي', reboot: 'إعادة تشغيل الكمبيوتر', bios: 'يُحل من BIOS', none: '' };
function lookupCode(q) {
  const out = []; const s = String(q || '').trim().toLowerCase();
  if (!s) return out;
  const m = s.match(/^(?:code|كود|رمز)?\s*(\d{1,2})$/);
  if (m && S.kb && S.kb.dev && S.kb.dev[m[1]]) { const e = S.kb.dev[m[1]]; out.push({ title: 'مدير الأجهزة — Code ' + m[1], msg: e[0], fix: DEV_FIX_TXT[e[1]] || '', act: { go: 'pc_drv', t: 'حلّال التعاريف' } }); }
  const hx = s.replace(/^0x/, '').replace(/^0+/, '');
  if (/^[0-9a-f]{2,8}$/.test(hx) && (s.indexOf('0x') === 0 || hx.length >= 6)) WIN_CODES.forEach(c => { if (c[0].replace(/^0x0*/, '') === hx) out.push({ title: c[0].toUpperCase().replace('0X', '0x') + ' — ' + c[1], msg: c[2], act: c[3] }); });
  return out;
}
function showCode(c) {
  const btns = [];
  if (c.act) btns.push({ label: c.act.t, kind: 'pri', onClick: () => { doItem(c.act); } });
  btns.push({ label: 'إغلاق' });
  modal({ title: c.title, icon: 'bug', html: '<div class="blk a"><h4>المعنى</h4>' + esc(c.msg) + '</div>' + (c.fix ? '<div class="blk g"><h4>الحل المقترح</h4>' + esc(c.fix) + '</div>' : ''), buttons: btns });
}

/* ---------- small DOM helpers ---------- */
function h(tag, cls, html) { const e = document.createElement(tag); if (cls) e.className = cls; if (html != null) e.innerHTML = html; return e; }
function btn(label, kind, icn, fn) { const b = h('button', 'btn ' + (kind || ''), (icn ? ic(icn) : '') + '<span>' + esc(label) + '</span>'); b.onclick = fn; return b; }
function emptyBox(icn, text) { return h('div', 'empty', ic(icn) + '<div>' + esc(text) + '</div>'); }
function copyText(t) { const done = () => toast('نُسخ', String(t).slice(0, 80), 'acc', null, 1800); if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(String(t)).then(done, () => { }); }
const fmtDate = s => { if (!s) return ''; const d = new Date(s); if (isNaN(d)) return String(s); const p = n => String(n).padStart(2, '0'); return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes()); };
const nowS = () => { const d = new Date(), p = n => String(n).padStart(2, '0'); return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + 'T' + p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds()); };
const daysSince = s => { const d = new Date(s); return isNaN(d) ? 0 : Math.floor((Date.now() - d.getTime()) / 864e5); };

/* ---------- action catalog (every button of the tool lives here; the palette searches it) ---------- */
const CAT = {
  pc_check: { title: 'الفحص', sub: 'كل فحص يكتب تقريراً يُحفظ في «التقارير»، والنتيجة الحيّة تظهر بالشريط السفلي', groups: [
    { h: 'فحوصات شاملة', items: [
      { k: 'doctor', t: 'الطبيب الذكي', d: 'درجة صحة + قائمة مشاكل مع زر إصلاح', ic: 'pulse', kw: 'فحص سريع صحه' },
      { k: 'full', t: 'فحص شامل للجهاز', d: 'تقرير تفصيلي بكل شيء', ic: 'search' },
      { k: 'hardware', t: 'تقرير العتاد والتعاريف', d: 'توصيات مبنية على جهازك', ic: 'cpu' },
      { k: 'yellow', t: 'فحص العلامات الصفراء', d: 'أجهزة فيها مشكلة + الحل', ic: 'alert' }] },
    { h: 'فحوصات مركّزة', items: [
      { k: 'disk', t: 'صحة الأقراص (SMART)', d: 'حرارة · ساعات · اهتراء', ic: 'hdd', kw: 'هارد ssd' },
      { k: 'usb', t: 'تشخيص USB', d: 'هابات · طاقة · أشباح', ic: 'usb' },
      { k: 'ports', t: 'مراقب المنافذ الحي', d: 'اختبار المداخل الأمامية والخلفية', ic: 'eye' },
      { k: 'net', t: 'فحص الشبكة والوقت', d: 'انترنت · DNS · ساعة الترخيص', ic: 'globe', kw: 'نت واي فاي' },
      { k: 'security', t: 'فحص أمني سريع', d: 'Defender · autoruns · hosts', ic: 'shield' },
      { k: 'battery', t: 'تقرير البطارية', d: 'للابتوبات — نسبة الاهتراء', ic: 'battery' }] }] },
  pc_fix: { title: 'الإصلاح', sub: 'إصلاحات آمنة — كل خطوة تطبع سبب نجاحها أو فشلها', groups: [
    { h: 'إصلاحات سريعة', items: [
      { k: 'fixnow', t: 'إصلاح المشاكل الشائعة', d: 'خدمات · USB · تعاريف عالقة', ic: 'zap' },
      { k: 'wureset', t: 'تصفير ويندوز أبديت', d: 'للتحديثات العالقة أو الفاشلة', ic: 'refresh', kw: 'تحديث windows update' },
      { k: 'netreset', t: 'إصلاح الشبكة', d: 'DNS · Winsock · TCP/IP', ic: 'globe', kw: 'نت انترنت', confirm: 'سيُعاد ضبط إعدادات الشبكة (DNS و Winsock و TCP/IP).\nقد ينقطع الانترنت لحظات ويلزم إعادة تشغيل.' },
      { k: 'timesync', t: 'ضبط الوقت والتاريخ', d: 'يمنع فشل تراخيص الأدوات', ic: 'clock', kw: 'ساعه' }] },
    { h: 'إصلاحات النظام', items: [
      { k: 'repair', t: 'إصلاح ملفات ويندوز', d: 'DISM + SFC + القرص — قد يأخذ نصف ساعة', ic: 'wrench', kw: 'sfc dism تالف' },
      { k: 'spooler', t: 'تصفير طابور الطباعة', d: 'للطابعة العالقة', ic: 'printer', kw: 'طابعه' },
      { k: 'iconcache', t: 'إصلاح الأيقونات', d: 'إعادة بناء الكاش', ic: 'layers' },
      { k: 'filterfix', t: 'تنظيف فلاتر USB اليتيمة', d: 'يمنع توقف كل المنافذ (Code 19 / 39)', ic: 'usb' }] },
    { h: 'عندما لا ينفع شيء', items: [
      { tool: 'restore', t: 'استعادة النظام', d: 'رجوع لنقطة قبل ظهور المشكلة', ic: 'clock' },
      { k: 'restorepoint', t: 'إنشاء نقطة استعادة الآن', d: 'قبل أي تغيير كبير', ic: 'save' },
      { tool: 'reliability', t: 'سجل الموثوقية', d: 'متى بدأ العطل وماذا تغيّر يومها', ic: 'list' },
      { tool: 'eventvwr', t: 'عارض الأحداث', d: 'Event Viewer', ic: 'file' }] }] },
  pc_opt: { title: 'التحسين', sub: 'ضبط الجهاز لعمل الورشة والفلاش', groups: [
    { h: 'الأداء والتفليش', items: [
      { k: 'flash', t: 'إعدادات الفلاش', d: 'حماية التعاريف · USB · Defender', ic: 'zap' },
      { k: 'win11', t: 'تحسين ويندوز 11', d: 'VBS · الإضافات · التتبع', ic: 'box' },
      { k: 'perf', t: 'تحسين الأداء', d: 'تنظيف + ضبط + توصيات', ic: 'spark', kw: 'تنظيف بطء ثقيل' },
      { k: 'startup', t: 'تنظيف بدء التشغيل', d: 'يوقف تشغيل المتصفحات التلقائي', ic: 'power' },
      { k: 'winold', t: 'حذف Windows.old', d: 'يوفّر مساحة بعد الترقية', ic: 'trash', danger: true, confirm: 'سيُحذف مجلد Windows.old نهائياً.\nبعدها لا يمكن الرجوع لنسخة ويندوز السابقة.' },
      { tool: 'cleanmgr', t: 'تنظيف القرص (ويندوز)', d: 'cleanmgr', ic: 'hdd' }] }] },
  pc_soft: { title: 'البرامج', sub: 'تثبيت دفعة واحدة بعد الفورمات · معرّفات winget موثّقة', groups: [
    { h: 'تثبيت البرامج (winget)', items: [
      { k: 'install', a: 'all', t: 'تثبيت كل البرامج', d: 'كل المجموعات دفعة واحدة', ic: 'download', confirm: 'سيُثبَّت كل البرامج بكل المجموعات — قد يأخذ ساعة ويحتاج انترنت.' },
      { k: 'install', a: 'runtime', t: 'مكتبات التشغيل', d: 'VC++ · .NET · Java · Python', ic: 'layers', kw: 'dll msvcp vcruntime' },
      { k: 'install', a: 'phone', t: 'برامج الجوال', d: 'ADB · Scrcpy · تعاريف الشركات', ic: 'phone' },
      { k: 'install', a: 'tools', t: 'أدوات عامة', d: 'متصفحات · ضغط · ريموت · حرق USB', ic: 'package' },
      { k: 'install', a: 'pc', t: 'صيانة وتشخيص', d: 'HWiNFO · Dism++ · تقسيم · باكب', ic: 'wrench' }] },
    { h: 'التحديث والقفل', items: [
      { k: 'upgrade', t: 'تحديث كل البرامج', d: 'الحزم المقفولة لا تُلمس', ic: 'refresh' },
      { k: 'pins', t: 'قفل الحزم الحسّاسة', d: 'libusb · ADB · iTunes …', ic: 'lock' },
      { k: 'autoupd', t: 'تحديث تلقائي أسبوعي', d: 'الجمعة 03:00', ic: 'clock' },
      { tool: 'appwiz', t: 'البرامج والميزات', d: 'إزالة برنامج', ic: 'trash' }] }] },
  pc_win: { title: 'أدوات ويندوز', sub: 'اختصارات يحتاجها الفني يومياً', groups: [
    { h: 'الأجهزة والخدمات', items: [
      { tool: 'devmgmt', t: 'مدير الأجهزة', d: 'Device Manager', ic: 'cpu' },
      { tool: 'services', t: 'الخدمات', d: 'Services', ic: 'gear' },
      { tool: 'diskmgmt', t: 'إدارة الأقراص', d: 'Disk Management', ic: 'hdd' },
      { tool: 'msinfo32', t: 'معلومات النظام', d: 'msinfo32', ic: 'info' },
      { tool: 'taskmgr', t: 'مدير المهام', d: 'Task Manager', ic: 'pulse' },
      { tool: 'resmon', t: 'مراقب الموارد', d: 'Resource Monitor', ic: 'eye' }] },
    { h: 'الإعدادات', items: [
      { tool: 'defender', t: 'أمن ويندوز', d: 'Windows Security', ic: 'shield' },
      { tool: 'powercfg', t: 'خيارات الطاقة', d: 'powercfg.cpl', ic: 'power' },
      { tool: 'ncpa', t: 'اتصالات الشبكة', d: 'ncpa.cpl', ic: 'globe' },
      { tool: 'optionalfeatures', t: 'ميزات ويندوز', d: '.NET 3.5 وغيرها', ic: 'box' },
      { tool: 'hosts', t: 'ملف hosts', d: 'فتحه بالمفكرة', ic: 'file' },
      { tool: 'regedit', t: 'محرر الريجستري', d: 'regedit', ic: 'key' },
      { tool: 'proxy', t: 'إعدادات البروكسي', d: 'Proxy', ic: 'globe' }] },
    { h: 'الشبكة', items: [
      { tool: 'ping', t: 'Ping مستمر 8.8.8.8', d: 'نافذة لمراقبة ثبات الانترنت', ic: 'terminal' },
      { tool: 'router', t: 'إعدادات الراوتر', d: 'يفتح صفحة الراوتر تلقائياً', ic: 'wifi' }] },
    { h: 'إجراءات', items: [
      { tool: 'advboot', t: 'إعادة تشغيل متقدمة', d: 'لتعطيل فرض توقيع التعاريف (خيار 7)', ic: 'power', danger: true, confirm: 'سيُعاد تشغيل الكمبيوتر الآن إلى الخيارات المتقدمة.\nTroubleshoot ← Advanced options ← Startup Settings ← Restart ← 7\n\nاحفظ شغلك أولاً.' },
      { tool: 'mdsched', t: 'اختبار الذاكرة (RAM)', d: 'يحتاج إعادة تشغيل', ic: 'cpu' }] }] },
  ph_wifi: { title: 'ADB لاسلكي', sub: 'اتصال بالجوال بدون كابل — مفيد عندما يكون منفذ USB معطّلاً', groups: [
    { h: 'جوال جديد (اقتران مرة واحدة)', items: [
      { mod: '1', t: 'اقتران بالـ QR', d: 'تمسح الرمز فقط — بدون IP ولا منفذ', ic: 'camera' },
      { mod: '2', t: 'اقتران برمز 6 أرقام', d: 'يجد الجوال لوحده، تكتب الرمز فقط', ic: 'key' }] },
    { h: 'جوال اقترن سابقاً', items: [
      { mod: '3', t: 'إعادة اتصال', d: 'بضغطة واحدة — بدون اقتران', ic: 'refresh' },
      { mod: '4', t: 'تثبيت المنفذ 5555', d: 'يبقى الاتصال حتى إعادة تشغيل الجوال', ic: 'lock' }] },
    { h: 'أدوات', items: [
      { k: 'scrcpy', t: 'عرض شاشة الجوال', d: 'Scrcpy — للشاشات المكسورة', ic: 'monitor' },
      { k: 'screenshot', t: 'لقطة شاشة', d: 'تُحفظ في Backups\\Customer', ic: 'camera' },
      { mod: '6', t: 'الأجهزة المتصلة', d: 'adb devices', ic: 'list' },
      { mod: '7', t: 'قطع الاتصالات اللاسلكية', d: 'adb disconnect', ic: 'x' },
      { mod: '', t: 'القائمة الكاملة', d: 'كل خيارات الوحدة', ic: 'terminal' }] }] },
  pc_drv: { title: 'حلّال التعاريف', sub: '', groups: [
    { h: 'تحديث ونسخ التعاريف', items: [
      { k: 'drvweb', a: '', t: 'جلب التعريف الناقص من الإنترنت', d: 'لأي جوال أو قطعة — مكتبة تعاريف مايكروسوفت الرسمية، موقّع ومطابق لرقم الجهاز', ic: 'download' },
      { k: 'devheal', a: '', t: 'إصلاح كل الأجهزة المعطوبة الآن', d: 'تعريف من مجلدك ← التعريف الرسمي من مايكروسوفت ← تأكيد من مدير الأجهزة', ic: 'zap' },
      { k: 'drivers', a: '', t: 'بحث عن تحديثات التعاريف', d: 'مفلتر — يحمي تعاريف الجوال', ic: 'search' },
      { k: 'drivers', a: 'install', t: 'تثبيت تحديثات التعاريف', d: 'من Windows Update — بعد البحث', ic: 'download' },
      { k: 'drvbackup', t: 'نسخ كل التعاريف', d: 'قبل الفورمات — مع فحص سلامة كل ملف', ic: 'save' },
      { k: 'drvrestore', t: 'استرجاع التعاريف (آخر نسخة)', d: 'بعد الفورمات — بضغطة وحدة، الشبكة أول', ic: 'refresh' },
      { k: 'drvrestore', pick: 'drvfolder', t: 'استرجاع من مجلد آخر', d: 'إذا النسخة على فلاشة أو قرص خارجي', ic: 'folder' },
      { k: 'drvpacks', t: 'تثبيت INF من مجلد Drivers', d: 'كل ملفات التعريف بالمجلد', ic: 'package' },
      { folder: 'drivers', t: 'فتح مجلد التعاريف', d: 'ضع فيه التعاريف التي تنزّلها', ic: 'folder' }] },
    { h: 'تعاريف كل أوضاع الجوال — من الإنترنت', items: [
      { k: 'drvmodes', a: 'all', t: 'كل الأوضاع لكل الشرائح', d: 'ميت مود · BROM · META · EDL 9008 · SPD · ADB · Fastboot · Odin — موقّعة ومطابقة', ic: 'download' },
      { k: 'drvmodes', a: 'mtk', t: 'MediaTek', d: 'Preloader (ميت مود) · BROM · DA · META', ic: 'cpu' },
      { k: 'drvmodes', a: 'qc', t: 'Qualcomm', d: 'EDL 9008 · Diag · Sahara', ic: 'cpu' },
      { k: 'drvmodes', a: 'spd', t: 'Unisoc / SPD', d: 'Download · Diag', ic: 'cpu' },
      { k: 'drvmodes', a: 'adb', t: 'ADB / Fastboot', d: 'كل الماركات + Recovery Sideload', ic: 'terminal' },
      { k: 'drvmodes', a: 'samsung', t: 'Samsung', d: 'Download (Odin) · Modem · ADB', ic: 'phone' },
      { k: 'drvmodes', a: 'honor', t: 'Huawei / Honor', d: 'كل الأوضاع اللي بالمكتبة', ic: 'phone' }] },
    { h: 'التعاريف المتضاربة بين البوكسات', items: [
      { k: 'drvclean', a: 'scan', t: 'فلترة التعاريف المتضاربة والأجهزة الشبح', d: 'بتطلعلك القائمة الحقيقية — وإنت بتختار شو ينشال', ic: 'usb' }] },
    { h: 'أدوات', items: [
      { k: 'filterfix', t: 'تنظيف الفلاتر اليتيمة', d: 'علاج Code 19 / 31 / 39', ic: 'usb' },
      { k: 'usb', t: 'تشخيص USB وتنظيف الأشباح', d: 'منافذ COM شبح · هابات', ic: 'usb' },
      { tool: 'devmgmt', t: 'مدير الأجهزة', d: 'Device Manager', ic: 'cpu' },
      { tool: 'advboot', t: 'إعادة تشغيل متقدمة', d: 'لتثبيت تعريف غير موقّع (Code 52)', ic: 'power', danger: true, confirm: 'سيُعاد تشغيل الكمبيوتر الآن إلى الخيارات المتقدمة.\nTroubleshoot ← Advanced options ← Startup Settings ← Restart ← 7' }] }] },
  sec: { title: 'الحماية', sub: '', groups: [
    { h: 'فحص الفيروسات', items: [
      { k: 'threats', t: 'التهديدات — الحالة الحقيقية', d: 'الموجود فعلاً على القرص + السجل القديم · إنت بتختار شو تعالج', ic: 'shield', kw: 'فيروس سجل' },
      { k: 'av', a: 'quick', t: 'فحص سريع', d: 'الذاكرة وبدء التشغيل — دقائق', ic: 'zap', kw: 'فيروس virus' },
      { k: 'av', a: 'full', t: 'فحص كامل', d: 'كل الأقراص — ساعة أو أكثر', ic: 'hdd', kw: 'فيروس virus' },
      { k: 'av', a: 'custom|', pick: 'folder', t: 'فحص مجلد محدّد', d: 'مثلاً مجلد التنزيلات أو فيرموير', ic: 'folder', kw: 'فيروس' },
      { k: 'av', a: 'usb', t: 'فحص الفلاشات', d: 'كل الأقراص الخارجية الموصولة', ic: 'usb', kw: 'فلاشه فيروس' },
      { k: 'av', a: 'update', t: 'تحديث تعريفات الفيروسات', d: 'قبل الفحص', ic: 'refresh' }] },
    { h: 'رأي ثانٍ وحالات صعبة', items: [
      { k: 'av', a: 'mrt', t: 'أداة مايكروسوفت MRT', d: 'فحص مستقل للعائلات الخبيثة المنتشرة', ic: 'bug' },
      { k: 'av', a: 'offline', t: 'فحص خارج ويندوز', d: 'لفيروس يرجع بعد كل تنظيف — يعيد التشغيل', ic: 'power', danger: true, confirm: 'الكمبيوتر سيُعاد تشغيله الآن إلى بيئة فحص معزولة (حوالي 15 دقيقة) ثم يرجع لويندوز.\n\nاحفظ شغلك وأغلق أدوات الفلاش أولاً.' },
      { k: 'av', a: 'audit', t: 'تدقيق أمني', d: 'بدء التشغيل · مهام · خدمات · hosts · بروكسي', ic: 'eye', kw: 'اختراق تجسس' },
      { tool: 'defender', t: 'أمن ويندوز', d: 'سجل الحماية والحجر', ic: 'shield' }] }] }
};

/* ---------- generic catalog page ---------- */
function catalogPage(key) {
  return p => { const c = CAT[key]; p.appendChild(pageHead(c.title, c.sub)); actionGroups(p, c.groups); };
}

/* ---------- HOME : smart doctor ---------- */
function ringSvg(score, scanning) {
  const R = 62, C = 2 * Math.PI * R, v = scanning ? 0.28 : Math.max(0, Math.min(1, (score == null ? 0 : score) / 100));
  const col = score == null ? 'var(--line2)' : score >= 85 ? 'var(--ok)' : score >= 60 ? 'var(--warn)' : 'var(--bad)';
  return '<div class="ring' + (scanning ? ' scan' : '') + '"><svg viewBox="0 0 148 148"><circle class="tr" cx="74" cy="74" r="' + R + '"/><circle class="vl" cx="74" cy="74" r="' + R + '" stroke="' + (scanning ? 'var(--accent)' : col) + '" stroke-dasharray="' + C.toFixed(1) + '" stroke-dashoffset="' + (C * (1 - v)).toFixed(1) + '"/></svg>' +
    '<div class="num"><div><b style="color:' + (scanning ? 'var(--accent2)' : col) + '">' + (scanning ? '…' : score == null ? '—' : score) + '</b><small>' + (scanning ? 'يفحص الآن' : 'من 100') + '</small></div></div></div>';
}
function sparkSvg(hist) {
  const a = hist.slice(-14); if (a.length < 2) return '';
  const w = 150, hh = 34, pts = a.map((x, i) => [(i / (a.length - 1)) * (w - 6) + 3, hh - 4 - (Math.max(0, Math.min(100, x.s)) / 100) * (hh - 8)]);
  return '<svg class="spark" viewBox="0 0 ' + w + ' ' + hh + '"><polyline fill="none" stroke="var(--accent)" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" points="' + pts.map(p => p[0].toFixed(1) + ',' + p[1].toFixed(1)).join(' ') + '"/><circle cx="' + pts[pts.length - 1][0].toFixed(1) + '" cy="' + pts[pts.length - 1][1].toFixed(1) + '" r="3" fill="var(--accent)"/></svg>';
}
const doctorRunning = () => S.queue.some(q => q.k === 'doctor');
function fixAction(f) {
  if (!f) return null;
  if (f.t === 'run') return () => run(f.k, f.a, f.label);
  if (f.t === 'page') return () => show(f.k);
  if (f.t === 'tool') return () => doItem({ tool: f.k, t: f.label });
  return null;
}
function homePage(p) {
  const d = S.doctor, scanning = doctorRunning();
  const hero = h('div', 'hero');
  let title, sub;
  if (scanning) { title = 'الطبيب يفحص الجهاز…'; sub = 'التعاريف · التخزين · الحماية · الشبكة · ويندوز · جاهزية الورشة'; }
  else if (!d) { title = 'أهلاً أبو الزين'; sub = 'اضغط «افحص الآن» ليعطيك الطبيب درجة صحة الجهاز وقائمة مرتّبة بكل مشكلة مع زر إصلاحها.'; }
  else if (d.crit) { title = d.crit + ' مشكلة تحتاج حلاً الآن'; sub = 'ابدأ بالأحمر — كل بند جنبه زر إصلاحه.'; }
  else if (d.warn) { title = 'الجهاز جيد — ' + d.warn + ' ملاحظة للتحسين'; sub = 'لا شيء حرج. الملاحظات الصفراء ترفع الأداء والثبات.'; }
  else { title = 'الجهاز بأفضل حال'; sub = 'كل ما فُحص سليم وجاهز للشغل.'; }
  const safe = d ? d.items.filter(x => x.fix && x.fix.t === 'run' && x.fix.safe && (x.sev === 'crit' || x.sev === 'warn')) : [];
  hero.innerHTML = ringSvg(d ? d.score : null, scanning) + '<div><h1>' + esc(title) + '</h1><p>' + esc(sub) + '</p><div class="row wrap" id="heroacts"></div>' +
    '<div class="row small dim" style="margin-top:12px;gap:14px">' + (d ? '<span>آخر فحص: <span class="ltr">' + esc(d.when) + '</span> · ' + d.secs + ' ثانية</span>' : '') + sparkSvg(S.hist) + '</div></div>';
  if (S.newpc) {
    const nb = h('div', 'lrow acc'); nb.style.cssText = 'margin-bottom:14px;padding:16px 18px;border:1px solid var(--accent-line);background:var(--accent-soft);border-radius:var(--r)';
    nb.innerHTML = '<div class="mk">' + ic('package') + '</div><div class="grow"><b style="font-size:16px">كمبيوتر جديد — أول تشغيل للأداة هون (' + esc((S.boot || {}).host || '') + ')</b><div class="d">ضغطة وحدة: تعاريف الكمبيوتر من Windows Update · تعاريف الورشة بدون نت · الناقص من مكتبة مايكروسوفت · كل أوضاع الجوال · برامج الفني · إعدادات التفليش · فحص الفيروسات</div><div class="row wrap acts" style="margin-top:10px;gap:8px"></div></div>';
    $('.acts', nb).appendChild(btn('جهّز هالكمبيوتر', 'pri', 'zap', setupPc));
    $('.acts', nb).appendChild(btn('مش هلّق', '', 'x', () => { S.newpc = false; run('pcseen', 'later', 'تأجيل تجهيز الكمبيوتر'); show('home'); }));
    p.appendChild(nb);
  }
  p.appendChild(hero);
  const acts = $('#heroacts', hero);
  const b1 = btn(scanning ? 'يفحص…' : d ? 'أعد الفحص' : 'افحص الآن', 'pri lg', 'pulse', () => { run('doctor', '', 'الطبيب الذكي').then(() => show('home')); }); if (scanning) b1.disabled = true; acts.appendChild(b1);
  if (safe.length && !scanning) acts.appendChild(btn('أصلح ' + safe.length + ' بند آمن دفعة واحدة', 'soft lg', 'spark', async () => {
    const names = safe.map(x => '•  ' + x.fix.label + '  ←  ' + x.title).join('\n');
    if (!(await confirmBox('إصلاح البنود الآمنة', 'سيُنفَّذ بالترتيب ثم يُعاد الفحص:\n\n' + names, 'نفّذ', 'pri'))) return;
    const seen = {}; safe.forEach(x => { const id = x.fix.k + '|' + x.fix.a; if (seen[id]) return; seen[id] = 1; run(x.fix.k, x.fix.a, x.fix.label); });
    run('doctor', '', 'الطبيب الذكي — إعادة الفحص');
  }));
  acts.appendChild(btn('بحث عن إجراء أو كود خطأ', '', 'search', openPalette));

  const cols = h('div', 'homecols'); p.appendChild(cols);
  const left = h('div'), right = h('div'); cols.appendChild(left); cols.appendChild(right);
  if (d) {
    const order = { crit: 0, warn: 1, info: 2 };
    const probs = d.items.filter(x => x.sev !== 'ok').sort((a, b) => order[a.sev] - order[b.sev]);
    if (probs.length) left.appendChild(h('h2', 'sec', 'يحتاج انتباهك'));
    probs.forEach(x => {
      const row = h('div', 'find ' + x.sev);
      row.innerHTML = '<div class="si">' + ic(x.sev === 'crit' ? 'x' : x.sev === 'warn' ? 'alert' : 'info') + '</div><div class="grow"><b><span class="tag">' + esc(x.area) + '</span>' + esc(x.title) + '</b>' + (x.detail ? '<div class="d">' + esc(x.detail) + '</div>' : '') + '</div>';
      const fn = fixAction(x.fix); if (fn) row.appendChild(btn(x.fix.label, x.sev === 'crit' ? 'pri sm' : 'soft sm', null, fn));
      left.appendChild(row);
    });
    const oks = d.items.filter(x => x.sev === 'ok');
    if (oks.length) { left.appendChild(h('h2', 'sec', 'سليم')); const ol = h('div', 'oklist'); oks.forEach(x => ol.appendChild(h('span', 'chip ok', ic('check') + '<span>' + esc(x.title) + '</span>'))); left.appendChild(ol); }
  } else if (!scanning) {
    left.appendChild(h('h2', 'sec', 'ابدأ من هنا'));
    const g = h('div', 'grid'); [
      { k: 'doctor', t: 'الطبيب الذكي', d: 'فحص 30 ثانية يعطيك الصورة كاملة', ic: 'pulse' },
      { go: 'pc_drv', t: 'حلّال التعاريف', d: 'كل علامة صفراء مع سببها وحلّها', ic: 'cpu' },
      { go: 'sec', t: 'الحماية والفيروسات', d: 'فحص سريع · كامل · فلاشات', ic: 'shield' },
      { go: 'ph_card', t: 'قراءة جوال', d: 'بطاقة الجهاز و ADB', ic: 'phone' },
      { go: 'jobs', t: 'سجل الزبائن', d: 'استلام · إيصال · واتساب', ic: 'clipboard' },
      { go: 'ph_ref', t: 'مرجع الأعطال', d: 'حلول مجرّبة بالأداة والطريقة', ic: 'book' }].forEach(it => g.appendChild(actCard(it)));
    left.appendChild(g);
  }
  right.id = 'homeside'; paintHomeSide();
}
function paintHomeSide() {
  const r = $('#homeside'); if (!r) return; r.innerHTML = '';
  const c1 = h('div', 'card'); c1.innerHTML = '<div class="cardh">' + ic('pulse') + '<span>حالة الجهاز</span></div>';
  const tl = h('div', 'tiles');
  (S.status || []).forEach(t => { const b = h('button', 'tile s' + t.s, '<small>' + esc(t.l) + '</small><b>' + esc(t.v) + '</b>'); if (t.go) b.onclick = () => show(t.go); tl.appendChild(b); });
  if (!(S.status || []).length) tl.appendChild(h('div', 'small dim', 'جاري القراءة…'));
  c1.appendChild(tl); r.appendChild(c1);

  const c2 = h('div', 'card'); c2.style.marginTop = '12px';
  c2.innerHTML = '<div class="cardh">' + ic('usb') + '<span>موصول الآن</span><span class="sp small dim">يتحدّث لحاله</span></div>';
  const devs = S.devices || [];
  if (!devs.length) c2.appendChild(h('div', 'small dim', 'لا يوجد جوال أو دونغل متصل'));
  devs.slice(0, 8).forEach(dv => c2.appendChild(h('div', 'devrow', '<span class="chip ' + (dv.ok ? 'ok' : 'bad') + '">' + (dv.ok ? 'OK' : esc(dv.st || '!')) + '</span><div class="grow"><b>' + esc(dv.name) + '</b><small class="ltr">' + esc(dv.cls + (dv.mode ? '  ·  ' + dv.mode : '')) + '</small></div>')));
  r.appendChild(c2);

  const open = S.jobs.filter(j => ['received', 'working'].includes(jobState(j).k)).length, ready = S.jobs.filter(j => jobState(j).k === 'ready').length;
  const c3 = h('div', 'card'); c3.style.marginTop = '12px';
  c3.innerHTML = '<div class="cardh">' + ic('clipboard') + '<span>المحل اليوم</span></div><div class="tiles"><button class="tile" id="hj1"><small>قيد العمل</small><b>' + open + '</b></button><button class="tile ' + (ready ? 's2' : 's1') + '" id="hj2"><small>جاهز ينتظر الزبون</small><b>' + ready + '</b></button></div>';
  r.appendChild(c3); $('#hj1', c3).onclick = $('#hj2', c3).onclick = () => show('jobs');
  const subs = subAlerts(); if (subs.length) { const c4 = h('div', 'card'); c4.style.marginTop = '12px'; c4.innerHTML = '<div class="cardh">' + ic('key') + '<span>الاشتراكات</span></div>' + subs.map(s => '<div class="row small" style="margin-bottom:4px"><span class="chip ' + s.kind + '">' + esc(s.txt) + '</span><span>' + esc(s.name) + '</span></div>').join(''); r.appendChild(c4); }
}
function subAlerts() {
  const out = []; const subs = (S.cfg && S.cfg.subs) || {};
  Object.keys(subs).forEach(k => { const v = subs[k]; if (!v) return; const d = new Date(v + 'T00:00:00'); if (isNaN(d)) return; const n = Math.ceil((d - new Date(new Date().toDateString())) / 864e5);
    out.push({ name: k, n, kind: n < 0 ? 'bad' : n <= 7 ? 'warn' : 'ok', txt: n < 0 ? 'منتهٍ' : n + ' يوم' }); });
  return out.sort((a, b) => a.n - b.n);
}

function setupPc() {
  S.newpc = false; run('pcseen', 'setup', 'تجهيز الكمبيوتر');
  [['prep', 'التحضير'], ['drivers', 'التعاريف والتحديثات'], ['apps', 'برامج الفني'], ['tune', 'السرعة والتفليش'], ['scan', 'فحص الفيروسات الكامل'], ['final', 'التنظيف النهائي']]
    .forEach(([a, t], i) => run('provision', a, 'نسخة الفني ' + (i + 1) + '/6 — ' + t));
}
/* ---------- PC : driver solver ---------- */
function drvPage(p) {
  const list = S.devprob;
  p.appendChild(pageHead('حلّال التعاريف', 'كل جهاز عليه علامة صفراء: معنى الكود بالعربي + زر الحل المناسب له', [
    { label: 'افحص الأجهزة', kind: 'pri', ic: 'search', fn: () => run('devdoctor', '', 'حلّال التعاريف') }]));
  if (list == null) { p.appendChild(emptyBox('cpu', 'جاري قراءة مدير الأجهزة…')); bg('devprob'); }
  else if (!list.length) p.appendChild(h('div', 'lrow ok', '<div class="mk">' + ic('check') + '</div><div class="grow"><b>مدير الأجهزة نظيف</b><div class="d">لا يوجد أي جهاز فيه مشكلة تعريف</div></div>'));
  else list.forEach(dv => {
    const dis = dv.code === 22;
    const row = h('div', 'lrow ' + (dis ? 'info' : 'bad')); row.style.alignItems = 'flex-start';
    row.innerHTML = '<div class="mk">' + ic(dis ? 'info' : 'alert') + '</div><div class="grow"><div class="row wrap" style="gap:8px"><b>' + esc(dv.name) + '</b><span class="code">Code ' + dv.code + '</span>' + (dv.mode ? '<span class="chip acc">' + esc(dv.mode) + '</span>' : '') + (dv.cls ? '<span class="chip">' + esc(dv.cls) + '</span>' : '') + '</div>' +
      '<div class="d" style="margin-top:3px">' + esc(dv.msg) + '</div>' + (dv.hw ? '<div class="small dim ltr mono" style="margin-top:3px;word-break:break-all">' + esc(dv.hw) + '</div>' : '') + '<div class="row wrap acts" style="margin-top:9px;gap:6px"></div></div>';
    const a = $('.acts', row);
    if (dv.fixLabel && !['reboot', 'bios', 'none'].includes(dv.fix)) a.appendChild(btn(dv.fixLabel, 'pri sm', 'wrench', () => run('devfix', 'auto|' + dv.id, 'إصلاح: ' + dv.name)));
    else if (dv.fixLabel) a.appendChild(h('span', 'chip warn', esc(dv.fixLabel)));
    if (dv.fix !== 'reinstall' && !dis) a.appendChild(btn('إعادة تعريف', 'sm', 'refresh', () => run('devfix', 'reinstall|' + dv.id, 'إعادة تعريف: ' + dv.name)));
    if (dv.hw) {
      a.appendChild(btn('جيب تعريفه من الإنترنت', 'pri sm', 'download', () => run('drvweb', dv.id, 'تعريف من الإنترنت: ' + dv.name)));
      [['mtp', 'اربطه MTP'], ['adb', 'اربطه ADB'], ['serial', 'اربطه COM']].forEach(x => a.appendChild(btn(x[1], 'sm', 'usb', () => run('drvbind', x[0] + '|' + dv.id, x[1] + ': ' + dv.name))));
      a.appendChild(btn('ابحث عن تعريفه', 'sm', 'ext', () => doItem({ u: 'https://www.catalog.update.microsoft.com/Search.aspx?q=' + encodeURIComponent(dv.hw), t: 'Microsoft Update Catalog' })));
      a.appendChild(btn('نسخ المعرّف', 'sm', 'copy', () => copyText(dv.hw)));
    }
    p.appendChild(row);
  });
  actionGroups(p, CAT.pc_drv.groups);
  const tip = h('div', 'blk a'); tip.style.marginTop = '18px'; tip.innerHTML = '<h4>معلومة</h4>اكتب رقم الكود في البحث (Ctrl+K) مثل <span class="code">Code 43</span> أو <span class="code">0x800f081f</span> ليظهر معناه وحلّه فوراً.'; p.appendChild(tip);
}

/* ---------- PC : protection ---------- */
function secPage(p) {
  const av = S.av;
  p.appendChild(pageHead('الحماية والفيروسات', 'Microsoft Defender — فحص، تحديث، وسجل التهديدات من مكان واحد', [{ label: 'تحديث الحالة', ic: 'refresh', fn: () => { bg('av'); toast('يُحدَّث…', '', 'acc', null, 1500); } }]));
  if (!av) { p.appendChild(emptyBox('shield', 'جاري قراءة حالة الحماية…')); bg('av'); }
  else {
    const open = new Set((av.threats || []).filter(t => t.open).map(t => (t.res || '').toLowerCase())).size;
    const good = av.defender && av.rt && !open, hero = h('div', 'hero');
    const st = !av.defender ? (av.products && av.products.length ? 'الحماية عبر برنامج آخر' : 'لا يوجد برنامج حماية فعّال') : open ? open + ' ملف مصاب موجود على الجهاز' : !av.rt ? 'الحماية الفورية مطفأة' : 'الجهاز محمي';
    hero.innerHTML = '<div class="ring"><svg viewBox="0 0 148 148"><circle class="tr" cx="74" cy="74" r="62"/><circle class="vl" cx="74" cy="74" r="62" stroke="' + (good ? 'var(--ok)' : av.defender || (av.products || []).length ? 'var(--warn)' : 'var(--bad)') + '" stroke-dasharray="390" stroke-dashoffset="0"/></svg><div class="num" style="color:' + (good ? 'var(--ok)' : 'var(--warn)') + '">' + ic(good ? 'shieldok' : 'shield').replace('class="ic"', 'class="ic" style="width:54px;height:54px"') + '</div></div>' +
      '<div><h1>' + esc(st) + '</h1><p>' + esc(av.defender ? 'Microsoft Defender' + (av.sigVer ? ' · التعريفات ' + av.sigVer : '') : (av.products || []).join(' · ') || 'افتح «أمن ويندوز» وفعّل الحماية') + '</p><div class="row wrap" id="secchips" style="gap:8px"></div></div>';
    p.appendChild(hero);
    const ch = $('#secchips', hero), chip = (t, k) => ch.appendChild(h('span', 'chip ' + k, esc(t)));
    if (av.defender) {
      chip(av.rt ? 'الحماية الفورية شغّالة' : 'الحماية الفورية مطفأة', av.rt ? 'ok' : 'bad');
      chip(av.sigAge < 0 ? 'التعريفات: غير معروف' : av.sigAge === 0 ? 'التعريفات محدّثة اليوم' : 'عمر التعريفات ' + av.sigAge + ' يوم', av.sigAge > 3 ? 'warn' : 'ok');
      chip(av.quickAge < 0 ? 'لم يُجرَ فحص سريع' : av.quickAge === 0 ? 'آخر فحص سريع: اليوم' : 'آخر فحص سريع قبل ' + av.quickAge + ' يوم', av.quickAge < 0 || av.quickAge > 14 ? 'warn' : 'ok');
      chip(av.fullAge < 0 ? 'لم يُجرَ فحص كامل' : 'آخر فحص كامل قبل ' + av.fullAge + ' يوم', av.fullAge < 0 ? '' : 'ok');
      if (av.tamper) chip('حماية العبث مفعّلة', 'ok');
    }
  }
  actionGroups(p, CAT.sec.groups);
  p.appendChild(h('h2', 'sec', 'سجل التهديدات'));
  const th = (av && av.threats) || [];
  if (!th.length) p.appendChild(h('div', 'lrow ok', '<div class="mk">' + ic('check') + '</div><div class="grow"><b>لا يوجد تهديدات مسجّلة</b><div class="d">سجل Defender فارغ</div></div>'));
  else {
    const c = h('div', 'card'); c.style.padding = '6px 8px';
    c.innerHTML = '<table class="t"><thead><tr><th>التاريخ</th><th>التهديد</th><th>الخطورة</th><th>الحالة</th><th>الملف</th></tr></thead><tbody>' + th.map(t => '<tr><td class="ltr" style="white-space:nowrap">' + esc(t.when) + '</td><td class="ltr"><b>' + esc(t.name) + '</b></td><td>' + esc(t.sev) + '</td><td><span class="chip ' + (t.open ? 'bad' : t.gone ? '' : 'ok') + '">' + esc(t.status) + '</span></td><td class="ltr small dim" style="word-break:break-all">' + esc(t.res) + '</td></tr>').join('') + '</tbody></table>';
    p.appendChild(c);
  }
  const tip = h('div', 'blk w'); tip.style.marginTop = '16px'; tip.innerHTML = '<h4>ملاحظة الورشة</h4>أدوات الفلاش تُصنَّف أحياناً إنذاراً كاذباً. لا تُطفئ الحماية كلها — استثنِ مجلد المحطة فقط من «التحسين ← إعدادات الفلاش». النسخ المكركة قد تكون مصابة فعلاً.'; p.appendChild(tip);
}

/* ---------- PHONE : device card ---------- */
function prefillFromCard() { /* the job form reads S.card when it opens */ }
function phonePage(p) {
  const d = S.card;
  p.appendChild(pageHead('بطاقة الجهاز', 'وصّل الجوال وفعّل «تصحيح USB» ثم اضغط قراءة الجهاز', [
    { label: 'قراءة الجهاز', kind: 'pri', ic: 'phone', fn: () => run('readdev', '', 'قراءة الجوال') },
    { label: 'adb devices', ic: 'list', fn: () => run('adb', 'devices', 'adb devices') },
    { label: 'إعادة تشغيل ADB', ic: 'refresh', fn: () => run('adb', 'killserver', 'إعادة تشغيل ADB') }]));
  const m = h('div'); m.id = 'modes'; p.appendChild(m); paintModes();
  const msg = { noadb: ['adb غير موجود', 'ثبّته من: البرامج ← «برامج الجوال»', 'bad'], none: ['لا يوجد جهاز عبر ADB', 'وصّل الجوال ومكّن تصحيح USB من خيارات المطوّر', 'warn'], unauthorized: ['غير مُصرَّح', 'وافق على «السماح بتصحيح USB» على شاشة الجوال', 'warn'], offline: ['الجهاز offline', 'بدّل الكابل أو اضغط «إعادة تشغيل ADB»', 'warn'] };
  if (!d) p.appendChild(emptyBox('phone', 'لم يُقرأ جوال بعد — اضغط «قراءة الجهاز»'));
  else if (msg[d.state]) p.appendChild(h('div', 'lrow ' + msg[d.state][2], '<div class="mk">' + ic('alert') + '</div><div class="grow"><b>' + msg[d.state][0] + '</b><div class="d">' + msg[d.state][1] + '</div></div>'));
  else {
    const kv = h('div', 'kv'); const add = (k, v, cls) => { if (v == null || v === '') return; kv.appendChild(h('div', 'k', '<small>' + esc(k) + '</small><b class="' + (/^[\x20-\x7E]+$/.test(String(v)) ? 'ltr ' : '') + (cls || '') + '" style="display:block">' + esc(v) + '</b>')); };
    if (d.state === 'fastboot') { add('الوضع', 'Fastboot'); add('المنتج', d.model); add('البوتلودر', d.lock); }
    else {
      add('الماركة', d.brand); add('الموديل', d.model); add('الاسم التجاري', d.market); add('الاسم البرمجي', d.dev); add('IMEI', d.imei);
      add('المنصّة', String(d.platType || '').toUpperCase() + (d.chip ? '  (' + d.chip + ')' : d.plat ? '  (' + d.plat + ')' : ''));
      add('أندرويد', d.android ? d.android + '  (SDK ' + d.sdk + ')' : ''); add('البناء', d.build); add('ترقيع الأمان', d.patch); add('البوتلودر', d.lock); add('الروت', d.root); add('البطارية', d.battery); add('المنطقة', d.region); add('السيريال', d.serial);
    }
    p.appendChild(kv);
    const code = String(d.dev || '').toLowerCase(), hit = (S.fault.devices || []).find(x => String(x.code).toLowerCase() === code);
    if (hit) { const b = h('div', 'blk g'); b.style.marginTop = '12px'; b.innerHTML = '<h4>معروف بأرشيف المحل</h4><b class="ltr" style="display:block">' + esc(hit.n) + ' — ' + esc(hit.chip) + '</b><div>الأدوات المجرَّبة عليه: <span class="ltr">' + esc((hit.tools || []).join(' · ')) + '</span></div>'; p.appendChild(b); }
  }
  actionGroups(p, [{ h: 'إجراءات على الجوال', items: [
    { fn: () => takeBackup(null), t: 'نسخة احتياطية للزبون', d: 'هوية الجهاز + NVRAM/EFS إن وُجد روت', ic: 'save' },
    { k: 'usbmtp', t: 'شغّل نقل الملفات من الكمبيوتر', d: 'لو الجوال على «شحن فقط» أو مقفول — عن طريق ADB', ic: 'usb' },
    { k: 'screenshot', t: 'لقطة شاشة', d: 'تُحفظ في Backups\\Customer', ic: 'camera' },
    { k: 'scrcpy', t: 'مرآة الشاشة (Scrcpy)', d: 'تحكّم بالجوال من الكمبيوتر', ic: 'monitor' },
    { k: 'adb', a: 'recovery', t: 'دخول Recovery', d: 'adb reboot recovery', ic: 'refresh' },
    { k: 'adb', a: 'bootloader', t: 'دخول Fastboot', d: 'adb reboot bootloader', ic: 'zap' },
    { k: 'adb', a: 'reboot', t: 'إعادة تشغيل الجوال', d: 'adb reboot', ic: 'power' }] },
  { h: 'Fastboot', items: [
    { k: 'fbinfo', t: 'معلومات Fastboot', d: 'getvar all — البوتلودر و ARB', ic: 'info' },
    { k: 'adb', a: 'fbreboot', t: 'الخروج من Fastboot', d: 'fastboot reboot', ic: 'power' },
    { k: 'fbflash', a: 'boot|', pick: 'img', t: 'تفليش boot.img', d: 'يتحقق من البوتلودر أولاً', ic: 'download', danger: true, pickConfirm: 'سيُفلَّش القسم boot بالملف:\n{p}\n\nتأكد أن الملف لنفس الموديل والإصدار تماماً — ملف خاطئ قد يمنع الإقلاع.\nخذ نسخة احتياطية أولاً.' },
    { k: 'fbflash', a: 'recovery|', pick: 'img', t: 'تفليش recovery.img', d: 'يتحقق من البوتلودر أولاً', ic: 'download', danger: true, pickConfirm: 'سيُفلَّش القسم recovery بالملف:\n{p}\n\nتأكد أن الملف لنفس الموديل تماماً.' }] }]);
}
function paintModes() {
  const m = $('#modes'); if (!m) return; m.innerHTML = '';
  const ph = (S.devices || []).filter(d => d.mode && !/UsbDk/.test(d.mode));
  const c = h('div', 'card'); c.style.marginBottom = '14px';
  c.innerHTML = '<div class="cardh">' + ic('zap') + '<span>كاشف وضع الفلاش</span><span class="chip ok sp"><span class="dot"></span>يراقب دائماً</span></div>';
  if (!ph.length) c.appendChild(h('div', 'small dim', 'وصّل الجوال بأي وضع (BROM · Preloader · EDL 9008 · Download · Fastboot · ADB) — يظهر هنا فوراً مع المنفذ وحالة التعريف، وتسمع تنبيهاً.'));
  ph.forEach(d => c.appendChild(h('div', 'devrow', '<span class="chip ' + (d.ok ? 'ok' : 'bad') + '">' + (d.ok ? 'التعريف ✔' : 'التعريف ناقص') + '</span><div class="grow"><b class="ltr">' + esc(d.mode) + (d.com ? '   ·   ' + esc(d.com) : '') + '</b><small class="ltr">' + esc(d.name) + '</small></div>')));
  if (S.usbLog.length) {
    const lg = h('div', 'small'); lg.style.marginTop = '8px';
    lg.innerHTML = S.usbLog.slice(0, 5).map(e => '<div class="row" style="gap:8px;padding:2px 0"><span class="dim ltr mono">' + esc(e.t) + '</span><span style="color:var(--' + (e.ev === 'in' ? (e.ok ? 'ok' : 'bad') : 'dim') + ')">' + (e.ev === 'in' ? '▲ دخل' : '▼ خرج') + '</span><span class="ltr">' + esc(e.mode) + (e.com ? ' · ' + esc(e.com) : '') + (e.ev === 'out' && e.sec >= 0 ? '  (' + e.sec + ' ث)' : '') + '</span></div>').join('');
    c.appendChild(lg);
  }
  m.appendChild(c);
}

/* ---------- PHONE : drivers ---------- */
function phDrvPage(p) {
  p.appendChild(pageHead('تعاريف الجوال', 'ما المثبّت وما الناقص لكل شركة — وزر تثبيت جنب كل ناقص', [{ label: 'افحص التعاريف', kind: 'pri', ic: 'search', fn: () => run('drvhealth', '', 'صحة تعاريف الجوال') }]));
  const rows = S.drvhealth;
  if (!rows) { p.appendChild(emptyBox('usb', 'اضغط «افحص التعاريف» لمعرفة الناقص')); if (!S.started.drvhealth) { S.started.drvhealth = 1; run('drvhealth', '', 'صحة تعاريف الجوال'); } }
  else {
    const g = h('div'); g.style.cssText = 'display:grid;grid-template-columns:repeat(auto-fill,minmax(330px,1fr));gap:8px';
    rows.forEach(r => {
      const k = r.ok ? 'ok' : r.info ? 'info' : 'bad', row = h('div', 'lrow ' + k); row.style.marginBottom = '0';
      row.innerHTML = '<div class="mk">' + ic(r.ok ? 'check' : r.info ? 'info' : 'x') + '</div><div class="grow"><b class="ltr">' + esc(r.t) + '</b> <span class="small dim ltr">' + esc(r.d) + '</span><div class="d ltr">' + esc(r.detail) + '</div></div>';
      if (!r.ok && !r.info) row.appendChild(btn('تثبيت', 'pri sm', 'download', () => { run('drvfix', r.k, 'تثبيت تعريف ' + r.t); run('drvhealth', '', 'صحة تعاريف الجوال'); }));
      g.appendChild(row);
    });
    p.appendChild(g);
  }
  const brand = (S.fault.drivers || []).map(d => ({ u: d.u, t: 'تعريف ' + d.brand, d: d.t }));
  actionGroups(p, [
    { h: 'إصلاح الاتصال', items: [
      { k: 'samfix', t: 'إصلاح سامسونج / MTP الجذري', d: 'يجد السبب ويزيله + تقرير', ic: 'wrench' },
      { k: 'fixmtp', t: 'إصلاح MTP + الحارس', d: 'يحل العلامة الصفراء ويركّب الحارس', ic: 'usb' },
      { k: 'usbdk', t: 'إصلاح UsbDk لـ Chimera', d: 'يزيل النسخة الغريبة بأمان', ic: 'shield', confirm: 'سيُزال تعريف UsbDk الحالي بأمان (مع تنظيف الفلتر).\nبعدها: أعد التشغيل ← افتح Chimera كمسؤول ← Settings ← Drivers ← ثبّت UsbDk.' },
      { k: 'watcher', t: 'تركيب حارس MTP', d: 'تعريف تلقائي عند التوصيل', ic: 'eye' },
      { k: 'unwatch', t: 'إزالة الحارس', d: '', ic: 'x' },
      { k: 'drvpacks', t: 'تثبيت INF من مجلد Drivers', d: 'ضع تعاريفك بالمجلد أولاً', ic: 'package' },
      { folder: 'drivers', t: 'فتح مجلد التعاريف', d: '', ic: 'folder' }] },
    { h: 'تحميل تعاريف الشركات (رسمي / موثّق)', items: brand },
    { h: 'أدوات رسمية', items: [
      { u: 'https://www.3u.com/productsWin', t: '3uTools (آيفون)', d: 'إدارة وفلاشة آيفون' },
      { u: 'https://www.miui.com/unlock/index.html', t: 'Mi Unlock (شاومي)', d: 'فك بوتلودر رسمي' },
      { u: 'https://www.hovatek.com/forum/thread-440.html', t: 'دليل تثبيت تعريف غير موقّع', d: 'Hovatek' }] }]);
}

/* ---------- PHONE : fault reference ---------- */
function refPage(p) {
  p.appendChild(pageHead('مرجع الأعطال', 'حلول موثّقة بالأداة والطريقة والمخاطر — من أرشيف اليمان والمصادر'));
  const bar = h('div', 'row wrap'); bar.style.marginBottom = '12px';
  const seg = h('div', 'seg'); [['phone', 'أعطال الجوال'], ['pc', 'الدونغلات وويندوز']].forEach(x => { const b = h('button', S.refTab === x[0] ? 'on' : '', x[1]); b.onclick = () => { S.refTab = x[0]; S.refOpen = null; show('ph_ref'); }; seg.appendChild(b); });
  const inp = h('input', 'in'); inp.placeholder = 'ابحث: موديل · اسم برمجي · عرَض · رسالة خطأ…'; inp.value = S.refQ; inp.style.maxWidth = '420px';
  bar.appendChild(seg); bar.appendChild(inp); p.appendChild(bar);
  const sp = h('div', 'split'), lst = h('div', 'lst'), det = h('div', 'det card'); sp.appendChild(lst); sp.appendChild(det); p.appendChild(sp);
  const sevT = { 3: ['حرج', 'bad'], 2: ['متوسط', 'warn'], 1: ['معلومة', 'acc'] };
  const showF = f => {
    S.refOpen = f; $$('.ritem', lst).forEach(e => e.classList.toggle('on', e._f === f));
    const blk = (cls, t, body) => '<div class="blk ' + cls + '"><h4>' + t + '</h4>' + body + '</div>';
    det.innerHTML = '<div class="small" style="color:var(--accent2);font-weight:600">' + esc(f.cat) + ' › ' + esc(f.sub) + '</div><h2 style="margin:2px 0 12px;font-size:20px">' + esc(f.title) + '</h2>' +
      ((f.tool || []).length ? '<div class="row wrap" style="margin-bottom:10px;gap:6px">' + f.tool.map(t => '<span class="chip ok">' + esc(t) + '</span>').join('') + '</div>' : '') +
      ((f.symptoms || []).length ? blk('w', 'الأعراض', f.symptoms.map(s => '<div>•  ' + esc(s) + '</div>').join('')) : '') +
      (f.cause ? blk('', 'السبب', esc(f.cause)) : '') +
      ((f.steps || []).length ? blk('a', 'الحل خطوة بخطوة', '<ol>' + f.steps.map(s => '<li>' + esc(s) + '</li>').join('') + '</ol>') : '') +
      (f.tip ? blk('g', 'ملاحظة تقنية', esc(f.tip)) : '') + (f.warn ? blk('r', 'تحذير', esc(f.warn)) : '') +
      ((f.refs || []).length ? '<div class="small dim">المصادر: ' + esc(f.refs.join('  ·  ')) + '</div>' : '');
    const cp = btn('نسخ الحل', 'sm', 'copy', () => copyText(f.title + '\n\nالسبب: ' + f.cause + '\n\nالحل:\n' + (f.steps || []).map((s, i) => (i + 1) + '. ' + s).join('\n'))); cp.style.marginTop = '10px'; det.appendChild(cp);
  };
  const paint = () => {
    lst.innerHTML = ''; const q = norm(inp.value).split(' ').filter(Boolean);
    if (q.length) (S.fault.devices || []).filter(d => q.every(w => norm(d.n + ' ' + d.code + ' ' + d.chip).includes(w))).forEach(d => lst.appendChild(h('div', 'ritem', '<b>' + esc(d.n) + '  <span class="ltr dim">(' + esc(d.code) + ')</span></b><small class="ltr">' + esc(d.chip + '  ·  ' + String(d.plat).toUpperCase() + '  ·  ' + (d.tools || []).join(', ')) + '</small>')));
    const items = (S.fault[S.refTab] || []).filter(f => !q.length || q.every(w => norm(f.title + ' ' + f.cause + ' ' + f.sub + ' ' + f.cat + ' ' + (f.symptoms || []).join(' ') + ' ' + (f.steps || []).join(' ') + ' ' + (f.tool || []).join(' ')).includes(w)));
    items.forEach(f => { const b = h('button', 'ritem', '<div class="row" style="gap:6px"><span class="chip ' + sevT[f.sev][1] + '" style="padding:0 7px;font-size:10.5px">' + sevT[f.sev][0] + '</span><b>' + esc(f.title) + '</b></div><small>' + esc(f.cat + ' › ' + f.sub) + '</small>'); b._f = f; b.onclick = () => showF(f); lst.appendChild(b); });
    if (!lst.childElementCount) lst.appendChild(emptyBox('search', 'لا نتائج'));
  };
  inp.oninput = () => { S.refQ = inp.value; paint(); };
  paint();
  if (S.refOpen) showF(S.refOpen); else det.innerHTML = '<div class="empty" style="border:0">' + ic('book') + '<div>اختر عطلاً من القائمة، أو ابحث بالموديل / الاسم البرمجي / رسالة الخطأ</div></div>';
}

/* ---------- SHOP : jobs ---------- */
const JOB_STATES = [
  { k: 'received', t: 'استلام', col: 'var(--accent)', chip: 'acc', next: 'working', nt: 'بدء العمل' },
  { k: 'working', t: 'قيد العمل', col: 'var(--warn)', chip: 'warn', next: 'ready', nt: 'جاهز ✓' },
  { k: 'ready', t: 'جاهز للتسليم', col: 'var(--ok)', chip: 'ok', next: 'delivered', nt: 'تسليم للزبون' },
  { k: 'delivered', t: 'مُسلَّم', col: 'var(--dim)', chip: '', next: '', nt: '' }];
function jobState(j) { return JOB_STATES.find(s => s.k === (j.status || 'delivered')) || JOB_STATES[3]; }
function upsertJob(j) { const i = S.jobs.findIndex(x => String(x.id) === String(j.id) && x.date === j.date); if (i >= 0) S.jobs[i] = j; else S.jobs.push(j); navBadges(); if (S.page === 'jobs') show('jobs'); if (S.page === 'home') paintHomeSide(); }
function saveJob(j) { return api('/api/job', { job: j }).then(r => { upsertJob(r.job); return r.job; }).catch(e => { toast('تعذّر حفظ العملية', String(e.message || e), 'bad'); throw e; }); }
function takeBackup(job) {
  S.pendingBackupJob = job ? { id: job.id, date: job.date } : null;
  const name = job ? job.name : (S.card && S.card.name) || 'زبون';
  run('backup', name || 'زبون', 'نسخة احتياطية · ' + (name || 'زبون'));
}
function onBackup(d) {
  S.lastBackup = d.path;
  const pj = S.pendingBackupJob; S.pendingBackupJob = null;
  if (pj) {
    const j = S.jobs.find(x => String(x.id) === String(pj.id) && x.date === pj.date);
    if (j) { const n = Object.assign({}, j, { backup: d.path, noBackup: false }); if (!n.imei && d.imei) n.imei = d.imei; if (n.status === 'received') n.status = 'working'; saveJob(n).then(() => toast('النسخة مربوطة بالعملية #' + n.id, 'صارت «قيد العمل»', 'ok')); return; }
  }
  toast('انتهت النسخة الاحتياطية', String(d.path).split(/[\\/]/).pop(), 'ok', { label: 'فتح المجلد', fn: () => api('/api/open', { path: d.path }).catch(() => { }) });
}
async function backupGuard(who) {
  return modal({ title: 'حارس النسخة الاحتياطية', icon: 'save', text: 'لا توجد نسخة احتياطية لهذا الجهاز' + (who ? ' (' + who + ')' : '') + '.\n\nأي فلاش أو فورمات قد يمسح IMEI و NVRAM/EFS — وبدون نسخة لا يرجعان كما كانا.',
    buttons: [{ label: 'خذ نسخة الآن', kind: 'pri', value: 'take' }, { label: 'تابع بدون نسخة (هاردوير / لا يقلع)', kind: 'warn', value: 'skip' }, { label: 'رجوع', value: null }] });
}
async function setJobStatus(j, k) {
  const n = Object.assign({}, j);
  if (k === 'working' && !n.backup && !n.noBackup) {
    const g = await backupGuard((n.name || '') + ' — ' + (n.model || ''));
    if (!g) return;
    if (g === 'take') { toast('وصّل الجوال وفعّل تصحيح USB', 'تتحوّل العملية «قيد العمل» عند انتهاء النسخة', 'acc'); takeBackup(n); return; }
    n.noBackup = true;
  }
  if (k === 'delivered') {
    const rest = num(n.price) - num(n.paid);
    if (rest > 0) {
      const r = await modal({ title: 'تسليم — الباقي على الزبون: ' + rest, icon: 'info', text: 'هل دفع الزبون الباقي؟', buttons: [{ label: 'نعم — سجّل مسدَّد', kind: 'pri', value: 'paid' }, { label: 'لا — يبقى ديناً', kind: 'warn', value: 'debt' }, { label: 'رجوع', value: null }] });
      if (!r) return; if (r === 'paid') n.paid = String(n.price);
    }
    n.deliveredAt = nowS(); n.lock = '';
  }
  if (k === 'ready') n.readyAt = nowS();
  n.status = k;
  const sv = await saveJob(n);
  if (k === 'ready' && sv.phone && await confirmBox('الجهاز جاهز', 'ترسل واتساب للزبون أن جهازه جاهز؟', 'أرسل واتساب', 'pri')) sendWhatsApp(sv, 'ready');
}
function waNumber(p) { let n = String(p || '').replace(/[^\d]/g, ''); if (n.startsWith('00')) n = n.slice(2); else if (n.startsWith('0')) n = '90' + n.slice(1); else if (n.length === 10 && n.startsWith('5')) n = '90' + n; return n; }
function waMessage(j, kind) {
  kind = kind || jobState(j).k; const id = j.id ? ' — رقم الإيصال #' + j.id : '', rest = num(j.price) - num(j.paid); let m;
  if (kind === 'received') { m = 'مرحباً ' + j.name + '،\nاستلمنا جهازك ' + j.model + id + '.'; if (j.fault) m += '\nالعطل: ' + j.fault; if (num(j.price) > 0) m += '\nالسعر المتفق: ' + j.price; m += '\nنرسل لك رسالة فور جاهزيته.'; }
  else if (kind === 'working') m = 'مرحباً ' + j.name + '،\nجهازك ' + j.model + ' قيد الإصلاح الآن' + id + '.';
  else if (kind === 'ready') { m = 'مرحباً ' + j.name + '،\nجهازك ' + j.model + ' جاهز للاستلام' + id + '.'; if (j.work) m += '\nالعمل: ' + j.work; if (num(j.price) > 0) m += '\nالمبلغ: ' + j.price + (rest > 0 ? ' — المتبقّي: ' + rest : ' — مسدَّد'); if (num(j.warrantyDays) > 0) m += '\nالضمان: ' + j.warrantyDays + ' يوم من يوم الاستلام'; m += '\nلا تنسَ الإيصال.'; }
  else { m = 'شكراً ' + j.name + ' لثقتك بنا.'; if (num(j.warrantyDays) > 0) { const b = new Date(j.deliveredAt || Date.now()); b.setDate(b.getDate() + Math.round(num(j.warrantyDays))); m += '\nضمان جهازك ' + j.model + ': ' + j.warrantyDays + ' يوم لغاية ' + fmtDate(b).slice(0, 10) + id + '.'; } }
  return m + '\n— ' + (S.cfg.shop || '') + (S.cfg.tel ? ' · ' + S.cfg.tel : '');
}
function sendWhatsApp(j, kind) {
  const n = waNumber(j.phone); if (n.length < 10) { toast('رقم الهاتف غير صالح', j.phone || '', 'bad'); return; }
  api('/api/url', { u: 'https://wa.me/' + n + '?text=' + encodeURIComponent(waMessage(j, kind)) }).then(() => toast('فُتح واتساب', j.name || '', 'ok', null, 2500)).catch(() => toast('تعذّر فتح واتساب', '', 'bad'));
}
function printReceipt(j) {
  const st = jobState(j), rest = num(j.price) - num(j.paid), terms = String(S.cfg.terms || '').split(/\r?\n/).filter(x => x.trim());
  const row = (k, v, ltr) => String(v == null ? '' : v).trim() ? '<tr><th>' + esc(k) + '</th><td' + (ltr ? ' class="ltr"' : '') + '>' + esc(v) + '</td></tr>' : '';
  const copy = (title, shop) => '<div class="copy"><div class="hd"><div><div class="shop">' + esc(S.cfg.shop) + '</div><div class="sub">' + esc(S.cfg.addr) + ' · <bdi dir="ltr">' + esc(S.cfg.tel) + '</bdi></div></div><div class="tk"><div class="ttl">' + title + '</div><div class="no"><bdi dir="ltr">#' + esc(j.id) + '</bdi></div><div class="sub"><bdi dir="ltr">' + esc(fmtDate(j.date)) + '</bdi></div></div></div><table>' +
    row('الزبون', j.name) + row('الهاتف', j.phone, 1) + row('الجهاز', j.model) + row('IMEI', j.imei, 1) + row('العطل', j.fault) + row('الملحقات', j.acc) + row('حالة الجهاز', j.cond) + row('العمل', j.work) + (shop ? row('رمز القفل', j.lock, 1) : '') +
    '<tr><th>المبلغ</th><td>السعر <b>' + esc(j.price || 0) + '</b> &nbsp;·&nbsp; المقبوض <b>' + esc(j.paid || 0) + '</b> &nbsp;·&nbsp; الباقي <b>' + rest + '</b></td></tr>' + row('الضمان', num(j.warrantyDays) > 0 ? j.warrantyDays + ' يوم من يوم التسليم' : 'بدون') + row('الحالة', st.t) + '</table>' +
    (!shop && terms.length ? '<ul class="terms">' + terms.map(t => '<li>' + esc(t) + '</li>').join('') + '</ul>' : '') + '<div class="sig"><span>توقيع الزبون: ..................</span><span>توقيع المحل: ..................</span></div></div>';
  const css = '@page{size:A4;margin:9mm}*{box-sizing:border-box}body{margin:0;direction:rtl;font-family:Tahoma,"Segoe UI",Arial,sans-serif;color:#111;font-size:10.5pt}.copy{height:133mm;border:1.4px solid #222;border-radius:3mm;padding:5mm 6mm;overflow:hidden;position:relative}.hd{display:flex;justify-content:space-between;align-items:flex-start;border-bottom:1.4px solid #222;padding-bottom:2.5mm;margin-bottom:2.5mm}.shop{font-size:17pt;font-weight:bold}.sub{font-size:9pt;color:#444}.tk{text-align:left}.ttl{font-size:9.5pt;border:1px solid #222;padding:.5mm 2mm;display:inline-block}.no{font-size:18pt;font-weight:bold}table{width:100%;border-collapse:collapse}th{width:24mm;text-align:right;color:#444;font-weight:normal;padding:1mm 0;vertical-align:top}td{padding:1mm 0;border-bottom:1px dotted #bbb}.ltr{direction:ltr;text-align:right}.terms{margin:2mm 0 0;padding-right:5mm;font-size:8.5pt;color:#333}.sig{position:absolute;bottom:4mm;left:6mm;right:6mm;display:flex;justify-content:space-between;font-size:9pt}.cut{border-top:2px dashed #555;margin:4mm 0;text-align:center;font-size:8.5pt;color:#555;line-height:0}.cut span{background:#fff;padding:0 3mm}';
  const html = '<!doctype html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>إيصال #' + esc(j.id) + '</title><style>' + css + '</style></head><body>' + copy('نسخة المحل', true) + '<div class="cut"><span>✂ قص هنا</span></div>' + copy('نسخة الزبون', false) + '</body></html>';
  const old = $('#printframe'); if (old) old.remove();
  const f = document.createElement('iframe'); f.id = 'printframe'; f.style.cssText = 'position:fixed;width:0;height:0;border:0;inset-inline-end:0;bottom:0';
  f.onload = () => { setTimeout(() => { try { f.contentWindow.focus(); f.contentWindow.print(); } catch (e) { toast('تعذّرت الطباعة', String(e.message || e), 'bad'); } }, 250); };
  f.srcdoc = html; document.body.appendChild(f);
  return html;
}
function jobForm(j) {
  const isNew = !j; const c = S.card && S.card.state === 'ok' ? S.card : null;
  j = j || { status: 'received', name: '', phone: '', model: c ? (c.market || c.name || c.model || '') : '', imei: c ? (c.imei || '') : '', fault: '', acc: '', cond: '', lock: '', work: '', price: '', paid: '', warrantyDays: '0', backup: S.lastBackup || '' };
  const f = (id, label, val, ltr, area) => '<div class="fg"><label class="f">' + label + '</label>' + (area ? '<textarea class="in" id="jf_' + id + '">' + esc(val || '') + '</textarea>' : '<input class="in' + (ltr ? ' ltr' : '') + '" id="jf_' + id + '" value="' + esc(val || '') + '"' + (ltr ? ' dir="ltr"' : '') + '>') + '</div>';
  const html = '<div class="cols2">' + f('name', 'اسم الزبون', j.name) + f('phone', 'رقم الهاتف', j.phone, 1) + '</div><div class="cols2">' + f('model', 'موديل الجهاز', j.model) + f('imei', 'IMEI (من الملصق أو *#06#)', j.imei, 1) + '</div>' + f('fault', 'العطل', j.fault) +
    '<div class="cols2">' + f('acc', 'الملحقات المستلمة (شاحن · كفر · شريحة)', j.acc) + f('cond', 'حالة الجهاز عند الاستلام', j.cond) + '</div>' + f('lock', 'رمز قفل الشاشة — اختياري (يظهر بنسخة المحل فقط ويُمسح تلقائياً عند التسليم)', j.lock, 1) + f('work', 'ما تم عمله', j.work, 0, 1) +
    '<div class="cols2">' + f('price', 'السعر المتفق', j.price, 1) + f('paid', 'المقبوض', j.paid, 1) + '</div><div class="cols2">' + f('warrantyDays', 'الضمان بالأيام (يبدأ من التسليم)', j.warrantyDays, 1) + '<div class="fg"><label class="f">الحالة</label><div class="seg" id="jf_st"></div></div></div>' +
    '<div class="blk ' + (j.backup ? 'g' : 'w') + '" style="margin:0"><h4>النسخة الاحتياطية</h4>' + (j.backup ? '✔ مأخوذة: <span class="ltr">' + esc(String(j.backup).split(/[\\/]/).pop()) + '</span>' : 'لا توجد نسخة احتياطية — يسألك الحارس عند الحفظ') + '</div>';
  let st = j.status || 'delivered';
  modal({ title: isNew ? 'عملية جديدة' : 'تعديل العملية #' + (j.id || ''), icon: 'clipboard', wide: true, html, onOpen: m => {
    const seg = $('#jf_st', m); JOB_STATES.forEach(s => { const b = h('button', s.k === st ? 'on' : '', s.t); b.type = 'button'; b.onclick = () => { st = s.k; $$('button', seg).forEach(x => x.classList.toggle('on', x === b)); }; seg.appendChild(b); });
  }, buttons: [{ label: isNew ? 'حفظ العملية' : 'حفظ التعديل', kind: 'pri', onClick: m => {
    const g = id => $('#jf_' + id, m).value.trim();
    if (!g('name') && !g('model')) { toast('اكتب اسم الزبون أو الموديل على الأقل', '', 'warn'); return false; }
    const n = Object.assign({}, j, { name: g('name'), phone: g('phone'), model: g('model'), imei: g('imei'), fault: g('fault'), acc: g('acc'), cond: g('cond'), lock: g('lock'), work: g('work'), price: g('price'), paid: g('paid'), warrantyDays: g('warrantyDays') || '0' });
    setTimeout(() => finishJobSave(n, j, st, isNew), 0);
  } }, { label: 'إلغاء' }] });
}
async function finishJobSave(n, old, st, isNew) {
  let wantBackup = false;
  if (isNew && !n.backup && (st === 'received' || st === 'working')) {
    const g = await backupGuard(n.name); if (!g) { jobForm(Object.assign(n, { status: st })); return; }
    if (g === 'take') wantBackup = true; else n.noBackup = true;
  }
  if (isNew) { n.date = nowS(); n.status = st; if (st === 'ready') n.readyAt = nowS(); if (st === 'delivered') { n.deliveredAt = nowS(); n.lock = ''; } const sv = await saveJob(n); S.lastBackup = null;
    if (wantBackup) { toast('وصّل الجوال وفعّل تصحيح USB', 'النسخة تُربط بالعملية #' + sv.id + ' تلقائياً', 'acc'); takeBackup(sv); }
    if (st !== 'delivered' && await confirmBox('انحفظت العملية #' + sv.id, 'تطبع إيصال الاستلام؟ (نسخة للمحل ونسخة للزبون)', 'اطبع الإيصال', 'pri')) printReceipt(sv);
    return; }
  const cur = old.status || 'delivered';
  n.status = cur; const sv = await saveJob(n);
  if (st !== cur) await setJobStatus(sv, st);
}
function jobCard(j) {
  const st = jobState(j), rest = num(j.price) - num(j.paid), c = h('div', 'job'); c.style.borderInlineStart = '3px solid ' + st.col;
  let al = '';
  if (st.k === 'ready' && j.readyAt && daysSince(j.readyAt) >= 3) al = '<div class="al" style="color:var(--warn)">جاهز منذ ' + daysSince(j.readyAt) + ' يوم ولم يُستلم — ذكّر الزبون</div>';
  else if (st.k !== 'delivered' && daysSince(j.date) >= 1) al = '<div class="al ' + (daysSince(j.date) >= 5 ? '' : 'dim') + '"' + (daysSince(j.date) >= 5 ? ' style="color:var(--warn)"' : '') + '>بالمحل منذ ' + daysSince(j.date) + ' يوم</div>';
  if (st.k === 'delivered' && num(j.warrantyDays) > 0) { const b = new Date(j.deliveredAt || j.date); b.setDate(b.getDate() + Math.round(num(j.warrantyDays))); const left = Math.ceil((b - Date.now()) / 864e5); al += '<div class="al" style="color:var(--' + (left >= 0 ? 'ok' : 'dim') + ')">' + (left >= 0 ? 'الضمان ساري — يبقى ' + left + ' يوم' : 'انتهى الضمان') + '</div>'; }
  if (j.noBackup) al += '<div class="al" style="color:var(--bad)">اشتُغل بدون نسخة احتياطية</div>';
  c.innerHTML = '<div class="hd"><span class="id">#' + esc(j.id || '—') + '</span><b class="grow">' + esc(j.name || '—') + '</b><span class="chip ' + (rest > 0 ? 'warn' : 'ok') + '">' + (rest > 0 ? 'باقي ' + rest : 'مسدَّد') + '</span></div>' +
    '<div class="m"><b style="color:var(--text);font-weight:600">' + esc(j.model || '') + '</b>' + (j.fault ? ' — ' + esc(j.fault) : '') + '</div>' +
    '<div class="m ltr" style="text-align:end">' + esc([fmtDate(j.date), j.phone, j.imei ? 'IMEI ' + j.imei : ''].filter(Boolean).join('  ·  ')) + '</div>' +
    (j.work ? '<div class="m">العمل: ' + esc(j.work) + '</div>' : '') + (j.acc ? '<div class="m">الملحقات: ' + esc(j.acc) + '</div>' : '') + al + '<div class="ft"></div>';
  const ft = $('.ft', c);
  if (st.next) ft.appendChild(btn(st.nt, 'soft sm', null, () => setJobStatus(j, st.next)));
  ft.appendChild(btn('إيصال', 'sm', 'printer', () => printReceipt(j)));
  if (j.phone) ft.appendChild(btn('واتساب', 'sm', 'msg', () => sendWhatsApp(j)));
  ft.appendChild(btn('تعديل', 'sm', 'edit', () => jobForm(j)));
  if (j.lock) { const lb = btn('رمز القفل ••••', 'sm', 'lock', () => { $('span', lb).textContent = 'رمز القفل: ' + j.lock; }); ft.appendChild(lb); }
  if (j.backup) ft.appendChild(btn('النسخة', 'sm', 'folder', () => api('/api/open', { path: j.backup }).catch(() => toast('المجلد غير موجود', '', 'warn'))));
  else if (st.k !== 'delivered') ft.appendChild(btn('خذ نسخة', 'sm', 'save', () => takeBackup(j)));
  return c;
}
function jobsPage(p) {
  p.appendChild(pageHead('سجل الزبائن', 'من الاستلام إلى التسليم — إيصال مطبوع، واتساب، وضمان', [
    { label: 'عملية جديدة', kind: 'pri', ic: 'plus', fn: () => jobForm(null) },
    { label: 'تصدير CSV', ic: 'download', fn: () => api('/api/jobs/export', {}).then(r => toast('صُدِّر', r.name || '', 'ok')).catch(() => toast('لا يوجد ما يُصدَّر', '', 'warn')) }]));
  const J = S.jobs, m0 = new Date(); m0.setDate(1); m0.setHours(0, 0, 0, 0);
  const mj = J.filter(j => new Date(j.date) >= m0), due = J.reduce((a, j) => a + Math.max(0, num(j.price) - num(j.paid)), 0);
  const stats = h('div', 'stats');
  [['قيد العمل', J.filter(j => ['received', 'working'].includes(jobState(j).k)).length], ['جاهز ينتظر الزبون', J.filter(j => jobState(j).k === 'ready').length], ['عمليات هذا الشهر', mj.length, 'المتفق ' + mj.reduce((a, j) => a + num(j.price), 0)], ['ديون على الزبائن', due]].forEach(x => stats.appendChild(h('div', 'stat', '<small>' + x[0] + '</small><b>' + esc(x[1]) + '</b>' + (x[2] ? '<em>' + esc(x[2]) + '</em>' : ''))));
  p.appendChild(stats);
  const bar = h('div', 'row wrap'); bar.style.marginBottom = '12px';
  const seg = h('div', 'seg'); [['board', 'اللوحة'], ['all', 'كل العمليات'], ['delivered', 'المُسلَّمة'], ['debt', 'الديون']].forEach(x => { const b = h('button', S.jobTab === x[0] ? 'on' : '', x[1]); b.onclick = () => { S.jobTab = x[0]; show('jobs'); }; seg.appendChild(b); });
  const inp = h('input', 'in'); inp.placeholder = 'ابحث: اسم · هاتف · موديل · IMEI · رقم الإيصال'; inp.value = S.jobQ; inp.style.maxWidth = '380px';
  bar.appendChild(seg); bar.appendChild(inp); p.appendChild(bar);
  const host = h('div'); p.appendChild(host);
  const paint = () => {
    host.innerHTML = ''; const q = norm(inp.value).split(' ').filter(Boolean);
    const match = j => !q.length || q.every(w => norm([j.id, j.name, j.phone, j.model, j.imei, j.fault, j.work, j.acc].join(' ')).includes(w));
    const sorted = J.filter(match).sort((a, b) => String(b.date).localeCompare(String(a.date)));
    if (S.jobTab === 'board' && !q.length) {
      const bd = h('div', 'board');
      JOB_STATES.slice(0, 3).forEach(s => { const col = h('div', 'col'), items = sorted.filter(j => jobState(j).k === s.k); col.innerHTML = '<h3><i style="background:' + s.col + '"></i>' + s.t + '<em>' + items.length + '</em></h3>'; items.forEach(j => col.appendChild(jobCard(j))); if (!items.length) col.appendChild(h('div', 'small dim', 'لا يوجد')); bd.appendChild(col); });
      host.appendChild(bd);
    } else {
      let l = sorted; if (!q.length) { if (S.jobTab === 'delivered') l = l.filter(j => jobState(j).k === 'delivered'); if (S.jobTab === 'debt') l = l.filter(j => num(j.price) - num(j.paid) > 0); }
      if (!l.length) host.appendChild(emptyBox('clipboard', 'لا توجد عمليات'));
      const g = h('div'); g.style.cssText = 'display:grid;grid-template-columns:repeat(auto-fill,minmax(340px,1fr));gap:10px'; l.slice(0, 300).forEach(j => { const c = jobCard(j); c.style.marginBottom = '0'; g.appendChild(c); }); host.appendChild(g);
    }
  };
  inp.oninput = () => { S.jobQ = inp.value; paint(); };
  paint();
}

/* ---------- SYSTEM : reports ---------- */
function reportsPage(p) {
  p.appendChild(pageHead('التقارير', 'كل تقارير الفحص والإصلاح — من الأحدث', [{ label: 'مجلد التقارير', ic: 'folder', fn: () => api('/api/open', { what: 'logs' }).catch(() => { }) }]));
  const sp = h('div', 'split'), lst = h('div', 'lst'), det = h('div', 'det card'); sp.appendChild(lst); sp.appendChild(det); p.appendChild(sp);
  det.innerHTML = '<div class="empty" style="border:0">' + ic('file') + '<div>اختر تقريراً لعرضه</div></div>';
  const open = name => {
    $$('.ritem', lst).forEach(e => e.classList.toggle('on', e._n === name));
    det.innerHTML = '<div class="small dim">يُحمَّل…</div>';
    api('/api/report?name=' + encodeURIComponent(name)).then(r => {
      det.innerHTML = '<div class="row" style="margin-bottom:10px"><b class="ltr grow">' + esc(name) + '</b></div><pre class="rep"></pre>';
      const row = $('.row', det); row.appendChild(btn('نسخ', 'sm', 'copy', () => copyText(r.text))); row.appendChild(btn('فتح الملف', 'sm', 'ext', () => api('/api/open', { report: name }).catch(() => { })));
      const pre = $('pre', det); String(r.text || '').split(/\r?\n/).forEach(l => { const d = document.createElement('div'); d.textContent = l; if (/✖/.test(l)) d.style.color = 'var(--bad)'; else if (/⚠/.test(l)) d.style.color = 'var(--warn)'; else if (/✔/.test(l)) d.style.color = 'var(--ok)'; else if (/^■|^\[/.test(l)) { d.style.color = 'var(--accent2)'; d.style.fontWeight = '700'; } pre.appendChild(d); });
      if (r.truncated) pre.appendChild(h('div', 'dim', '… الملف أطول — افتحه كاملاً من «فتح الملف»'));
    }).catch(() => { det.innerHTML = '<div class="empty" style="border:0">تعذّر فتح التقرير</div>'; });
  };
  const paint = list => {
    lst.innerHTML = ''; if (!list.length) { lst.appendChild(emptyBox('file', 'لا توجد تقارير بعد — شغّل أي فحص')); return; }
    list.forEach(f => { const b = h('button', 'ritem', '<b class="ltr" style="display:block">' + esc(f.name) + '</b><small class="ltr">' + esc(f.when) + '  ·  ' + f.kb + ' KB</small>'); b._n = f.name; b.onclick = () => open(f.name); lst.appendChild(b); });
    if (S.openReport) { const n = S.openReport; S.openReport = null; if (list.some(f => f.name === n)) open(n); }
  };
  api('/api/reports').then(r => { S.reports = r.files || []; paint(S.reports); }).catch(() => paint([]));
}

/* ---------- SYSTEM : settings ---------- */
function settingsPage(p) {
  const b = S.boot || {};
  p.appendChild(pageHead('الإعدادات', 'بيانات المحل · المظهر · الاشتراكات'));
  const grid = h('div'); grid.style.cssText = 'display:grid;grid-template-columns:repeat(auto-fit,minmax(380px,1fr));gap:14px;align-items:start'; p.appendChild(grid);
  const card = (t, i) => { const c = h('div', 'card'); c.innerHTML = '<div class="cardh">' + ic(i) + '<span>' + t + '</span></div>'; grid.appendChild(c); return c; };
  const fld = (c, label, val, ltr, area) => { const g = h('div', 'fg'); g.innerHTML = '<label class="f">' + label + '</label>'; const i = h(area ? 'textarea' : 'input', 'in' + (ltr ? ' ltr' : '')); i.value = val || ''; if (ltr) i.dir = 'ltr'; if (area) i.style.minHeight = '92px'; g.appendChild(i); c.appendChild(g); return i; };

  const c1 = card('بيانات المحل — للإيصال والواتساب', 'clipboard');
  const iS = fld(c1, 'اسم المحل', S.cfg.shop), iA = fld(c1, 'العنوان', S.cfg.addr), iT = fld(c1, 'الهاتف', S.cfg.tel, 1), iR = fld(c1, 'شروط نسخة الزبون (كل سطر بند)', S.cfg.terms, 0, 1);
  c1.appendChild(btn('حفظ بيانات المحل', 'pri', 'save', () => saveCfg({ shop: iS.value.trim(), addr: iA.value.trim(), tel: iT.value.trim(), terms: iR.value.trim() }).then(() => toast('حُفظت', '', 'ok'))));

  const c2 = card('المظهر والتنبيهات', 'sun');
  const seg = h('div', 'thm'); THEMES.forEach(x => { const bt = h('button', (S.cfg.theme || 'civic') === x[0] ? 'on' : ''); bt.innerHTML = '<i style="background:linear-gradient(135deg,' + x[2] + ' 50%,' + x[3] + ' 50%)"></i>' + x[1]; bt.onclick = () => { setTheme(x[0]); saveCfg({ theme: x[0] }); $$('button', seg).forEach(e => e.classList.toggle('on', e === bt)); }; seg.appendChild(bt); });
  c2.appendChild(h('label', 'f', 'لون الواجهة')); c2.appendChild(seg);
  const lg = h('div', 'seg'); [['ar', 'العربية'], ['en', 'English']].forEach(x => { const bt = h('button', (S.cfg.lang || 'ar') === x[0] ? 'on nolang' : 'nolang', x[1]); bt.onclick = () => { if ((S.cfg.lang || 'ar') !== x[0]) saveCfg({ lang: x[0] }).then(() => location.reload()); }; lg.appendChild(bt); });
  const lL = h('label', 'f', 'اللغة'); lL.style.marginTop = '12px'; c2.appendChild(lL); c2.appendChild(lg);
  const fg = h('div', 'thm'); FONTS.forEach(x => { const bt = h('button', (S.cfg.font || 'segoe') === x[0] ? 'on nolang' : 'nolang'); bt.style.fontFamily = x[2]; bt.innerHTML = '<span style="font-size:15px">أبجد Aa</span> ' + esc(x[1]); loadFontCss(x); bt.onclick = () => { setFont(x[0]); saveCfg({ font: x[0] }); $$('button', fg).forEach(e => e.classList.toggle('on', e === bt)); }; fg.appendChild(bt); });
  const lF = h('label', 'f', 'نوع الخط'); lF.style.marginTop = '12px'; c2.appendChild(lF); c2.appendChild(fg);
  c2.appendChild(h('div', 'small dim', 'Cairo · Tajawal · Noto Naskh · IBM Plex بتنزل من الإنترنت أول مرة — بدون نت بيرجع للخط الأساسي'));
  const sz = h('div', 'row'); sz.style.cssText = 'gap:8px;align-items:center;margin-top:6px';
  const szv = h('b', 'ltr nolang', (S.cfg.scale || 100) + '%'); szv.style.minWidth = '54px'; szv.style.textAlign = 'center';
  const step = dlt => { const v = setScale((S.cfg.scale || 100) + dlt); szv.textContent = v + '%'; saveCfg({ scale: v }); };
  sz.appendChild(btn('A−', 'sm nolang', 'minus', () => step(-5))); sz.appendChild(szv); sz.appendChild(btn('A+', 'sm nolang', 'plus', () => step(5))); sz.appendChild(btn('100%', 'sm nolang', 'refresh', () => step(100 - (S.cfg.scale || 100))));
  const lS = h('label', 'f', 'حجم الخط والواجهة'); lS.style.marginTop = '12px'; c2.appendChild(lS); c2.appendChild(sz);
  const sg2 = h('div', 'seg'); sg2.style.marginTop = '4px'; [[true, 'صوت عند دخول الجوال وضع الفلاش'], [false, 'بدون صوت']].forEach(x => { const bt = h('button', (S.cfg.sound !== false) === x[0] ? 'on' : '', x[1]); bt.onclick = () => { saveCfg({ sound: x[0] }); $$('button', sg2).forEach(e => e.classList.toggle('on', e === bt)); }; sg2.appendChild(bt); });
  const l2 = h('label', 'f', 'كاشف وضع الفلاش'); l2.style.marginTop = '12px'; c2.appendChild(l2); c2.appendChild(sg2);
  const sg3 = h('div', 'seg'); [[true, 'تلقائي — أي جهاز بيوصل معطوب بيتصلّح لحاله'], [false, 'يدوي']].forEach(x => { const bt = h('button', (S.cfg.autoheal !== false) === x[0] ? 'on' : '', x[1]); bt.onclick = () => { saveCfg({ autoheal: x[0] }); $$('button', sg3).forEach(e => e.classList.toggle('on', e === bt)); }; sg3.appendChild(bt); });
  const l3 = h('label', 'f', 'الإصلاح التلقائي للأجهزة والتعاريف'); l3.style.marginTop = '12px'; c2.appendChild(l3); c2.appendChild(sg3);

  const c3 = card('اشتراكات الأدوات المدفوعة', 'key');
  c3.appendChild(h('div', 'small muted', 'تاريخ الانتهاء بصيغة yyyy-MM-dd — ينبّهك الطبيب قبل الانتهاء بأسبوع')); const boxes = {};
  Object.keys(S.cfg.subs || {}).forEach(k => { const r = h('div', 'row'); r.style.marginTop = '8px'; const i = h('input', 'in ltr'); i.type = 'date'; i.value = S.cfg.subs[k] || ''; i.style.maxWidth = '170px'; r.appendChild(i); r.appendChild(h('b', 'ltr', esc(k))); boxes[k] = i; c3.appendChild(r); });
  const sb = btn('حفظ التواريخ', 'pri', 'save', () => { const subs = {}; Object.keys(boxes).forEach(k => subs[k] = boxes[k].value); saveCfg({ subs }).then(() => toast('حُفظت', '', 'ok')); }); sb.style.marginTop = '12px'; c3.appendChild(sb);

  const c4 = card('ملفات الأداة', 'package');
  c4.appendChild(h('div', 'small muted', 'الأداة ملف واحد: ALYMAN.cmd — انسخه لأي كمبيوتر وشغّله.'));
  const r4 = h('div', 'row wrap'); r4.style.marginTop = '10px';
  r4.appendChild(btn('مجلد المحطة', '', 'folder', () => api('/api/open', { what: 'root' }).catch(() => { })));
  r4.appendChild(btn('الفحص الذاتي', '', 'check', () => show('selfcheck')));
  r4.appendChild(btn('صدّر نسخة جاهزة لأي كمبيوتر', 'pri', 'download', () => run('export', '', 'تصدير نسخة جاهزة'))); c4.appendChild(r4);

  const cF = card('تجهيز ما قبل الفورمات', 'save');
  cF.appendChild(h('div', 'small muted', 'بضغطة وحدة: مفاتيح BitLocker · حالة التفعيل · قائمة البرامج · نسخ بيانات المحل كلها بمجلد واحد — وقائمة الملفات التنفيذية اللي ما لازم تنسخها.'));
  const rF = h('div', 'row wrap'); rF.style.marginTop = '10px';
  rF.appendChild(btn('جهّزني للفورمات', 'pri', 'save', () => run('preformat', '', 'تجهيز ما قبل الفورمات')));
  rF.appendChild(btn('مجلد النسخ الاحتياطية', '', 'folder', () => api('/api/open', { what: 'backups' }).catch(() => { })));
  rF.appendChild(btn('تجهيز نسخة الفني (بعد الفورمات)', '', 'package', setupPc));
  cF.appendChild(rF); p.appendChild(cF);

  const c5 = card('معلومات المحطة', 'info');
  c5.innerHTML += '<table class="t"><tbody>' + [['الإصدار', 'v' + (b.ver || '') + ''], ['الكمبيوتر', b.host || ''], ['جذر المحطة', b.root || ''], ['صلاحيات المسؤول', b.admin ? 'نعم' : 'لا — شغّل كمسؤول']].map(x => '<tr><td class="muted" style="width:130px">' + x[0] + '</td><td class="ltr">' + esc(x[1]) + '</td></tr>').join('') + '</tbody></table><div class="small dim" style="margin-top:10px">الأمان: الأداة لا تطلب كلمات سر، لا تتخطى أقفال الحماية (FRP / iCloud)، وتدعم استرجاع الآيمي الأصلي للجهاز فقط. الواجهة تتصل بمحرك محلي على هذا الكمبيوتر فقط (127.0.0.1) بمفتاح عشوائي لكل تشغيل.</div>';
}

/* ---------- SYSTEM : self check ---------- */
function selfPage(p) {
  p.appendChild(pageHead('الفحص الذاتي', 'هل الأداة والورشة جاهزتان للعمل؟', [{ label: 'أعد الفحص', kind: 'pri', ic: 'refresh', fn: () => { S.selfcheck = null; show('selfcheck'); } }]));
  if (!S.selfcheck) { p.appendChild(emptyBox('check', 'جاري الفحص…')); bg('selfcheck'); return; }
  S.selfcheck.forEach(r => p.appendChild(h('div', 'lrow ' + (r.ok ? 'ok' : r.warn ? 'warn' : 'bad'), '<div class="mk">' + ic(r.ok ? 'check' : r.warn ? 'alert' : 'x') + '</div><div class="grow"><b>' + esc(r.t) + '</b><div class="d' + (/^[\x20-\x7E]+$/.test(r.d) ? ' ltr' : '') + '">' + esc(r.d) + '</div></div>')));
  subAlerts().forEach(s => p.appendChild(h('div', 'lrow ' + (s.kind === 'ok' ? 'ok' : s.kind), '<div class="mk">' + ic(s.kind === 'ok' ? 'check' : 'alert') + '</div><div class="grow"><b>اشتراك <span class="ltr">' + esc(s.name) + '</span></b><div class="d">' + (s.n < 0 ? 'منتهٍ' : 'يبقى ' + s.n + ' يوم') + '</div></div>')));
}

const PAGES = {
  home: homePage, pc_check: catalogPage('pc_check'), pc_fix: catalogPage('pc_fix'), pc_drv: drvPage, sec: secPage, pc_opt: catalogPage('pc_opt'), pc_soft: catalogPage('pc_soft'), pc_win: catalogPage('pc_win'),
  ph_card: phonePage, ph_drv: phDrvPage, ph_wifi: catalogPage('ph_wifi'), ph_ref: refPage, jobs: jobsPage, reports: reportsPage, settings: settingsPage, selfcheck: selfPage
};

/* ---------- boot ---------- */
async function boot() {
  const m = location.search.match(/[?&]k=([0-9a-f]+)/i);
  S.key = m ? m[1] : (sessionStorage.getItem('alyman_k') || '');
  try { if (m) { sessionStorage.setItem('alyman_k', S.key); history.replaceState(null, '', '/'); } } catch (e) { }
  buildNav();
  $$('[data-ic]').forEach(e => { e.innerHTML = ic(e.dataset.ic); });
  $('#bsearch').onclick = openPalette;
  $('#blang').onclick = () => { saveCfg({ lang: S.cfg.lang === 'en' ? 'ar' : 'en' }).then(() => location.reload()); };
  $('#bthm').onclick = () => { const ids = THEMES.map(x => x[0]); const t = ids[(ids.indexOf(document.documentElement.dataset.theme) + 1) % ids.length]; setTheme(t); saveCfg({ theme: t }); toast('المظهر: ' + THEMES.find(x => x[0] === t)[1], '', 'ok'); };
  $('#dockbar').onclick = e => { if (!e.target.closest('button')) toggleDock(); };
  $('#bstop').onclick = () => api('/api/stop', { all: S.queue.length > 1 }).then(() => logLine('  — طلب الإيقاف —', 'warn')).catch(() => { });
  $('#bcopy').onclick = () => copyText($$('#log div').map(d => d.textContent).join('\n'));
  $('#bclear').onclick = () => { $('#log').innerHTML = ''; $('#last').textContent = ''; };
  document.addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K' || e.key === 'ن')) { e.preventDefault(); openPalette(); } else if (e.key === '/' && !/INPUT|TEXTAREA/.test(document.activeElement.tagName)) { e.preventDefault(); openPalette(); } });
  window.addEventListener('pagehide', () => { try { navigator.sendBeacon('/api/bye?k=' + S.key); } catch (e) { } });
  try { if (navigator.locks) navigator.locks.request('alyman-keepalive', () => new Promise(() => { })); } catch (e) { }
  let b;
  try { b = await api('/api/boot'); } catch (e) { $('#offline').classList.add('on'); return; }
  S.boot = b; S.cfg = b.cfg || {}; S.jobs = b.jobs || []; S.fault = b.fault || S.fault; S.seq = b.seq || 0; S.hist = b.hist || []; S.queue = b.queue || []; S.busy = !!b.busy;
  const st = b.sticky || {};
  if (st.kb) S.kb = st.kb; if (st.doctor) S.doctor = st.doctor; if (st.status) S.status = st.status; if (st.devices) S.devices = st.devices; if (st.av) S.av = st.av;
  S.newpc = !!b.newpc;
  if (st.devprob) S.devprob = st.devprob; if (st.drvhealth) S.drvhealth = st.drvhealth; if (st.devcard) S.card = st.devcard; if (st.selfcheck) S.selfcheck = st.selfcheck;
  (b.log || []).forEach(l => logLine(l.t, l.l));
  setTheme(S.cfg.theme || 'civic'); setFont(S.cfg.font || 'segoe'); setScale(S.cfg.scale || 100); setLang(S.cfg.lang || 'ar');
  $('#blang').textContent = (S.cfg.lang === 'en') ? 'ع' : 'EN';
  $('#ver').textContent = 'v' + b.ver; $('#host').textContent = b.host || '';
  if (!b.admin) toast('الأداة بدون صلاحيات المسؤول', 'معظم الإصلاحات لن تعمل — أغلقها وشغّلها من ALYMAN.bat', 'bad', null, 12000);
  paintDock(); paintLive(); navBadges(); show('home');
  bg('status'); bg('devices'); bg('av'); bg('devprob');
  pollLoop();
  setInterval(() => { if (S.page === 'home') bg('status'); }, 60000);
}
boot();

</script>
</body>
</html>
'@


# ==================================================================
#  BACKGROUND MODE  (MTP watcher started by the scheduled task)
# ==================================================================
if ($Watch) {
    . $Engine
    try { Start-MtpWatch } catch { }
    return
}

# ==================================================================
#  HOST  -  the engine runs in background runspaces; this thread is a
#  tiny local web server (127.0.0.1 only, random port, random key) that
#  the app window talks to. No WPF, no freezing, one file.
# ==================================================================
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$IsAdmin = $false
try { $IsAdmin = (New-Object Security.Principal.WindowsPrincipal($me)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } catch { }

# started by double-click on the .ps1 without rights: ask for them once
if (-not $IsAdmin -and -not $Dev -and -not $IsExe -and $AppPath) {
    try { Start-Process -FilePath 'powershell.exe' -Verb RunAs -WindowStyle Hidden -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $AppPath + '"'); return } catch { }
}

try { Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop } catch { }

# ---------------------------------------------------------------- one-file install: tidy the station folder
# The tool now lives in ONE file (ALYMAN.cmd). Older builds and their side files go to the
# Recycle Bin (recoverable). Customer data, backups, drivers, reports and docs are never touched.
$script:TidyNotes = New-Object System.Collections.Generic.List[string]
function Tidy-Station {
    $root = $Ctx.Root
    if (-not (Test-Path -LiteralPath (Join-Path $root 'ALYMAN.cmd'))) { return }
    if ($Ctx.AppDir -and $Ctx.AppDir.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) { return }   # only when running from the installed copy
    try { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction Stop } catch { return }
    # v10.6: report only — the technician decides what is deleted
    $left = New-Object System.Collections.Generic.List[string]
    foreach ($rel in 'ALYMAN.bat', 'ALYMAN.ps1', 'Tools\ALYMAN.exe', 'Tools\ALYMAN.ps1', 'Tools\ALYMAN-Station.cfg', 'Tools\_OLD', 'Logs\ALYMAN-Toolbox.log') {
        if (Test-Path -LiteralPath (Join-Path $root $rel)) { $left.Add($rel) }
    }
    if ($left.Count) { $script:TidyNotes.Add('ملفات من النسخة القديمة لسا موجودة (ما انحذفت — احذفها إنت إذا بدك): ' + ($left -join ' · ')) }
    # desktop shortcut to the one file
    try {
        $target = Join-Path $root 'ALYMAN.cmd'
        $ico = Join-Path $root 'Docs\alyman.ico'
        $ws = New-Object -ComObject WScript.Shell
        foreach ($dt in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('CommonDesktopDirectory')) | Where-Object { $_ } | Select-Object -Unique) {
            # the old one (same target, old name) goes; the name is exactly "Alyman tech"
            foreach ($old in @(Get-ChildItem -LiteralPath $dt -Filter '*.lnk' -File -ErrorAction SilentlyContinue | Where-Object { $_.BaseName -match '^(?i)alyman' -and $_.Name -cne 'Alyman tech.lnk' })) {
                try { if ("$($ws.CreateShortcut($old.FullName).TargetPath)" -eq $target) { Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue } } catch { }
            }
        }
        $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Alyman tech.lnk'
        $sc = $ws.CreateShortcut($lnk)
        $wantIco = $(if (Test-Path -LiteralPath $ico) { $ico + ',0' } else { "$env:SystemRoot\System32\shell32.dll,22" })
        if ("$($sc.TargetPath)" -ne $target -or "$($sc.IconLocation)" -ne $wantIco) { $sc.TargetPath = $target; $sc.WorkingDirectory = $root; $sc.WindowStyle = 7; $sc.Description = 'Alyman tech'; $sc.IconLocation = $wantIco; $sc.Save(); $script:TidyNotes.Add('أيقونة «Alyman tech» على سطح المكتب') }
    } catch { }
}
if (-not $Dev) { try { Tidy-Station } catch { } }

# ---------------------------------------------------------------- JSON out (same result on PowerShell 5.1 and 7)
function JS([string]$s) {
    if ($null -eq $s) { return '""' }
    if ($s -notmatch '[\x00-\x1f"\\  ]') { return '"' + $s + '"' }
    $s = $s.Replace('\', '\\').Replace('"', '\"').Replace("`r", '\r').Replace("`n", '\n').Replace("`t", '\t')
    $s = [regex]::Replace($s, '[\x00-\x1f  ]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
    return '"' + $s + '"'
}
function To-Json($o, [int]$depth = 0) {
    if ($null -eq $o) { return 'null' }
    if ($depth -gt 14) { return 'null' }
    if ($o -is [string]) { return (JS $o) }
    if ($o -is [bool]) { if ($o) { return 'true' } else { return 'false' } }
    if ($o -is [int] -or $o -is [long] -or $o -is [int16] -or $o -is [byte] -or $o -is [uint32] -or $o -is [uint64] -or $o -is [uint16] -or $o -is [decimal]) { return ([string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0}', $o)) }
    if ($o -is [double] -or $o -is [single]) { if ([double]::IsNaN($o) -or [double]::IsInfinity($o)) { return 'null' }; return ([string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:R}', [double]$o)) }
    if ($o -is [datetime]) { return (JS $o.ToString('s')) }
    if ($o -is [System.Collections.IDictionary]) {
        $sb = New-Object System.Collections.Generic.List[string]
        foreach ($k in @($o.Keys)) { $sb.Add((JS "$k") + ':' + (To-Json $o[$k] ($depth + 1))) }
        return '{' + ($sb -join ',') + '}'
    }
    if ($o -is [System.Collections.IEnumerable]) {
        $sb = New-Object System.Collections.Generic.List[string]
        foreach ($x in $o) { $sb.Add((To-Json $x ($depth + 1))) }
        return '[' + ($sb -join ',') + ']'
    }
    $props = @($o.PSObject.Properties | Where-Object { $_.MemberType -eq 'NoteProperty' })
    if ($props.Count) {
        $sb = New-Object System.Collections.Generic.List[string]
        foreach ($p in $props) { $sb.Add((JS $p.Name) + ':' + (To-Json $p.Value ($depth + 1))) }
        return '{' + ($sb -join ',') + '}'
    }
    return (JS "$o")
}

# ---------------------------------------------------------------- storage (customer log + config)
$JobsPath   = Join-Path $Ctx.LogDir 'ALYMAN-Jobs.json'
$CfgPath    = Join-Path $Ctx.LogDir 'ALYMAN-Config.json'
$MainLog    = Join-Path $Ctx.LogDir 'ALYMAN.log'
$DoctorPath = Join-Path $Ctx.LogDir 'ALYMAN-Doctor.json'
$InstFile   = Join-Path $Ctx.LogDir 'ALYMAN-Instance.json'
$SeenFile   = Join-Path $Ctx.LogDir ('PC-' + $env:COMPUTERNAME + '.seen')
$script:NewPc = -not (Test-Path -LiteralPath $SeenFile)
try { if (-not $script:NewPc) { $os0 = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop; if (((Get-Date) - $os0.InstallDate).TotalDays -lt 14 -and -not (Test-Path -LiteralPath ($SeenFile + '.setup'))) { $script:NewPc = $true } } } catch { }
$LiveLog    = Join-Path $Ctx.LogDir 'ALYMAN-Live.log'
$InboxFile  = Join-Path $Ctx.LogDir 'ALYMAN-Inbox.json'
$InboxAck   = Join-Path $Ctx.LogDir 'ALYMAN-Inbox.done.txt'
# tasks the inbox may queue: the same buttons the window has, nothing else
$InboxAllowed = 'provision', 'doctor', 'devdoctor', 'drvhealth', 'av', 'full', 'hardware', 'disk', 'net', 'security', 'yellow', 'usb',
                'flash', 'win11', 'perf', 'startup', 'install', 'upgrade', 'pins', 'drivers', 'drvbackup', 'winold', 'watcher', 'fixmtp',
                'samfix', 'filterfix', 'restorepoint', 'repair', 'fixnow', 'timesync', 'debloat', 'winupdate', 'preformat', 'drvfix', 'threatlist', 'drvclean', 'threatclean', 'threats', 'devheal', 'drvweb', 'drvmodes', 'drvbind', 'usbmtp', 'export', 'pcseen'
$script:LiveBuf = New-Object System.Collections.Generic.List[string]
try { if (Test-Path -LiteralPath $LiveLog) { Move-Item -LiteralPath $LiveLog -Destination ($LiveLog + '.1') -Force -ErrorAction SilentlyContinue } } catch { }
$Cfg = @{ shop = 'اليمان للاتصالات'; addr = 'نزيب — غازي عنتاب'; tel = '0534 118 22 67'; theme = 'civic'; ui = 2; sound = $true; autoheal = $true; lang = 'ar'; font = 'segoe'; scale = 100
         terms = "يرجى إحضار هذا الإيصال عند الاستلام.`nالمحل غير مسؤول عن البيانات والصور — يُنصح بالنسخ الاحتياطي قبل التسليم.`nالضمان يشمل العطل المُصلَّح فقط، ولا يشمل الكسر أو السوائل أو الفتح عند غيرنا."
         subs = @{ 'ChimeraTool' = ''; 'DFT Pro' = ''; 'TR Tools PRO' = ''; 'EFT Dongle' = '' } }
function Merge-Cfg($j) {
    if ($null -eq $j) { return }
    foreach ($k in 'shop', 'addr', 'tel', 'terms') { $p = $j.PSObject.Properties[$k]; if ($p -and $null -ne $p.Value) { $Cfg[$k] = "$($p.Value)" } }
    $p = $j.PSObject.Properties['theme']; if ($p -and "$($p.Value)" -in 'civic', 'civicdark', 'dark', 'light', 'ocean', 'amber', 'violet', 'sand') { $Cfg.theme = "$($p.Value)" }
    if (-not $j.PSObject.Properties['ui']) { $Cfg.theme = 'civic' }   # first start after v10.11: show the new design once
    $Cfg.ui = 2
    $p = $j.PSObject.Properties['lang']; if ($p -and "$($p.Value)" -in 'ar', 'en') { $Cfg.lang = "$($p.Value)" }
    $p = $j.PSObject.Properties['font']; if ($p -and "$($p.Value)" -match '^(segoe|dubai|tahoma|cairo|tajawal|naskh|ibm)$') { $Cfg.font = "$($p.Value)" }
    $p = $j.PSObject.Properties['scale']; if ($p -and "$($p.Value)" -match '^\d{2,3}$') { $Cfg.scale = [math]::Max(80, [math]::Min(140, [int]$p.Value)) }
    $p = $j.PSObject.Properties['autoheal']; if ($p -and $null -ne $p.Value) { $Cfg.autoheal = [bool]$p.Value }
    $p = $j.PSObject.Properties['sound']; if ($p -and $null -ne $p.Value) { $Cfg.sound = [bool]$p.Value }
    $p = $j.PSObject.Properties['subs']; if ($p -and $p.Value) { foreach ($sp in $p.Value.PSObject.Properties) { if ($sp.MemberType -eq 'NoteProperty') { $Cfg.subs[$sp.Name] = "$($sp.Value)" } } }
}
try { if (Test-Path -LiteralPath $CfgPath) { Merge-Cfg (Get-Content -LiteralPath $CfgPath -Raw -Encoding UTF8 | ConvertFrom-Json) } } catch { }
# write to .tmp first, then swap in: a power cut mid-write can never leave a 0-byte file
function Save-Atomic([string]$path, [string]$text) {
    $tmp = $path + '.tmp'
    [System.IO.File]::WriteAllText($tmp, $text, (New-Object System.Text.UTF8Encoding $true))
    if ((Get-Item -LiteralPath $tmp).Length -gt 0) { Move-Item -LiteralPath $tmp -Destination $path -Force }
}
function Save-Cfg { try { Save-Atomic $CfgPath (To-Json $Cfg) } catch { } }

$JobFields = 'id', 'date', 'status', 'name', 'phone', 'model', 'imei', 'fault', 'acc', 'cond', 'lock', 'work', 'price', 'paid', 'warrantyDays', 'backup', 'noBackup', 'readyAt', 'deliveredAt'
function JP($o, [string]$n) { if ($null -eq $o) { return $null }; $p = $o.PSObject.Properties[$n]; if ($p) { return $p.Value }; return $null }
$Jobs = New-Object System.Collections.ArrayList
try {
    if (Test-Path -LiteralPath $JobsPath) {
        $raw = Get-Content -LiteralPath $JobsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($raw -and $raw.PSObject.Properties['value'] -and $raw.PSObject.Properties['Count']) { $raw = $raw.value }   # tolerate the PS 5.1 array-wrapper shape
        foreach ($j in @($raw)) { if ($j) { [void]$Jobs.Add($j) } }
    }
} catch { }
function Save-Jobs { try { Save-Atomic $JobsPath (To-Json @($Jobs)) } catch { } }
function Next-JobId { $m = 1000; foreach ($j in $Jobs) { $n = 0; if ([int]::TryParse("$(JP $j 'id')", [ref]$n) -and $n -gt $m) { $m = $n } }; return $m + 1 }
function Upsert-Job($in) {
    $rec = [ordered]@{}
    foreach ($f in $JobFields) { $v = JP $in $f; if ($f -eq 'noBackup') { $rec[$f] = [bool]$v } elseif ($null -eq $v) { $rec[$f] = '' } else { $rec[$f] = "$v" } }
    if (-not $rec.date) { $rec.date = (Get-Date).ToString('s') }
    if ($rec.status -notin 'received', 'working', 'ready', 'delivered') { $rec.status = 'delivered' }
    if ($rec.status -eq 'delivered') { $rec.lock = '' }          # privacy: the customer's screen code never outlives the job
    $idx = -1
    for ($i = 0; $i -lt $Jobs.Count; $i++) { if ("$(JP $Jobs[$i] 'date')" -eq $rec.date -and ("$(JP $Jobs[$i] 'id')" -eq $rec.id -or -not $rec.id)) { $idx = $i; break } }
    if (-not $rec.id) { if ($idx -ge 0 -and (JP $Jobs[$idx] 'id')) { $rec.id = "$(JP $Jobs[$idx] 'id')" } else { $rec.id = "$(Next-JobId)" } }
    $obj = New-Object psobject -Property $rec
    if ($idx -ge 0) { $Jobs[$idx] = $obj } else { [void]$Jobs.Add($obj) }
    Save-Jobs
    return $obj
}

# rolling monthly backup of the accounting data (once per month, silent)
try {
    if (Test-Path -LiteralPath $JobsPath) {
        $dbDir = Join-Path $Ctx.Root 'Backups\Database'
        New-Item -ItemType Directory -Path $dbDir -Force | Out-Null
        $mb = Join-Path $dbDir ('ALYMAN-Jobs_' + (Get-Date -Format 'yyyy-MM') + '.bak')
        if (-not (Test-Path -LiteralPath $mb)) { Copy-Item -LiteralPath $JobsPath -Destination $mb -Force }
    }
} catch { }
# keep the main log from growing without limit (trim to last 3000 lines above 2 MB)
try { if ((Test-Path -LiteralPath $MainLog) -and (Get-Item -LiteralPath $MainLog).Length -gt 2MB) { $t = Get-Content -LiteralPath $MainLog -Tail 3000 -Encoding UTF8; [System.IO.File]::WriteAllLines($MainLog, $t, (New-Object System.Text.UTF8Encoding $true)) } } catch { }

# ---------------------------------------------------------------- opening things on the desktop
function Open-Url([string]$u) {
    # explorer hands the link to the normal (non-elevated) desktop, so the browser never runs as admin
    try { Start-Process -FilePath 'explorer.exe' -ArgumentList ('"' + $u + '"') -ErrorAction Stop } catch { try { Start-Process $u } catch { } }
}
function Open-Path([string]$p, [switch]$Select) {
    if (-not $p -or -not (Test-Path -LiteralPath $p)) { return $false }
    try { if ($Select) { Start-Process explorer.exe ('/select,"' + $p + '"') } else { Start-Process explorer.exe ('"' + $p + '"') } } catch { return $false }
    return $true
}
function Find-Browser {
    $c = New-Object System.Collections.Generic.List[string]
    foreach ($b in 'msedge.exe', 'chrome.exe') {
        try { $ap = (Get-ItemProperty -Path ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + $b) -ErrorAction Stop).'(default)'; if ($ap) { $c.Add($ap) } } catch { }
        if ($b -eq 'msedge.exe') { $c.Add("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"); $c.Add("$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") }
        else { $c.Add("$env:ProgramFiles\Google\Chrome\Application\chrome.exe"); $c.Add("${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe"); $c.Add("$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe") }
    }
    foreach ($p in $c) { if ($p -and (Test-Path -LiteralPath $p)) { return $p } }
    return $null
}
function Open-AppWindow([string]$u) {
    $exe = Find-Browser
    if (-not $exe) { Open-Url $u; return $false }
    $prof = Join-Path $env:LOCALAPPDATA 'ALYMAN\AppWindow'
    try { New-Item -ItemType Directory -Path $prof -Force | Out-Null } catch { }
    $a = @(('--app=' + $u), ('--user-data-dir="' + $prof + '"'), '--no-first-run', '--no-default-browser-check', '--window-size=1380,880', '--disable-features=Translate,msEdgeTranslate', '--autoplay-policy=no-user-gesture-required')
    try { Start-Process -FilePath $exe -ArgumentList $a -ErrorAction Stop; return $true } catch { Open-Url $u; return $false }
}
function Play-Alert([string]$kind) {
    if ($Cfg.sound -eq $false) { return }
    $f = Join-Path $env:windir $(if ($kind -eq 'warn') { 'Media\Windows Critical Stop.wav' } else { 'Media\Windows Hardware Insert.wav' })
    try { if (Test-Path -LiteralPath $f) { (New-Object System.Media.SoundPlayer $f).Play() } elseif ($kind -eq 'warn') { [System.Media.SystemSounds]::Hand.Play() } else { [System.Media.SystemSounds]::Exclamation.Play() } } catch { }
}
function Pick-Path([string]$kind) {
    $owner = $null
    try {
        $owner = New-Object System.Windows.Forms.Form; $owner.TopMost = $true
        if ($kind -eq 'img') {
            $d = New-Object System.Windows.Forms.OpenFileDialog
            $d.Filter = 'Image (*.img)|*.img'; $d.Title = 'اختر ملف img'
            $fw = Join-Path $Ctx.Root 'Firmware'; if (Test-Path -LiteralPath $fw) { $d.InitialDirectory = $fw }
            if ($d.ShowDialog($owner) -eq 'OK') { return $d.FileName }
        } else {
            $d = New-Object System.Windows.Forms.FolderBrowserDialog
            $d.ShowNewFolderButton = $false
            if ($kind -eq 'drvfolder') { $d.Description = 'اختر مجلد نسخة التعاريف'; $bp = Join-Path $Ctx.Root 'Backups\Drivers'; if (Test-Path -LiteralPath $bp) { $d.SelectedPath = $bp } }
            else { $d.Description = 'اختر المجلد المطلوب فحصه' }
            if ($d.ShowDialog($owner) -eq 'OK') { return $d.SelectedPath }
        }
    } catch { } finally { try { if ($owner) { $owner.Dispose() } } catch { } }
    return ''
}
$Tools = @{
    devmgmt = { Start-Process devmgmt.msc };            services = { Start-Process services.msc };       diskmgmt = { Start-Process diskmgmt.msc }
    msinfo32 = { Start-Process msinfo32.exe };          taskmgr = { Start-Process taskmgr.exe };         resmon = { Start-Process resmon.exe }
    defender = { Start-Process 'windowsdefender:' };    powercfg = { Start-Process powercfg.cpl };       ncpa = { Start-Process ncpa.cpl }
    optionalfeatures = { Start-Process optionalfeatures.exe };                                           appwiz = { Start-Process appwiz.cpl }
    hosts = { Start-Process notepad.exe "$env:SystemRoot\System32\drivers\etc\hosts" };                  regedit = { Start-Process regedit.exe }
    proxy = { Start-Process 'ms-settings:network-proxy' };                                               eventvwr = { Start-Process eventvwr.msc }
    cleanmgr = { Start-Process cleanmgr.exe };          restore = { Start-Process rstrui.exe };          reliability = { Start-Process perfmon.exe '/rel' }
    mdsched = { Start-Process mdsched.exe };            advboot = { Start-Process shutdown.exe '/r /o /t 3' }
    ping = { Start-Process cmd.exe '/k title ALYMAN Ping & ping -t 8.8.8.8' }
    router = {
        $gw = $null
        try { $gw = (Get-NetIPConfiguration -ErrorAction Stop | Where-Object { $_.IPv4DefaultGateway } | Select-Object -First 1).IPv4DefaultGateway.NextHop } catch { }
        if ($gw -and "$gw" -match '^\d{1,3}(\.\d{1,3}){3}$') { Open-Url ('http://' + $gw) } else { throw 'no gateway' }
    }
}
$UrlHosts = New-Object System.Collections.Generic.HashSet[string]
foreach ($h0 in 'wa.me', 'www.catalog.update.microsoft.com', 'www.hovatek.com', 'developer.samsung.com', 'developer.android.com', 'consumer.huawei.com', 'www.3u.com', 'www.miui.com', 'learn.microsoft.com', 'support.microsoft.com') { [void]$UrlHosts.Add($h0) }
try { foreach ($d0 in $Fault.drivers) { $u0 = [uri]"$($d0.u)"; if ($u0.Host) { [void]$UrlHosts.Add($u0.Host.ToLower()) } } } catch { }

# ---------------------------------------------------------------- one copy at a time
$script:Mx = $null
if (-not $Dev) {
    $owned = $true
    try { $script:Mx = New-Object System.Threading.Mutex($false, 'Global\ALYMAN_TECH_V10'); $owned = $script:Mx.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $owned = $true } catch { $owned = $true }
    if (-not $owned) {
        # already running: just bring its window back
        try { $i0 = Get-Content -LiteralPath $InstFile -Raw -Encoding UTF8 | ConvertFrom-Json; if ($i0.url) { [void](Open-AppWindow "$($i0.url)") } } catch { }
        return
    }
}

# ---------------------------------------------------------------- runspaces: the task engine and the always-on ambient worker
$Sync.Cmd  = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'
$Sync.Bg   = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'
$Sync.Exit = $false   # set only when the app closes; Stop cancels the current task only
# a scriptblock carries runspace affinity, so it is re-created from text inside each runspace
$EngineText = $Engine.ToString()
$EngineLoop = {
    param($Ctx, $Sync, $EngineText)
    $eng = [scriptblock]::Create($EngineText)
    . $eng
    while (-not $Sync.Exit) {
        $item = $null
        if ($Sync.Cmd.TryDequeue([ref]$item) -and $item) {
            $Sync.Stop = $false
            try { Invoke-Task $item.key $item.arg } catch { $Sync.Q.Enqueue(@{ k = 'line'; t = ('  خطأ: ' + $_.Exception.Message); l = 'err' }); $Sync.Q.Enqueue(@{ k = 'busy'; d = $false }); $Sync.Q.Enqueue(@{ k = 'done'; d = $item.key }) }
        } else { Start-Sleep -Milliseconds 100 }
    }
}
$AmbientLoop = {
    param($Ctx, $Sync, $EngineText)
    $eng = [scriptblock]::Create($EngineText)
    . $eng
    $script:Rep = $null
    function Say([string]$t = '', [string]$l = 'i') { }      # the ambient worker never writes to the console
    try { Start-Ambient } catch { }
}
function New-Worker($loop) {
    $rs = [runspacefactory]::CreateRunspace()
    try { $rs.ApartmentState = 'STA' } catch { }
    $rs.ThreadOptions = 'ReuseThread'
    $rs.Open()
    $ps = [powershell]::Create(); $ps.Runspace = $rs
    [void]$ps.AddScript($loop).AddArgument($Ctx).AddArgument($Sync).AddArgument($EngineText)
    return @{ rs = $rs; ps = $ps; h = $ps.BeginInvoke() }
}
$W1 = New-Worker $EngineLoop
$W2 = New-Worker $AmbientLoop

# ---------------------------------------------------------------- event log the window reads from
$Ring = New-Object 'System.Collections.Generic.List[string]'
$script:Seq = 0; $script:RingBase = 0
$State = @{ Busy = $false; Queue = (New-Object System.Collections.ArrayList); Log = (New-Object 'System.Collections.Generic.Queue[object]') }
$Sticky = @{}
$StickyKinds = 'kb', 'doctor', 'status', 'devices', 'av', 'devprob', 'drvhealth', 'devcard', 'selfcheck'
try { if (Test-Path -LiteralPath $DoctorPath) { $dj = [System.IO.File]::ReadAllText($DoctorPath); $null = $dj | ConvertFrom-Json; $Sticky['doctor'] = $dj.Trim([char]0xFEFF, ' ', "`r", "`n") } } catch { }
function Push-Raw([string]$k, [string]$dJson) {
    $script:Seq++
    $Ring.Add('{"s":' + $script:Seq + ',"k":' + (JS $k) + ',"d":' + $dJson + '}')
    if ($Ring.Count -gt 6000) { $Ring.RemoveRange(0, 1500); $script:RingBase += 1500 }
}
function Push-Ev([string]$k, $d) { Push-Raw $k (To-Json $d) }
function Pump {
    $it = $null; $n = 0
    while ($n -lt 500 -and $Sync.Q.TryDequeue([ref]$it)) {
        $n++
        if ($null -eq $it) { continue }
        $k = "$($it.k)"
        try {
            switch ($k) {
                'line' {
                    $script:Seq++
                    $Ring.Add('{"s":' + $script:Seq + ',"k":"line","t":' + (JS "$($it.t)") + ',"l":' + (JS "$($it.l)") + '}')
                    $State.Log.Enqueue(@{ t = "$($it.t)"; l = "$($it.l)" }); if ($State.Log.Count -gt 400) { [void]$State.Log.Dequeue() }
                    $script:LiveBuf.Add("$($it.t)")
                }
                'open' { [void](Open-Path "$($it.d)" -Select) }
                'url'  { $u = "$($it.d)"; try { if ($UrlHosts.Contains(([uri]$u).Host.ToLower())) { Open-Url $u } } catch { } }
                'beep' { }
                'busy' { $State.Busy = [bool]$it.d; Push-Ev $k ([bool]$it.d) }
                'done' { $script:LiveBuf.Add('[' + (Get-Date -Format 'HH:mm:ss') + '] ✓ انتهت المهمة: ' + "$($it.d)"); if ($State.Queue.Count) { $State.Queue.RemoveAt(0) }; if ($State.Queue.Count -eq 0) { $State.Busy = $false }; Push-Ev $k "$($it.d)" }
                'heal' {
                    Push-Ev 'heal' $it.d
                    if ($it.d.fixed) { $script:LiveBuf.Add('[' + (Get-Date -Format 'HH:mm:ss') + '] ✔ انربط فوراً (منفذ COM): ' + "$($it.d.name)") }
                    elseif ($Cfg.autoheal) {
                        $hid = "$($it.d.id)"
                        if (-not (@($State.Queue) | Where-Object { $_.k -eq 'devheal' -and $_.a -eq $hid })) { Queue-Run 'devheal' $hid ('إصلاح تلقائي: ' + "$($it.d.name)") }
                    }
                }
                'usbev' {
                    if ("$($it.d.ev)" -eq 'in' -and -not $script:Prestaged) { $script:Prestaged = $true; Queue-Run 'drvmodes' 'auto' 'تجهيز تعاريف كل أوضاع الجوال (تلقائي)' } if ("$($it.d.ev)" -eq 'in') { if ($it.d.ok) { Play-Alert 'ok' } else { Play-Alert 'warn' } }; Push-Ev $k $it.d }
                default {
                    $j = To-Json $it.d
                    if ($StickyKinds -contains $k) { $Sticky[$k] = $j }
                    if ($k -eq 'doctor') { try { Save-Atomic $DoctorPath $j } catch { } }
                    Push-Raw $k $j
                }
            }
        } catch { }
    }
    if ($Ring.Count -gt 6000) { $Ring.RemoveRange(0, 1500); $script:RingBase += 1500 }
    if ($script:LiveBuf.Count) {
        try { [System.IO.File]::AppendAllText($LiveLog, (($script:LiveBuf -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding $false)) } catch { }
        $script:LiveBuf.Clear()
    }
    return $n
}
function Events-Since([int]$since) {
    $i = $since - $script:RingBase
    if ($i -lt 0) { $i = 0 }
    if ($i -ge $Ring.Count) { return '[]' }
    return '[' + ($Ring.GetRange($i, $Ring.Count - $i) -join ',') + ']'
}

# ---------------------------------------------------------------- HTTP
$script:SrvKey = if ($Key) { $Key } else { ([guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')).Substring(0, 40) }
$Listener = $null; $script:SrvPort = 0
for ($try = 0; $try -lt 8 -and -not $Listener; $try++) {
    try {
        $p0 = $Port
        if (-not $p0) { $tl = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0); $tl.Start(); $p0 = $tl.LocalEndpoint.Port; $tl.Stop() }
        $l0 = New-Object System.Net.HttpListener
        $l0.Prefixes.Add('http://127.0.0.1:' + $p0 + '/')
        $l0.Start()
        $Listener = $l0; $script:SrvPort = $p0
    } catch { $Listener = $null; if ($Port) { break } }
}
if (-not $Listener) {
    try { [System.Windows.Forms.MessageBox]::Show('تعذّر تشغيل محرك الأداة المحلي (HTTP). أعد تشغيل الكمبيوتر وحاول من جديد.', 'ALYMAN TECH') | Out-Null } catch { }
    try { $Sync.Exit = $true } catch { }
    return
}
$Url = 'http://127.0.0.1:' + $script:SrvPort + '/?k=' + $script:SrvKey
try { Save-Atomic $InstFile (To-Json @{ pid = $PID; port = $script:SrvPort; url = $Url; started = (Get-Date).ToString('s') }) } catch { }
$HtmlBytes = [System.Text.Encoding]::UTF8.GetBytes($UiHtml)

function Send-Bytes($hc, [byte[]]$b, [string]$type, [int]$code = 200) {
    try {
        $r = $hc.Response
        $r.StatusCode = $code; $r.ContentType = $type
        $r.Headers['Cache-Control'] = 'no-store'; $r.Headers['X-Content-Type-Options'] = 'nosniff'
        $r.ContentLength64 = $b.Length
        if ($b.Length) { $r.OutputStream.Write($b, 0, $b.Length) }
        $r.OutputStream.Close()
    } catch { try { $hc.Response.Abort() } catch { } }
}
function Send-Json($hc, [string]$json, [int]$code = 200) { Send-Bytes $hc ([System.Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' $code }
function Read-Body($rq) {
    try {
        if (-not $rq.HasEntityBody) { return $null }
        $sr = New-Object System.IO.StreamReader($rq.InputStream, [System.Text.Encoding]::UTF8)
        $t = $sr.ReadToEnd(); $sr.Close()
        if ($t) { return ($t | ConvertFrom-Json) }
    } catch { }
    return $null
}
function Boot-Json {
    $hist = New-Object System.Collections.Generic.List[object]
    try { foreach ($l in @(Get-Content -LiteralPath (Join-Path $Ctx.LogDir 'ALYMAN-Doctor-History.txt') -Tail 30 -ErrorAction Stop)) { $x = "$l".Split('|'); if ($x.Count -ge 2) { $n = 0; if ([int]::TryParse($x[1].Trim(), [ref]$n)) { $hist.Add(@{ d = $x[0].Trim([char]0xFEFF, ' '); s = $n }) } } } } catch { }
    $st = New-Object System.Collections.Generic.List[string]
    foreach ($k in @($Sticky.Keys)) { $st.Add((JS $k) + ':' + $Sticky[$k]) }
    return '{"ver":' + (JS $Ctx.Ver) + ',"root":' + (JS $Ctx.Root) + ',"isExe":' + (To-Json ([bool]$Ctx.IsExe)) + ',"admin":' + (To-Json ([bool]$IsAdmin)) + ',"host":' + (JS "$env:COMPUTERNAME") + ',"newpc":' + (To-Json ([bool]$script:NewPc)) +
           ',"cfg":' + (To-Json $Cfg) + ',"jobs":' + (To-Json @($Jobs)) + ',"fault":' + $FaultJson + ',"seq":' + $script:Seq + ',"busy":' + (To-Json ([bool]$State.Busy)) + ',"queue":' + (To-Json @($State.Queue)) +
           ',"hist":' + (To-Json $hist.ToArray()) + ',"log":' + (To-Json @($State.Log.ToArray())) + ',"sticky":{' + ($st -join ',') + '}}'
}
function Queue-Run([string]$k, [string]$a, [string]$title) {
    $t = @{ k = $k; a = $a; t = $title }
    [void]$State.Queue.Add($t); $State.Busy = $true
    Push-Ev 'task' $t
    $script:LiveBuf.Add('[' + (Get-Date -Format 'HH:mm:ss') + '] ▶ ' + $(if ($title) { $title } else { $k }) + $(if ($a) { '  (' + $a + ')' } else { '' }))
    $Sync.Cmd.Enqueue(@{ key = $k; arg = $a })
}
# Inbox: Logs\ALYMAN-Inbox.json = {"key":"<this session's key>","tasks":[{"k":"doctor","a":"","t":"..."}]} or {"key":"...","stop":true}
# Only whitelisted buttons, only with the live session key (written to ALYMAN-Instance.json), read once then removed.
$script:InboxAt = Get-Date
function Check-Inbox {
    if (((Get-Date) - $script:InboxAt).TotalSeconds -lt 2) { return }
    $script:InboxAt = Get-Date
    if (-not (Test-Path -LiteralPath $InboxFile)) { return }
    $j = $null; $raw = ''
    try { $raw = [System.IO.File]::ReadAllText($InboxFile); $j = $raw | ConvertFrom-Json } catch { }
    try { Remove-Item -LiteralPath $InboxFile -Force -ErrorAction SilentlyContinue } catch { }
    $ack = New-Object System.Collections.Generic.List[string]
    $ack.Add((Get-Date).ToString('s'))
    if (-not $j -or "$($j.key)" -ne $script:SrvKey) { $ack.Add('rejected: key'); try { [System.IO.File]::WriteAllLines($InboxAck, $ack) } catch { }; return }
    if ($j.stop) { $x = $null; while ($Sync.Cmd.TryDequeue([ref]$x)) { }; while ($State.Queue.Count -gt 1) { $State.Queue.RemoveAt($State.Queue.Count - 1) }; $Sync.Stop = $true; try { if ($Sync.Proc -and -not $Sync.Proc.HasExited) { $Sync.Proc.Kill() } } catch { }; $ack.Add('stopped') }
    foreach ($t in @($j.tasks)) {
        $k = "$($t.k)"; $a = ("$($t.a)" -replace '["`]', '')
        if ($k -notmatch '^[a-z0-9]{2,20}$' -or $InboxAllowed -notcontains $k) { $ack.Add('skipped: ' + $k); continue }
        Queue-Run $k $a ("$($t.t)" -replace '["`]', '')
        $ack.Add('queued: ' + $k + ' ' + $a)
    }
    try { [System.IO.File]::WriteAllLines($InboxAck, $ack) } catch { }
}
$Parked = New-Object System.Collections.ArrayList
function Flush-Parked([switch]$All) {
    if ($Parked.Count -eq 0) { return }
    $now = Get-Date
    foreach ($p in @($Parked)) {
        if ($All -or $script:Seq -gt $p.since -or ($now - $p.t).TotalSeconds -gt 15) {
            [void]$Parked.Remove($p)
            Send-Json $p.ctx ('{"items":' + (Events-Since $p.since) + '}')
        }
    }
}
function Handle-Request($hc) {
    $rq = $hc.Request
    $path = $rq.Url.AbsolutePath
    $hostOk = "$($rq.UserHostName)" -in @(('127.0.0.1:' + $script:SrvPort), ('localhost:' + $script:SrvPort))
    if (-not $hostOk) { Send-Json $hc '{"error":"host"}' 403; return }
    $script:LastSeen = Get-Date
    if ($path -eq '/' -or $path -eq '/index.html') { Send-Bytes $hc $HtmlBytes 'text/html; charset=utf-8'; return }
    if ($path -eq '/favicon.ico') { Send-Bytes $hc (New-Object byte[] 0) 'image/x-icon' 204; return }
    if ($path -eq '/api/bye') { if ("$($rq.QueryString['k'])" -eq $script:SrvKey) { $script:ByeAt = Get-Date }; Send-Bytes $hc (New-Object byte[] 0) 'text/plain' 204; return }
    if ("$($rq.Headers['X-Alyman'])" -ne $script:SrvKey) { Send-Json $hc '{"error":"key"}' 403; return }
    $script:Connected = $true; $script:ByeAt = $null
    switch ($path) {
        '/api/ev' {
            $since = 0; [void][int]::TryParse("$($rq.QueryString['since'])", [ref]$since)
            if ($since -gt $script:Seq) { $since = 0 }
            if ($script:Seq -gt $since) { Send-Json $hc ('{"items":' + (Events-Since $since) + '}') } else { [void]$Parked.Add(@{ ctx = $hc; since = $since; t = (Get-Date) }) }
            return
        }
        '/api/boot' { Send-Json $hc (Boot-Json); return }
        '/api/run' {
            $b = Read-Body $rq; $k = "$($b.k)"
            if ($k -notmatch '^[a-z0-9]{2,20}$') { Send-Json $hc '{"error":"task"}' 400; return }
            Queue-Run $k "$($b.a)" "$($b.t)"
            Send-Json $hc '{"ok":true}'; return
        }
        '/api/stop' {
            $b = Read-Body $rq
            if ($b -and $b.all) { $x = $null; while ($Sync.Cmd.TryDequeue([ref]$x)) { }; while ($State.Queue.Count -gt 1) { $State.Queue.RemoveAt($State.Queue.Count - 1) }; Push-Ev 'stopped' $true }
            $Sync.Stop = $true
            try { if ($Sync.Proc -and -not $Sync.Proc.HasExited) { $Sync.Proc.Kill() } } catch { }
            Send-Json $hc '{"ok":true}'; return
        }
        '/api/bg' { $b = Read-Body $rq; if ("$($b.k)" -in 'status', 'devices', 'selfcheck', 'av', 'devprob') { $Sync.Bg.Enqueue(@{ k = "$($b.k)" }) }; Send-Json $hc '{"ok":true}'; return }
        '/api/tool' {
            $b = Read-Body $rq; $id = "$($b.id)"
            if (-not $Tools.ContainsKey($id)) { Send-Json $hc '{"error":"tool"}' 400; return }
            try { & $Tools[$id]; Send-Json $hc '{"ok":true}' } catch { Send-Json $hc '{"error":"failed"}' 500 }
            return
        }
        '/api/url' {
            $b = Read-Body $rq; $u = "$($b.u)"; $ok = $false
            try { $uri = [uri]$u; $ok = ($uri.Scheme -eq 'https' -and $UrlHosts.Contains($uri.Host.ToLower()) -and $u -notmatch '["\s]') } catch { }
            if (-not $ok) { Send-Json $hc '{"error":"url"}' 400; return }
            Open-Url $u; Send-Json $hc '{"ok":true}'; return
        }
        '/api/open' {
            $b = Read-Body $rq; $ok = $false
            if ($b.what) {
                $map = @{ root = $Ctx.Root; logs = $Ctx.LogDir; drivers = $Ctx.DrvDir; backups = (Join-Path $Ctx.Root 'Backups'); tools = $Ctx.ToolDir; firmware = (Join-Path $Ctx.Root 'Firmware') }
                $p = $map["$($b.what)"]; if ($p) { try { New-Item -ItemType Directory -Path $p -Force | Out-Null } catch { }; $ok = Open-Path $p }
            } elseif ($b.report) {
                $n = "$($b.report)"; if ($n -notmatch '[\\/:]') { $ok = Open-Path (Join-Path $Ctx.LogDir $n) }
            } elseif ($b.path) { $pp = "$($b.path)"; if (Test-Path -LiteralPath $pp -PathType Container) { $ok = Open-Path $pp } }   # folders only: never launches a file
            if ($ok) { Send-Json $hc '{"ok":true}' } else { Send-Json $hc '{"error":"path"}' 404 }
            return
        }
        '/api/pick' { $b = Read-Body $rq; $p = Pick-Path "$($b.kind)"; $script:LastSeen = Get-Date; $script:Tick = Get-Date; Send-Json $hc ('{"path":' + (JS "$p") + '}'); return }
        '/api/module' {
            $b = Read-Body $rq
            $mp = Join-Path $Ctx.ToolDir 'Modules\ADB-WIFI\ADB-WIFI.ps1'
            if (-not (Test-Path -LiteralPath $mp)) { Send-Json $hc '{"ok":false}'; return }
            $al = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $mp + '"'))
            if ("$($b.a)" -match '^[0-9]$') { $al += "$($b.a)" }
            try { Start-Process -FilePath 'powershell.exe' -ArgumentList $al -WorkingDirectory (Split-Path $mp -Parent); Send-Json $hc '{"ok":true}' } catch { Send-Json $hc '{"ok":false}' }
            return
        }
        '/api/cfg' {
            if ($rq.HttpMethod -eq 'POST') { Merge-Cfg (Read-Body $rq); Save-Cfg }
            Send-Json $hc ('{"cfg":' + (To-Json $Cfg) + '}'); return
        }
        '/api/job' {
            $b = Read-Body $rq
            if (-not $b -or -not $b.job) { Send-Json $hc '{"error":"job"}' 400; return }
            $o = Upsert-Job $b.job
            Send-Json $hc ('{"job":' + (To-Json $o) + '}'); return
        }
        '/api/jobs/export' {
            if ($Jobs.Count -eq 0) { Send-Json $hc '{"error":"empty"}' 404; return }
            $f = Join-Path $Ctx.LogDir ('ALYMAN-Jobs_' + (Get-Date -Format 'yyyy-MM-dd') + '.csv')
            try { @($Jobs) | Select-Object id, date, status, name, phone, model, imei, fault, acc, cond, work, price, paid, warrantyDays, readyAt, deliveredAt, backup | Export-Csv -LiteralPath $f -NoTypeInformation -Encoding UTF8; [void](Open-Path $f -Select); Send-Json $hc ('{"name":' + (JS (Split-Path $f -Leaf)) + '}') } catch { Send-Json $hc '{"error":"csv"}' 500 }
            return
        }
        '/api/reports' {
            $rows = New-Object System.Collections.Generic.List[object]
            try {
                foreach ($f in @(Get-ChildItem -LiteralPath $Ctx.LogDir -File -ErrorAction Stop | Where-Object { $_.Extension -in '.txt', '.csv', '.html', '.log' -and $_.Name -notlike '*.tmp' -and $_.Name -notlike 'RegBackup*' } | Sort-Object LastWriteTime -Descending | Select-Object -First 250)) {
                    $rows.Add(@{ name = $f.Name; when = $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm'); kb = [int][math]::Max(1, [math]::Round($f.Length / 1KB)) })
                }
            } catch { }
            Send-Json $hc ('{"files":' + (To-Json $rows.ToArray()) + '}'); return
        }
        '/api/report' {
            $n = "$($rq.QueryString['name'])"
            $fp = Join-Path $Ctx.LogDir $n
            if (-not $n -or $n -match '[\\/:]' -or -not (Test-Path -LiteralPath $fp -PathType Leaf)) { Send-Json $hc '{"error":"report"}' 404; return }
            $txt = ''; $trunc = $false
            try {
                $fi = Get-Item -LiteralPath $fp
                if ($fi.Length -gt 400KB) { $txt = (@(Get-Content -LiteralPath $fp -Tail 2500 -Encoding UTF8) -join "`n"); $trunc = $true } else { $txt = [System.IO.File]::ReadAllText($fp) }
            } catch { }
            Send-Json $hc ('{"text":' + (JS $txt) + ',"truncated":' + (To-Json $trunc) + '}'); return
        }
        default { Send-Json $hc '{"error":"route"}' 404; return }
    }
}

# the station folder can move: keep the MTP watcher pointed at a copy that exists
try {
    $wt0 = Get-ScheduledTask -TaskName 'ALYMAN TECH - MTP AutoFix' -ErrorAction SilentlyContinue
    if ($wt0) {
        $a0 = $wt0.Actions | Select-Object -First 1
        $t0 = "$($a0.Execute)"
        if ($t0 -match '(?i)powershell') { $t0 = if ("$($a0.Arguments)" -match '-File\s+"([^"]+)"') { $matches[1] } else { '' } }
        if (-not $t0 -or -not (Test-Path -LiteralPath $t0) -or "$($wt0.State)" -ne 'Running') {
            $Sync.Q.Enqueue(@{ k = 'line'; t = '  ↻ حارس MTP كان مربوطاً بمكان قديم أو متوقفاً — يُعاد تشغيله من الأداة الحالية'; l = 'warn' })
            Queue-Run 'watcher' '' 'إعادة ربط حارس MTP'
        }
    }
} catch { }

if ($script:TidyNotes.Count) { $Sync.Q.Enqueue(@{ k = 'line'; t = ('  ✔ ترتيب المجلد — إلى سلة المحذوفات: ' + ($script:TidyNotes -join ' · ')); l = 'ok' }) }

# ---------------------------------------------------------------- open the window, then serve until it closes
if ($Dev) { Write-Host ('ALYMAN dev server: ' + $Url) }
if (-not $NoWindow) { [void](Open-AppWindow $Url) }
try {
    if (-not ('AlymanCon.Win' -as [type])) { Add-Type -Name Win -Namespace AlymanCon -MemberDefinition '[DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow(); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int n);' }
    if (-not $Dev) { $hw = [AlymanCon.Win]::GetConsoleWindow(); if ($hw -ne [IntPtr]::Zero) { [void][AlymanCon.Win]::ShowWindow($hw, 0) } }
} catch { }

$script:LastSeen = Get-Date; $script:Connected = $false; $script:ByeAt = $null; $script:Tick = Get-Date
$started = Get-Date; $fallbackDone = $false
$pending = $Listener.GetContextAsync()
while ($true) {
    $got = $false
    try { $got = $pending.Wait(40) } catch { break }
    if ($got) {
        $c0 = $null
        try { $c0 = $pending.Result } catch { break }
        try { $pending = $Listener.GetContextAsync() } catch { break }
        try { $null = Handle-Request $c0 } catch { try { Send-Json $c0 ('{"error":' + (JS "$($_.Exception.Message)") + '}') 500 } catch { } }
    }
    [void](Pump)
    $null = Flush-Parked
    try { Check-Inbox } catch { }
    $now = Get-Date
    if (($now - $script:Tick).TotalSeconds -gt 8) { $script:LastSeen = $now; $started = $now; if ($script:ByeAt) { $script:ByeAt = $now } }   # the PC slept, or a dialog held this thread
    $script:Tick = $now
    if ($NoWindow) { continue }
    if ($State.Busy) { continue }                              # never quit under a running task; reopening the tool re-attaches to it
    if ($script:ByeAt -and ($now - $script:ByeAt).TotalSeconds -gt 3) { if ($script:LastSeen -le $script:ByeAt) { break } else { $script:ByeAt = $null } }
    if ($script:Connected) { if (($now - $script:LastSeen).TotalSeconds -gt 45) { break } }
    else {
        $w = ($now - $started).TotalSeconds
        if ($w -gt 25 -and -not $fallbackDone) { $fallbackDone = $true; Open-Url $Url }
        if ($w -gt 240) { break }
    }
}

# ---------------------------------------------------------------- clean shutdown
try { $Sync.Exit = $true; $Sync.Stop = $true } catch { }
try { if ($Sync.Proc -and -not $Sync.Proc.HasExited) { $Sync.Proc.Kill() } } catch { }
try { foreach ($p in @($Parked)) { try { $p.ctx.Response.Abort() } catch { } } } catch { }
try { $Listener.Stop(); $Listener.Close() } catch { }
try { Remove-Item -LiteralPath $InstFile -Force -ErrorAction SilentlyContinue } catch { }
foreach ($w in @($W1, $W2)) { try { [void]$w.h.AsyncWaitHandle.WaitOne(1200); $w.ps.Stop(); $w.ps.Dispose(); $w.rs.Close() } catch { } }
try { if ($script:Mx) { $script:Mx.ReleaseMutex(); $script:Mx.Dispose() } } catch { }
