# ==================================================================
#  PC  -  REPAIR
# ==================================================================
function T-FixNow {
    Head 'إصلاح المشاكل الشائعة'
    Say '[1] قفل تعريف TR Tools (libusb) كي لا يستبدله أي تحديث' 'h'
    $wg = Get-Winget
    if ($wg) {
        $r = Run-Exe $wg 'pin add --id mcuee.libusb-win32 --blocking --disable-interactivity --accept-source-agreements' -Quiet -TimeoutSec 120
        if ($r.Code -eq 0 -or ($r.Lines -join ' ') -match 'already|exists') { OK 'mcuee.libusb-win32 مقفول' } elseif (($r.Lines -join ' ') -match 'No package|not installed|No installed') { NOTE 'libusb غير مثبّت عبر winget' } else { WARN ('winget pin: ' + ($r.Lines -join ' ')) }
    } else { BAD 'winget غير موجود' }

    Say '[2] إطفاء توفير الطاقة على كل هابات USB' 'h'
    try {
        $n = 0; $tot = 0
        Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction Stop | ForEach-Object { if ($_.InstanceName -match 'USB') { $tot++; if ($_.Enable -ne $false) { try { Set-CimInstance -InputObject $_ -Property @{ Enable = $false } -ErrorAction Stop; $n++ } catch { } } } }
        OK ("انطفى على " + $n + " هاب (من " + $tot + ")")
    } catch { BAD $_.Exception.Message }

    Say '[3] خدمات الدونغلات والجوالات' 'h'
    foreach ($s in 'SCardSvr', 'ScDeviceEnum', 'WpdBusEnum') {
        $sv = Get-Service -Name $s -ErrorAction SilentlyContinue
        if ($sv) { Set-Service -Name $s -StartupType Automatic -ErrorAction SilentlyContinue; if ($sv.Status -ne 'Running') { Start-Service -Name $s -ErrorAction SilentlyContinue }; OK ($s + ' : ' + (Get-Service -Name $s).Status) }
    }

    Say '[4] مسح تعاريف الجوالات العالقة (أجهزة غير موصولة فقط)' 'h'
    $removed = 0
    foreach ($d in @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match 'VID_(2717|04E8|12D1|22D9|2D95|0E8D|05C6|1782)' -and $_.Status -ne 'OK' -and $_.Present -eq $false })) {
        $r = Run-Exe 'pnputil.exe' ("/remove-device `"" + $d.InstanceId + "`"") -Quiet -TimeoutSec 30
        if ($r.Code -eq 0) { $removed++ }
    }
    OK ("انمسح " + $removed + " مدخل عالق")

    Say '[5] تحديث خدمة Apple Mobile Device' 'h'
    if ($wg) {
        $r = Run-Exe $wg 'upgrade --id Apple.AppleMobileDeviceSupport --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity' -Quiet -TimeoutSec 900
        if ($r.Code -eq 0) { OK 'تحدّثت' } elseif (($r.Lines -join ' ') -match 'No available upgrade|No applicable|No installed') { OK 'محدّثة أصلاً (أو غير مثبّتة)' } else { NOTE ('winget: ' + (($r.Lines | Select-Object -Last 1) -join '')) }
    }
    Say ''; OK 'تم. شغّل «فحص شامل» للتأكد.'
}

function T-Repair {
    Head 'إصلاح ملفات ويندوز  (DISM + SFC)'
    Say '  DISM بيتوقف تلقائياً إذا تجاوز 30 دقيقة (ما رح يعلّق متل قبل)' 'dim'
    Say '[1/3] DISM /RestoreHealth' 'h'
    $d = Run-Exe 'dism.exe' '/Online /Cleanup-Image /RestoreHealth' -TimeoutSec 1800
    if (($d.Lines -join ' ') -match 'completed successfully|operation completed') { OK 'DISM انتهى بنجاح' }
    elseif ($d.TimedOut) { WARN 'DISM علّق — غالباً ويندوز أبديت خربان: شغّل «تصفير ويندوز أبديت» ثم أعد المحاولة' }
    elseif (-not $d.Stopped) { WARN 'DISM انتهى بملاحظات' }
    if (Stopping) { return }
    Say '[2/3] SFC /scannow' 'h'
    $s = Run-Exe 'sfc.exe' '/scannow' -Unicode -TimeoutSec 2700
    $txt = $s.Lines -join ' '
    if ($txt -match 'did not find any integrity violations') { OK 'ملفات النظام سليمة' }
    elseif ($txt -match 'successfully repaired') { OK 'انصلحت ملفات تالفة — أعد التشغيل' }
    elseif ($txt -match 'unable to fix') { WARN 'في ملفات ما انصلحت — راجع CBS.log' }
    if (Stopping) { return }
    Say '[3/3] فحص القرص (قراءة فقط)' 'h'
    $c = Run-Exe 'chkdsk.exe' ($env:SystemDrive + ' /scan') -Quiet -TimeoutSec 2400
    if (($c.Lines -join ' ') -match 'no problems|No further action') { OK 'نظام الملفات سليم' } else { NOTE (($c.Lines | Select-Object -Last 3) -join ' | ') }
}

function T-WUReset {
    Head 'تصفير ويندوز أبديت  (سريع وآمن)'
    $svc = 'wuauserv', 'bits', 'cryptsvc', 'msiserver'
    foreach ($s in $svc) { try { Stop-Service $s -Force -ErrorAction Stop; OK ("أوقف " + $s) } catch { NOTE ("كانت واقفة: " + $s) } }
    foreach ($p in "$env:SystemRoot\SoftwareDistribution", "$env:SystemRoot\System32\catroot2") {
        $bak = $p + '.alyman-old'
        try {
            if (Test-Path $bak) { Remove-Item $bak -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path $p) { Rename-Item $p $bak -ErrorAction Stop; OK ((Split-Path $p -Leaf) + " ← ويندوز بيبنيه من جديد") }
        } catch { BAD ((Split-Path $p -Leaf) + " : " + $_.Exception.Message) }
    }
    foreach ($s in $svc) { try { Start-Service $s -ErrorAction Stop; OK ("شغّل " + $s) } catch { } }
    Say ''; Say '  أعد تشغيل الكمبيوتر ثم: الإعدادات ← Windows Update ← Check for updates' 'warn'
}

function T-NetReset {
    Head 'إصلاح الشبكة'
    foreach ($c in @(@('ipconfig.exe', '/flushdns', 'مسح كاش DNS'), @('netsh.exe', 'winsock reset', 'Winsock'), @('netsh.exe', 'int ip reset', 'TCP/IP'), @('netsh.exe', 'winhttp reset proxy', 'البروكسي'))) {
        $r = Run-Exe $c[0] $c[1] -Quiet -TimeoutSec 60
        if ($r.Code -eq 0) { OK $c[2] } else { WARN ($c[2] + ' (رمز ' + $r.Code + ')') }
    }
    Say ''; Say '  أعد تشغيل الكمبيوتر ليكتمل الإصلاح' 'warn'
}

function T-TimeSync {
    Head 'ضبط الوقت والتاريخ'
    Say ("  الوقت الحالي: " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + "   المنطقة: " + (Get-TimeZone).Id)
    Set-Service w32time -StartupType Automatic -ErrorAction SilentlyContinue
    Start-Service w32time -ErrorAction SilentlyContinue
    [void](Run-Exe 'w32tm.exe' '/config /manualpeerlist:"time.windows.com,0x9 pool.ntp.org,0x9" /syncfromflags:manual /update' -Quiet -TimeoutSec 60)
    $r = Run-Exe 'w32tm.exe' '/resync /force' -Quiet -TimeoutSec 60
    if ($r.Code -eq 0) { OK ("تمت المزامنة — الوقت الآن " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) } else { WARN ('المزامنة فشلت: ' + ($r.Lines -join ' ')) }
    NOTE 'تراخيص Chimera/DFT/EFT تفشل إذا الوقت منحرف دقائق'
}

function T-Spooler {
    Head 'تصفير طابور الطباعة'
    Stop-Service Spooler -Force -ErrorAction SilentlyContinue
    $n = @(Get-ChildItem "$env:SystemRoot\System32\spool\PRINTERS" -ErrorAction SilentlyContinue).Count
    Remove-Item "$env:SystemRoot\System32\spool\PRINTERS\*" -Force -ErrorAction SilentlyContinue
    Start-Service Spooler -ErrorAction SilentlyContinue
    OK ("انمسح " + $n + " ملف عالق — الطابعة جاهزة")
}

function T-IconCache {
    Head 'إعادة بناء كاش الأيقونات والصور المصغّرة'
    Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    $n = 0
    foreach ($f in @(Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Explorer') -Filter '*cache_*.db' -Force -ErrorAction SilentlyContinue) + @(Get-Item (Join-Path $env:LOCALAPPDATA 'IconCache.db') -Force -ErrorAction SilentlyContinue)) {
        if ($f) { Remove-Item $f.FullName -Force -ErrorAction SilentlyContinue; $n++ }
    }
    Start-Process explorer.exe
    OK ("انمسح " + $n + " ملف كاش — الأيقونات رح تنبني من جديد")
}

