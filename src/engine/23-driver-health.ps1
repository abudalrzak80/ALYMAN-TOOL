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

