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


