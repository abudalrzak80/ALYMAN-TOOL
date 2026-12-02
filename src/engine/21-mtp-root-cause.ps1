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

