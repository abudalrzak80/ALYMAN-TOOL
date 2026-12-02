# ==================================================================
#  v10  -  DEVICE DOCTOR  (every Device Manager problem code -> meaning + fix)
#  codes: learn.microsoft.com/windows-hardware/drivers/install/device-manager-error-messages
# ==================================================================
$DevCodes = @{
    1  = @('الجهاز غير مضبوط — التعريف ناقص أو غير مكتمل', 'reinstall')
    3  = @('التعريف تالف أو الذاكرة لا تكفي', 'reinstall')
    9  = @('معلومات الجهاز بالريجستري غير صالحة', 'reinstall')
    10 = @('الجهاز لا يستطيع البدء', 'reinstall')
    12 = @('تعارض موارد مع جهاز آخر', 'reinstall')
    14 = @('يحتاج إعادة تشغيل الكمبيوتر ليعمل', 'reboot')
    16 = @('ويندوز لم يتعرّف على كل موارد الجهاز', 'reinstall')
    18 = @('يجب إعادة تثبيت التعريف', 'reinstall')
    19 = @('إعدادات الجهاز بالريجستري تالفة — غالباً فلتر يتيم', 'filters')
    21 = @('ويندوز يزيل الجهاز الآن', 'reboot')
    22 = @('الجهاز معطَّل', 'enable')
    24 = @('الجهاز غير موجود أو تعريفه غير مكتمل', 'reinstall')
    28 = @('لا يوجد تعريف مثبّت لهذا الجهاز', 'driver')
    29 = @('الجهاز معطَّل من إعدادات BIOS', 'bios')
    31 = @('ويندوز لا يستطيع تحميل التعريف المطلوب', 'filters')
    32 = @('خدمة التعريف معطَّلة', 'filters')
    33 = @('ويندوز لم يحدّد موارد الجهاز', 'reinstall')
    34 = @('الجهاز يحتاج ضبطاً يدوياً', 'none')
    35 = @('BIOS الكمبيوتر يحتاج تحديثاً لهذا الجهاز', 'bios')
    36 = @('تعارض IRQ — يُضبط من BIOS', 'bios')
    37 = @('التعريف فشل لحظة تشغيله', 'reinstall')
    38 = @('نسخة قديمة من التعريف ما زالت بالذاكرة', 'reboot')
    39 = @('التعريف تالف أو مفقود', 'filters')
    40 = @('مفتاح خدمة التعريف ناقص بالريجستري', 'reinstall')
    41 = @('التعريف تحمّل لكن ويندوز لم يجد الجهاز', 'reinstall')
    42 = @('جهاز مكرَّر بنفس المعرّف', 'reinstall')
    43 = @('الجهاز بلّغ عن عطل فأوقفه ويندوز — كابل · منفذ · أو هاردوير', 'reinstall')
    44 = @('برنامج أو خدمة أوقفت الجهاز', 'restart')
    45 = @('الجهاز غير موصول حالياً', 'none')
    46 = @('ويندوز يُطفأ — الجهاز غير متاح الآن', 'reboot')
    47 = @('الجهاز مجهَّز للإزالة الآمنة — افصله وأعد توصيله', 'none')
    48 = @('التعريف محظور لأن فيه مشاكل معروفة', 'driver')
    49 = @('سجل النظام (Registry) تجاوز الحد المسموح', 'none')
    50 = @('ويندوز لم يطبّق كل خصائص الجهاز', 'reinstall')
    51 = @('الجهاز ينتظر جهازاً آخر ليبدأ', 'none')
    52 = @('ويندوز لا يستطيع التحقق من توقيع التعريف', 'sign')
    53 = @('محجوز لمصحّح النواة', 'none')
    54 = @('فشل إعادة ضبط الجهاز', 'reboot')
    56 = @('ويندوز ما زال يضبط فئة هذا الجهاز', 'reboot')
}
$DevFixLabels = @{ reinstall = 'إعادة تعريف الجهاز'; filters = 'إصلاح الفلاتر وإعادة التعريف'; enable = 'تفعيل الجهاز'; restart = 'إعادة تشغيل الجهاز'
                   driver = 'تثبيت التعريف'; sign = 'حل التوقيع الرقمي'; reboot = 'يحتاج إعادة تشغيل'; bios = 'يُحل من BIOS'; none = '' }
function Mode-Family([string]$mode) {
    if ($mode -match 'MediaTek') { return 'mtk' }
    if ($mode -match 'Qualcomm') { return 'qc' }
    if ($mode -match 'Samsung') { return 'samsung' }
    if ($mode -match 'Unisoc|SPD') { return 'spd' }
    if ($mode -match 'Fastboot|Google') { return 'adb' }
    if ($mode -match 'Huawei|Honor') { return 'huawei' }
    if ($mode -match 'Apple') { return 'apple' }
    if ($mode -match 'Xiaomi|Oppo|Realme|OnePlus|Vivo|Motorola|LG|Sony|ZTE|Lenovo|HTC|Asus|Nokia') { return 'adb' }
    return ''
}
function Get-ProblemDevices {
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($b in @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.ConfigManagerErrorCode -ne 0 -and $_.ConfigManagerErrorCode -ne 45 -and -not ($_.ConfigManagerErrorCode -eq 24 -and "$($_.Name)" -match 'PS/2') })) {   # PS/2 ghosts from BIOS on USB-keyboard PCs are harmless
        $c = [int]$b.ConfigManagerErrorCode
        $info = $DevCodes[$c]; if (-not $info) { $info = @('مشكلة غير مصنّفة', 'reinstall') }
        $mode = Phone-Mode "$($b.DeviceID)"
        $fix = $info[1]
        $hw = ''; try { $hw = "$(@($b.HardwareID)[0])" } catch { }
        $rows.Add(@{ id = "$($b.DeviceID)"; name = $(if ($b.Name) { "$($b.Name)" } else { 'جهاز غير معروف' }); cls = "$($b.PNPClass)"; guid = "$($b.ClassGuid)"; code = $c
                     msg = $info[0]; fix = $fix; fixLabel = "$($DevFixLabels[$fix])"; mode = "$mode"; fam = (Mode-Family "$mode"); hw = $hw })
    }
    return , $rows
}
function Repair-ClassFilters([string]$classGuid) {
    $done = New-Object System.Collections.Generic.List[string]
    if ($classGuid -notmatch '^\{[0-9A-Fa-f\-]{36}\}$') { return , $done }
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\' + $classGuid
    foreach ($f in 'UpperFilters', 'LowerFilters') {
        $v = @((Get-ItemProperty -Path $key -Name $f -ErrorAction SilentlyContinue).$f | Where-Object { $_ })
        if ($v.Count -eq 0) { continue }
        $drop = @($v | Where-Object { -not (Svc-Exists $_) })
        if ($drop.Count -eq 0) { continue }
        $keep = @($v | Where-Object { Svc-Exists $_ })
        try {
            if ($keep.Count) { Set-ItemProperty -Path $key -Name $f -Value ([string[]]$keep) -Type MultiString -ErrorAction Stop }
            else { Remove-ItemProperty -Path $key -Name $f -Force -ErrorAction Stop }
            $done.Add($f + ' : ' + ($drop -join ', '))
        } catch { }
    }
    return , $done
}
function T-DevDoctor {
    Start-Report 'DEVICE DOCTOR'
    Head 'حلّال التعاريف — كل جهاز فيه مشكلة مع سببها وحلّها'
    Prog 'قراءة مدير الأجهزة…'
    $rows = Get-ProblemDevices
    if ($rows.Count -eq 0) { OK 'مدير الأجهزة نظيف — لا يوجد أي جهاز فيه مشكلة' }
    foreach ($r in $rows) {
        Say ''
        Say ('   ' + $r.name + $(if ($r.mode) { '   [' + $r.mode + ']' } else { '' })) 'warn'
        Say ('     Code ' + $r.code + ' : ' + $r.msg)
        if ($r.fixLabel) { Say ('     الحل : ' + $r.fixLabel) 'ok' }
        Say ('     ' + $r.id) 'dim'
        $script:Todo++
    }
    Prog ''
    Emit 'devprob' $rows.ToArray()
    Summary
    Save-Report 'DEVICE-DOCTOR.txt'
}
function T-DevFix {
    # arg: "<action>|<InstanceId>"   action = auto | reinstall | filters | enable | restart | driver
    $a = "$TaskArg"; $i = $a.IndexOf('|')
    if ($i -lt 1) { BAD 'طلب غير صالح'; return }
    $act = $a.Substring(0, $i); $id = $a.Substring($i + 1)
    $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if (-not $dev) { WARN 'الجهاز لم يعد موجوداً — ربما انفصل'; T-DevDoctor; return }
    $code = [int]$dev.ConfigManagerErrorCode
    if ($act -eq 'auto') { $inf = $DevCodes[$code]; $act = if ($inf) { $inf[1] } else { 'reinstall' } }
    Head ('إصلاح: ' + $dev.Name + '   (Code ' + $code + ')')
    $q = '"' + $id + '"'
    switch ($act) {
        'enable'  { $r = Run-Exe 'pnputil.exe' ('/enable-device ' + $q) -Quiet -TimeoutSec 60; if ($r.Code -ne 0) { try { Enable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop } catch { } }; OK 'طُلب تفعيل الجهاز' }
        'restart' { [void](Run-Exe 'pnputil.exe' ('/restart-device ' + $q) -Quiet -TimeoutSec 60); OK 'أُعيد تشغيل الجهاز' }
        'filters' {
            $bk = Join-Path $LogDir ('RegBackup_Class_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.reg')
            if ("$($dev.ClassGuid)" -match '^\{') { [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\" + $dev.ClassGuid + "`" `"" + $bk + "`" /y") -Quiet -TimeoutSec 30); NOTE ('نسخة من مفتاح الفئة: ' + $bk) }
            $fx = Repair-ClassFilters "$($dev.ClassGuid)"
            if ($fx.Count) { foreach ($x in $fx) { OK ('أُزيل فلتر يتيم — ' + $x) } } else { NOTE 'لا يوجد فلتر يتيم بفئة الجهاز — نكمل بإعادة التعريف' }
            if ($dev.ClassGuid -match '(?i)EEC5AD98|36FC9E60' -or $id -match 'MS_COMP_MTP') { foreach ($x in (Repair-MtpFilters)) { OK ('MTP/USB — ' + $x) } }
            [void](Run-Exe 'pnputil.exe' ('/remove-device ' + $q) -Quiet -TimeoutSec 60)
            [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90)
            OK 'أُعيد تعريف الجهاز'
        }
        'driver' {
            $mode = Phone-Mode $id; $fam = Mode-Family "$mode"
            if ($fam) { NOTE ('جهاز جوال: ' + $mode); $script:TaskArg = $fam; T-DriverFix }
            else {
                $infs = @(Get-ChildItem -Path $DrvDir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)
                if ($infs.Count) {
                    Say ('تجربة ' + $infs.Count + ' تعريف من مجلد Drivers…') 'h'
                    [void](Run-Exe 'pnputil.exe' ("/add-driver `"" + (Join-Path $DrvDir '*.inf') + "`" /subdirs /install") -Quiet -TimeoutSec 600)
                }
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90)
                $hw = ''; try { $hw = "$(@($dev.HardwareID)[0])" } catch { }
                if ($hw) { NOTE ('معرّف العتاد للبحث عن التعريف: ' + $hw) }
                NOTE 'إذا بقي بدون تعريف: «بحث عن تحديثات التعاريف» أو نزّل تعريف الشركة وحطّه بمجلد Drivers'
            }
        }
        'sign'    { WARN 'التعريف غير موقَّع رقمياً — ويندوز 11 يرفضه'; NOTE 'الحل: أدوات ويندوز ← «إعادة تشغيل متقدمة» ← Startup Settings ← 7 ثم ثبّت التعريف'; NOTE 'وتأكد أن عزل النواة (Memory Integrity) معطَّل: التحسين ← «تحسين ويندوز 11»' }
        'reboot'  { WARN 'هذا الجهاز يحتاج إعادة تشغيل الكمبيوتر ليكتمل' }
        'bios'    { WARN 'هذا العطل يُحل من إعدادات BIOS (تفعيل الجهاز أو تحديث BIOS)' }
        default   {
            [void](Run-Exe 'pnputil.exe' ('/remove-device ' + $q) -Quiet -TimeoutSec 60)
            [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90)
            OK 'حُذف الجهاز وأُعيد اكتشافه'
        }
    }
    Start-Sleep -Seconds 4
    $after = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if ($after -and [int]$after.ConfigManagerErrorCode -eq 0) { OK 'الجهاز يعمل الآن بدون مشاكل' }
    elseif ($after) { WARN ('ما زال Code ' + [int]$after.ConfigManagerErrorCode + ' — جرّب منفذاً/كابلاً آخر أو ثبّت تعريف الشركة') }
    else { NOTE 'الجهاز غير ظاهر الآن — افصله وأعد توصيله' }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
}
function T-FilterFix {
    Head 'تنظيف الفلاتر اليتيمة (USB / MTP)'
    $bk = Join-Path $LogDir ('RegBackup_USB_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.reg')
    [void](Run-Exe 'reg.exe' ("export `"HKLM\SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}`" `"" + $bk + "`" /y") -Quiet -TimeoutSec 30)
    NOTE ('نسخة احتياطية: ' + $bk)
    $fx = Repair-MtpFilters
    if ($fx.Count) { foreach ($x in $fx) { OK ('أُزيل: ' + $x) } } else { OK 'لا يوجد فلتر يتيم' }
}

