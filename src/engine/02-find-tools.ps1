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

