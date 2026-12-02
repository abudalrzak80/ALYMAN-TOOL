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

