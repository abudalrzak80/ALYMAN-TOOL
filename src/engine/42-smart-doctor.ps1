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

