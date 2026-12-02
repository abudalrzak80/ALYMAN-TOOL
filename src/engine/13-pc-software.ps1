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

