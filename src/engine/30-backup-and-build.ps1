# ------------------------------------------------------------ customer backup (root only)
function T-Backup {
    Head 'نسخة احتياطية للجهاز'
    if (-not (Need-Adb)) { return }
    $name = "$TaskArg"; if (-not $name) { $name = 'زبون' }
    $safe = ($name -replace '[\\/:*?"<>|]', '_').Trim()
    $dst = Join-Path $BkRoot ($safe + '_' + (Get-Date -Format 'yyyy-MM-dd_HHmm'))
    New-Item -ItemType Directory -Path $dst -Force | Out-Null
    Prog 'خصائص الجهاز…'; $r = Adb-Run 'shell getprop' -Quiet -TimeoutSec 40; [System.IO.File]::WriteAllText((Join-Path $dst 'getprop.txt'), ($r.Lines -join "`r`n"), [System.Text.Encoding]::UTF8); OK 'خصائص الجهاز'
    Prog 'قائمة التطبيقات…'; $r = Adb-Run 'shell pm list packages -f' -Quiet -TimeoutSec 60; [System.IO.File]::WriteAllText((Join-Path $dst 'packages.txt'), ($r.Lines -join "`r`n"), [System.Text.Encoding]::UTF8); OK 'قائمة التطبيقات'
    foreach ($ns in 'global', 'secure', 'system') { $r = Adb-Run ("shell settings list " + $ns) -Quiet -TimeoutSec 30; [System.IO.File]::WriteAllText((Join-Path $dst ("settings-" + $ns + ".txt")), ($r.Lines -join "`r`n"), [System.Text.Encoding]::UTF8) }
    OK 'الإعدادات'
    try {
        $gp = (Get-Content -LiteralPath (Join-Path $dst 'getprop.txt') -Raw -Encoding UTF8)
        function GP([string]$n) { if ($gp -match ("\[" + [regex]::Escape($n) + "\]:\s*\[([^\]]*)\]")) { return $matches[1].Trim() }; return '' }
        $imei = Get-Imei
        $id = @('ALYMAN TECH - بطاقة هوية الجهاز قبل الشغل', ('التاريخ   : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm')), '',
                ('الماركة   : ' + (GP 'ro.product.brand')), ('الموديل   : ' + (GP 'ro.product.model')), ('الاسم البرمجي: ' + (GP 'ro.product.device')),
                ('السيريال  : ' + (GP 'ro.serialno')), ('أندرويد   : ' + (GP 'ro.build.version.release')), ('البناء    : ' + (GP 'ro.build.display.id')),
                ('Baseband  : ' + (GP 'gsm.version.baseband')), ('IMEI      : ' + $(if ($imei) { $imei } else { 'غير مقروء عبر ADB — اكتبه من الملصق/‏*#06#' })), '',
                'بعد الإصلاح: قارن IMEI و Baseband مع هالبطاقة — لازم يطابقوا الملصق الأصلي.')
        [System.IO.File]::WriteAllLines((Join-Path $dst 'IDENTITY.txt'), $id, (New-Object System.Text.UTF8Encoding $true))
        OK ('بطاقة هوية الجهاز: IMEI ' + $(if ($imei) { $imei } else { 'غير مقروء' }) + ' · Baseband ' + (GP 'gsm.version.baseband'))
    } catch { }
    $rr = Adb-Run 'shell su -c id' -Quiet -TimeoutSec 12
    if (-not ($rr -and (($rr.Lines -join ' ') -match 'uid=0'))) {
        WARN 'لا يوجد روت — adb ما بيقدر يسحب أقسام NVRAM/EFS'
        $note = @('ALYMAN TECH - ملاحظة النسخ', '', 'الجهاز بلا روت، فما انسحبت أقسام NVRAM/EFS/persist عبر adb.', 'انحفظ: خصائص الجهاز + قائمة التطبيقات + الإعدادات.', '', 'قبل الفلاش خذ نسخة الأقسام من أداتك المدفوعة واحفظها بنفس هذا المجلد:', '  Chimera: Backup > NVRAM/EFS   ·   DFT: Backup NVRAM/Security', '  EFT: Backup EFS/NVRAM        ·   TR: Backup Security')
        [System.IO.File]::WriteAllLines((Join-Path $dst 'READ-ME-FIRST.txt'), $note, (New-Object System.Text.UTF8Encoding $true))
    } else {
        OK 'يوجد روت — سحب الأقسام'
        $base = ''
        foreach ($p in '/dev/block/by-name', '/dev/block/platform/bootdevice/by-name', '/dev/block/mmcblk0/by-name') {
            $t = Adb-Run ("shell su -c `"ls " + $p + "`"") -Quiet -TimeoutSec 20
            if ($t -and (($t.Lines -join ' ') -notmatch 'No such file')) { $base = $p; break }
        }
        if ($base) {
            $names = 'nvram', 'nvdata', 'nvcfg', 'protect1', 'protect2', 'proinfo', 'seccfg', 'modemst1', 'modemst2', 'fsg', 'fsc', 'efs', 'persist'
            [void](Adb-Run 'shell su -c "mkdir -p /sdcard/ALYMAN_bk"' -Quiet -TimeoutSec 15)
            $n = 0
            foreach ($p in $names) { if (Stopping) { break }; Prog ("dd " + $p); $x = Adb-Run ("shell su -c `"dd if=" + $base + "/" + $p + " of=/sdcard/ALYMAN_bk/" + $p + ".img`"") -Quiet -TimeoutSec 60; if ($x) { $n++ } }
            $a = Adb-Path; if ($a) { [void](Run-Exe $a ("pull /sdcard/ALYMAN_bk `"" + (Join-Path $dst 'partitions') + "`"") -Quiet -TimeoutSec 300) }
            [void](Adb-Run 'shell su -c "rm -rf /sdcard/ALYMAN_bk"' -Quiet -TimeoutSec 20)
            OK ("انسحب " + $n + " قسم")
        } else { WARN 'مجلد by-name غير موجود — تخطّي الأقسام' }
    }
    Prog ''
    OK ("انتهت النسخة: " + $dst)
    Emit 'backup' @{ path = $dst; name = $safe; imei = "$imei" }
}

# ==================================================================
#  SYSTEM  -  build EXE, run action dispatcher
# ==================================================================
function T-BuildExe {
    Head 'بناء نسخة EXE من الأداة'
    if (-not $Ctx.AppPath -or $Ctx.IsExe) { WARN 'ابنِ الـ EXE من نسخة السكربت (ALYMAN.ps1) لا من الـ EXE نفسه'; return }
    $src = $Ctx.AppPath
    $out = Join-Path $Ctx.AppDir 'ALYMAN.exe'
    if (-not (Get-Module -ListAvailable -Name ps2exe)) {
        Say 'تثبيت وحدة ps2exe (مرة واحدة، من معرض PowerShell)…' 'h'
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
            if (-not (Get-PackageProvider -Name NuGet -ErrorAction SilentlyContinue)) { Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope CurrentUser -ErrorAction Stop | Out-Null }
            Install-Module ps2exe -Scope CurrentUser -Force -AllowClobber -ErrorAction Stop
            OK 'ثُبّتت ps2exe'
        } catch { BAD ('تعذّر تثبيت ps2exe (انترنت؟): ' + $_.Exception.Message); NOTE 'بدون انترنت: تقدر تستمر باستعمال ALYMAN.bat وهو يشغّل السكربت مباشرة'; return }
    }
    try { Import-Module ps2exe -ErrorAction Stop } catch { BAD $_.Exception.Message; return }
    Prog 'التحويل إلى EXE…'
    $icon = Join-Path $Ctx.AppDir 'alyman.ico'
    $p = @{ inputFile = $src; outputFile = $out; noConsole = $true; requireAdmin = $true; STA = $true; title = 'ALYMAN TECH'; product = 'ALYMAN TECH'; company = 'اليمان للاتصالات'; version = ($Ctx.Ver + '.0.0'); noOutput = $true; noError = $true }
    if (Test-Path $icon) { $p.iconFile = $icon }
    try {
        Invoke-ps2exe @p
        if (Test-Path $out) { OK ('تم! النسخة التنفيذية: ' + $out); NOTE 'شغّلها بدبل كليك (بتطلب صلاحيات المسؤول تلقائياً). أنشئ لها اختصاراً على سطح المكتب.'; Emit 'open' $Ctx.AppDir }
        else { BAD 'انتهى التحويل لكن ملف EXE لم يظهر' }
    } catch { BAD ('فشل التحويل: ' + $_.Exception.Message) }
    Prog ''
}

﻿
