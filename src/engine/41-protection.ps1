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

