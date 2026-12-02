# ==================================================================
#  PHONE
# ==================================================================
function Get-Imei {
    foreach ($k in @('ril.gsm.imei', 'persist.radio.imei', 'gsm.imei', 'ro.ril.oem.imei', 'persist.sys.imei1')) {
        $r = Adb-Run ("shell getprop " + $k) -Quiet -TimeoutSec 15
        if ($r) { $v = (($r.Lines -join '') -replace '[^0-9,]', '').Split(',')[0]; if ($v.Length -ge 14) { return $v } }
    }
    foreach ($tx in 1, 3, 4) {
        $r = Adb-Run ("shell service call iphonesubinfo " + $tx) -Quiet -TimeoutSec 15
        if (-not $r) { continue }
        $s = ''
        foreach ($m in [regex]::Matches(($r.Lines -join "`n"), "'([^']*)'")) { $s += $m.Groups[1].Value }
        $s = $s -replace '[^0-9]', ''
        if ($s.Length -ge 14) { return $s.Substring(0, [Math]::Min(15, $s.Length)) }
    }
    return ''
}
function Detect-Plat([string]$plat, [string]$chip) {
    $s = "$plat $chip"
    if ($s -match 'gs\d{3}|zuma|tensor') { return 'tensor' }
    if ($s -match 'mt\d|mediatek|dimensity|helio') { return 'mtk' }
    if ($s -match 'sm\d|msm|sdm|qcom|snapdrag|kona|lahaina|taro|kalama|pineapple|bengal|holi|lito') { return 'qc' }
    if ($s -match 'sp\d|ums\d|unisoc|spreadtrum') { return 'spd' }
    if ($s -match 'kirin|hi\d') { return 'kirin' }
    if ($s -match 'exynos|universal\d|s5e') { return 'exynos' }
    return 'other'
}
function T-ReadDevice {
    Head 'قراءة الجوال'
    $st = Adb-State
    if ($st -eq 'noadb') { Emit 'devcard' @{ state = 'noadb' }; return }
    if ($st -ne 'ok' -and $st -ne 'recovery') {
        $fb = Find-Cli 'fastboot'
        if ($fb) {
            $f = Run-Exe $fb 'devices' -Quiet -TimeoutSec 20
            if (@($f.Lines | Where-Object { $_ -match '\S+\s+fastboot' }).Count -gt 0) { OK 'الجوال بوضع Fastboot'; T-FbInfo; return }
        }
        Emit 'devcard' @{ state = $st }
        [void](Need-Adb)
        return
    }
    Prog 'قراءة خصائص الجهاز…'
    $r = Adb-Run 'shell getprop' -Quiet -TimeoutSec 40
    $all = ($r.Lines -join "`n")
    function P([string]$n) { if ($all -match ("\[" + [regex]::Escape($n) + "\]:\s*\[([^\]]*)\]")) { return $matches[1].Trim() }; return '' }
    $brand = P 'ro.product.brand'; if (-not $brand) { $brand = P 'ro.product.manufacturer' }
    $model = P 'ro.product.model'
    $mkt = P 'ro.product.marketname'
    $dev = P 'ro.product.device'
    $andr = P 'ro.build.version.release'
    $sdk = P 'ro.build.version.sdk'
    $build = P 'ro.build.display.id'; if (-not $build) { $build = P 'ro.build.id' }
    $patch = P 'ro.build.version.security_patch'
    $plat = P 'ro.board.platform'; if (-not $plat) { $plat = P 'ro.hardware' }
    $chip = P 'ro.soc.model'
    $ser = P 'ro.serialno'; if (-not $ser) { $ser = P 'ro.boot.serialno' }
    $vbs = P 'ro.boot.verifiedbootstate'
    $lock = P 'ro.boot.flash.locked'
    $region = P 'ro.miui.region'; foreach ($rk in 'ro.csc.sales_code', 'ro.boot.sales_code', 'persist.omc.sales_code', 'ro.oem.key1') { if (-not $region) { $region = P $rk } }
    Prog 'قراءة IMEI…'
    $imei = Get-Imei
    $lockTxt = 'غير معروف'
    if ($lock -eq '0' -or $vbs -eq 'orange' -or $vbs -eq 'red') { $lockTxt = 'مفتوح (unlocked)' }
    elseif ($lock -eq '1' -or $vbs -eq 'green') { $lockTxt = 'مقفل (locked)' }
    Prog 'فحص الروت…'
    $rootTxt = 'لا'
    $rr = Adb-Run 'shell su -c id' -Quiet -TimeoutSec 12
    if ($rr -and (($rr.Lines -join ' ') -match 'uid=0')) { $rootTxt = 'نعم' }
    $bat = ''; $b = Adb-Run 'shell dumpsys battery' -Quiet -TimeoutSec 15
    if ($b -and (($b.Lines -join "`n") -match '(?m)^\s*level:\s*(\d+)')) { $bat = "$($matches[1])%" }
    $platType = Detect-Plat $plat $chip
    $name = ($brand + ' ' + $model).Trim()
    Emit 'devcard' @{
        state = 'ok'; brand = $brand; model = $model; market = $mkt; dev = $dev; android = $andr; sdk = $sdk
        build = $build; patch = $patch; plat = $plat; chip = $chip; platType = $platType; serial = $ser
        imei = $imei; lock = $lockTxt; root = $rootTxt; battery = $bat; region = $region; name = $name
    }
    OK ("قُرئ: " + $name + "  ·  أندرويد " + $andr + "  ·  " + $platType.ToUpper())
    if (-not $imei) { NOTE 'تعذّرت قراءة IMEI عبر ADB (أندرويد 10+ يمنعها) — اقرأه من ‎*#06#‎ أو من أداتك المدفوعة' }
    Emit 'devout' $all
}
function T-FbInfo {
    Head 'معلومات Fastboot'
    $fb = Find-Cli 'fastboot'; if (-not $fb) { BAD 'fastboot غير موجود'; return }
    $r = Run-Exe $fb 'getvar all' -Quiet -TimeoutSec 30
    $card = @{ state = 'fastboot' }
    foreach ($l in $r.Lines) {
        if ($l -match 'product:\s*(\S+)') { $card.model = $matches[1]; Say ("  product   : " + $matches[1]) }
        elseif ($l -match 'unlocked:\s*(\S+)') { $card.lock = $(if ($matches[1] -match 'yes') { 'مفتوح' } else { 'مقفل' }); Say ("  unlocked  : " + $matches[1]) }
        elseif ($l -match 'anti:\s*(\S+)') { Say ("  anti (ARB): " + $matches[1]) 'warn' }
        elseif ($l -match 'current-slot:\s*(\S+)') { Say ("  slot      : " + $matches[1]) }
        elseif ($l -match '(serialno|hw-revision|battery-voltage|is-userspace):\s*(\S+)') { Say ("  " + $matches[1] + " : " + $matches[2]) 'dim' }
    }
    Emit 'devcard' $card
}
function T-AdbCmd {
    $c = "$TaskArg"
    switch ($c) {
        'devices'   { Head 'adb devices'; $r = Adb-Run 'devices -l' -TimeoutSec 30 }
        'reboot'    { Head 'إعادة تشغيل الجوال'; if (Need-Adb) { [void](Adb-Run 'reboot' -TimeoutSec 20); OK 'أُرسل أمر إعادة التشغيل' } }
        'recovery'  { Head 'الدخول إلى Recovery'; if (Need-Adb) { [void](Adb-Run 'reboot recovery' -TimeoutSec 20); OK 'الجوال يعيد الإقلاع إلى Recovery' } }
        'bootloader'{ Head 'الدخول إلى Bootloader/Fastboot'; if (Need-Adb) { [void](Adb-Run 'reboot bootloader' -TimeoutSec 20); OK 'الجوال يدخل وضع Fastboot' } }
        'fbreboot'  { Head 'الخروج من Fastboot'; $fb = Find-Cli 'fastboot'; if ($fb) { [void](Run-Exe $fb 'reboot' -TimeoutSec 20); OK 'أُرسل الأمر' } }
        'killserver'{ Head 'إعادة تشغيل خدمة ADB'; [void](Adb-Run 'kill-server' -Quiet -TimeoutSec 15); Start-Sleep 1; $r = Adb-Run 'devices -l' -TimeoutSec 30 }
        'screenshot'{ T-Screenshot }
        default     { Head 'ADB'; if (Need-Adb) { $r = Adb-Run $c -TimeoutSec 60 } }
    }
}
function T-FbFlash {
    # arg = "<partition>|<file>"   only boot / recovery are allowed on purpose
    $parts = "$TaskArg" -split '\|', 2
    $part = $parts[0]; $file = if ($parts.Count -gt 1) { $parts[1] } else { '' }
    Head ("تفليش " + $part + " عبر Fastboot")
    if ($part -notin @('boot', 'recovery')) { BAD 'مسموح فقط boot أو recovery'; return }
    if (-not (Test-Path -LiteralPath $file) -or $file -notmatch '\.img$') { BAD 'اختر ملف .img صحيح'; return }
    if ((Get-Item -LiteralPath $file).Length -lt 1MB) { BAD 'الملف صغير بشكل غير طبيعي — غالباً تالف'; return }
    $fb = Find-Cli 'fastboot'; if (-not $fb) { BAD 'fastboot غير موجود'; return }
    $d = Run-Exe $fb 'devices' -Quiet -TimeoutSec 20
    if (@($d.Lines | Where-Object { $_ -match '\S+\s+fastboot' }).Count -ne 1) { BAD 'لازم جهاز واحد فقط بوضع Fastboot'; return }
    $u = Run-Exe $fb 'getvar unlocked' -Quiet -TimeoutSec 20
    if (($u.Lines -join ' ') -match 'unlocked:\s*no') { BAD 'البوتلودر مقفل — التفليش سيُرفض. فكّه أولاً بالطريقة الرسمية'; return }
    NOTE ("الملف: " + $file)
    $r = Run-Exe $fb ("flash " + $part + " `"" + $file + "`"") -TimeoutSec 300
    if ($r.Code -eq 0 -and (($r.Lines -join ' ') -notmatch 'FAILED|error')) { OK ("تم تفليش " + $part + " — أعد تشغيل الجهاز من زر «الخروج من Fastboot»") }
    else { BAD ("فشل التفليش (رمز " + $r.Code + ") — راجع السطور أعلاه") }
}
function T-Screenshot {
    Head 'لقطة شاشة من الجوال'
    if (-not (Need-Adb)) { return }
    $a = Adb-Path; if (-not $a) { return }
    $dst = Join-Path $Root ("Backups\Customer\screenshot_" + (Get-Date -Format 'yyyy-MM-dd_HHmmss') + '.png')
    [void](Adb-Run 'shell screencap -p /sdcard/alyman_sc.png' -Quiet -TimeoutSec 30)
    [void](Adb-Run ("pull /sdcard/alyman_sc.png `"" + $dst + "`"") -Quiet -TimeoutSec 40)
    [void](Adb-Run 'shell rm /sdcard/alyman_sc.png' -Quiet -TimeoutSec 15)
    if (Test-Path $dst) { OK ("انحفظت: " + $dst); Emit 'open' $dst } else { WARN 'تعذّر أخذ اللقطة' }
}
function T-Scrcpy {
    Head 'مرآة شاشة الجوال (Scrcpy)'
    $s = Find-Cli 'scrcpy'
    if (-not $s) { BAD 'Scrcpy غير مثبّت — ثبّته من: الكمبيوتر ← البرامج ← «برامج الجوال»'; return }
    if (-not (Need-Adb)) { return }
    try { Start-Process -FilePath $s -WorkingDirectory (Split-Path $s -Parent); OK 'فُتحت نافذة المرآة' } catch { BAD $_.Exception.Message }
}
function T-DrvOpenPage {
    $u = "$TaskArg"
    $ok = $false; try { $ok = ([uri]$u).Scheme -eq 'https' } catch { }
    if (-not $ok) { WARN 'الرابط مرفوض — مسموح روابط https فقط'; return }
    try { Start-Process $u } catch { Emit 'open' $u }; OK ('فُتح: ' + $u)
}

