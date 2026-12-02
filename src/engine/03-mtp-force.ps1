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

