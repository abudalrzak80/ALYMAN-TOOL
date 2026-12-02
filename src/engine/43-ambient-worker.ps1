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

