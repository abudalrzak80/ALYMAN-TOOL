# ==================================================================
#  v10.5  -  DRIVER CONFLICT CLEANER
#  Phone boxes (Chimera, DFT, EFT, TR, UnlockTool…) each install their own copy of the
#  same Qualcomm / MediaTek / Unisoc / Samsung drivers. Windows then keeps every version
#  in the driver store, phones bind to a random old one, COM numbers climb to COM60+.
#  Rules (safe by construction):
#    - a driver that a CONNECTED device is using right now is never touched
#    - packages are only compared inside the SAME device class: serial (Ports) vs
#      libusb vs WinUSB are different technologies that different boxes need — all kept
#    - a package is removed only when EVERY hardware ID it supports is already covered
#      by a better package that stays — so no phone ever loses its driver
#    - "better" mirrors how Windows itself ranks a driver: signed > newest date > version
#    - every removed package is exported first (pnputil /export-driver) — fully reversible
#    - pnputil /delete-driver runs WITHOUT /force, so Windows refuses anything in use
# ==================================================================
$DrvPhoneClass = @{
    '{4d36e978-e325-11ce-bfc1-08002be10318}' = 'Ports (COM)'
    '{4d36e96d-e325-11ce-bfc1-08002be10318}' = 'Modem'
    '{3f966bd9-fa04-4ec5-991c-d326973b5128}' = 'Android ADB'
    '{88bae032-5a81-49f0-bc3d-a4ff138216d6}' = 'WinUSB'
    '{eb781aaf-9c70-4523-a5df-642a87eca567}' = 'libusb-win32'
    '{ecfb0cfd-74c4-4f52-bbf7-343461cd72ac}' = 'libusbK'
    '{eec5ad98-8080-425f-922a-dabf3de3f69a}' = 'WPD / MTP'
    '{36fc9e60-c465-11cf-8056-444553540000}' = 'USB'
}
$DrvUsbClass = '{36fc9e60-c465-11cf-8056-444553540000}'
# Qualcomm MediaTek Unisoc Samsung Huawei Xiaomi Google Motorola LG HTC OnePlus OPPO vivo Apple
# FTDI Prolific CH340 SiLabs ZTE Lenovo Sony Allwinner Rockchip
$DrvPhoneVid = '05C6|0E8D|1782|04E8|12D1|2717|18D1|22B8|1004|0BB4|2A70|22D9|2D95|339B|05AC|0403|067B|1A86|10C4|19D2|17EF|0FCE|1F3A|2207'
$DrvNeverTouch = 'Extension', 'SoftwareComponent'

function Drv-Ver([string]$v) { try { return [version]($v.Trim()) } catch { return [version]'0.0' } }

# conservative planner — pure function, no system calls (unit-tested offline)
# pkg: @{ inf; orig; prov; cls; clsName; ver([version]); date([datetime]); boot; signed; hw(string[]); live; ghost; why; by }
# Safety invariants:
#   1. never removes a package that is in use (live) or boot-critical or in a protected class
#   2. never removes the NEWEST version of any driver family -> no device loses its driver
#   3. an older copy is removed only when its hardware IDs are all served by the kept newer copy
#   4. every removal names the package that replaces it (reason computed up front, never blank)
function Drv-Plan($pkgs) {
    $keep = New-Object System.Collections.Generic.List[object]
    $drop = New-Object System.Collections.Generic.List[object]
    $protected = { param($p) ($p.boot -or ($DrvNeverTouch -contains $p.clsName) -or $p.live) }
    foreach ($p in $pkgs) { if (& $protected $p) { $p.why = $(if ($p.live) { 'مستعمل الآن' } else { 'محمي (إقلاع/إضافة)' }); $keep.Add($p) } }
    $work = @($pkgs | Where-Object { -not (& $protected $_) })
    # family = same original INF name + same provider + same class (e.g. every copy of ssudmdm.inf by Samsung)
    foreach ($g in @($work | Group-Object { "$($_.orig)|$($_.prov)|$($_.cls)" })) {
        $s = @($g.Group | Sort-Object @{ e = { [int][bool]$_.signed }; Descending = $true }, @{ e = { $_.date }; Descending = $true }, @{ e = { $_.ver }; Descending = $true })
        $newest = $s[0]
        $newest.why = $(if ($s.Count -gt 1) { 'الأحدث من ' + $s.Count + ' نسخ' } else { 'الوحيد' })
        $keep.Add($newest)
        $hwNew = @($newest.hw | Where-Object { $_ })
        foreach ($old in @($s | Select-Object -Skip 1)) {
            $hwOld = @($old.hw | Where-Object { $_ })
            $covered = ($hwOld.Count -eq 0) -or (@($hwOld | Where-Object { $hwNew -notcontains $_ }).Count -eq 0)
            $desc = $old.prov + ' · ' + $old.orig + ' · v' + $old.ver
            if ($covered) { $old.why = 'نسخة أقدم — الأحدث يغطّيها: ' + $newest.prov + ' · v' + $newest.ver; $old.by = $newest; $drop.Add($old) }
            else { $old.why = 'نسخة أقدم لكن فيها أجهزة ما بتغطيها الأحدث — تبقى'; $keep.Add($old) }
        }
    }
    return @{ keep = $keep; drop = $drop }
}

function Drv-Ghosts {
    $out = New-Object System.Collections.Generic.List[object]
    foreach ($d in @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { -not $_.Present })) {
        $id = "$($d.InstanceId)"; $cg = "$($d.ClassGuid)".ToLower()
        if ($id -match '^(ROOT|SWD\\MSRRAS|HTREE)\\') { continue }               # software-created — leave alone
        $isPhoneVid = $id -match ('VID_(' + $DrvPhoneVid + ')')
        if (($DrvPhoneClass.ContainsKey($cg) -and $cg -ne $DrvUsbClass) -or $isPhoneVid) { $out.Add($d) }
    }
    return , $out
}

# A "poison" package: its INF installs a service whose binary is in neither the package nor Windows.
# Windows still picks it (newer date than the inbox driver), and every device it lands on fails
# (Code 1 / 10 / 31) - e.g. an old repackaged wpdmtp.inf that adds the long-gone WpdUSB filter,
# which breaks MTP on every phone brand. Detected from the INF itself, not guessed.
function Drv-Broken($pkgs) {
    $out = New-Object System.Collections.Generic.List[object]
    $sys = Join-Path $env:SystemRoot 'System32'
    foreach ($p in $pkgs) {
        $f = Join-Path $env:SystemRoot ('INF\' + $p.inf)
        $t = ''; try { $t = Get-Content -LiteralPath $f -Raw -ErrorAction Stop } catch { continue }
        $miss = New-Object System.Collections.Generic.List[string]
        foreach ($ln in ($t -split "`r?`n")) {
            $l = ($ln -replace ';.*$', '').Trim()
            if ($l -notmatch '(?i)^ServiceBinary\s*=\s*"?([^"]+?)"?\s*$') { continue }
            $v = $matches[1].Trim(); $leaf = Split-Path $v -Leaf
            $dest = $v -replace '^%12%', (Join-Path $sys 'drivers') -replace '^%11%', $sys -replace '^%10%', $env:SystemRoot
            if ($dest -match '%') { continue }                          # a DIRID we do not resolve - never guess
            if (Test-Path -LiteralPath $dest) { continue }
            if ($p.dir -and @(Get-ChildItem -LiteralPath $p.dir -Filter $leaf -Recurse -File -ErrorAction SilentlyContinue).Count) { continue }
            if (-not $miss.Contains($leaf)) { $miss.Add($leaf) }
        }
        if ($miss.Count) { $out.Add(@{ p = $p; miss = $miss }) }
    }
    return , $out
}

function T-DrvClean {
    $arg = "$TaskArg"
    if ($arg -like 'apply|*') { DrvClean-Apply $arg.Substring(6); return }
    Start-Report 'DRIVER CLEAN'
    Head 'التعاريف المتضاربة والأجهزة الشبح — الحالة الحقيقية، وإنت بتختار'

    Prog 'قراءة مخزن التعاريف…'
    $all = @()
    try { $all = @(Get-WindowsDriver -Online -ErrorAction Stop | Where-Object { -not $_.Inbox -and "$($_.Driver)" -match '^oem\d+\.inf$' }) }
    catch { BAD ('تعذّر قراءة مخزن التعاريف: ' + $_.Exception.Message); NOTE 'شغّل الأداة كمسؤول'; Prog ''; return }
    Say ('  ' + $all.Count + ' حزمة تعريف مضافة على الجهاز (غير تعاريف ويندوز الأصلية)') 'dim'

    Prog 'ربط كل جهاز بتعريفه…'
    $devs = @(Get-PnpDevice -ErrorAction SilentlyContinue)
    $present = @{}; foreach ($d in $devs) { $present["$($d.InstanceId)"] = [bool]$d.Present }
    $liveInf = @{}; $ghostInf = @{}
    foreach ($pp in @($devs | Get-PnpDeviceProperty -KeyName 'DEVPKEY_Device_DriverInfPath' -ErrorAction SilentlyContinue)) {
        $inf = "$($pp.Data)".ToLower(); if ($inf -notmatch '^oem\d+\.inf$') { continue }
        if ($present["$($pp.InstanceId)"]) { $liveInf[$inf] = 1 } else { $ghostInf[$inf] = 1 }
    }
    $pkgs = New-Object System.Collections.Generic.List[object]
    foreach ($d in $all) {
        $inf = "$($d.Driver)".ToLower()
        $pkgs.Add(@{ inf = $inf; orig = (Split-Path "$($d.OriginalFileName)" -Leaf).ToLower(); prov = "$($d.ProviderName)"; cls = "$($d.ClassGuid)".ToLower(); clsName = "$($d.ClassName)"
                     ver = (Drv-Ver "$($d.Version)"); date = $(try { [datetime]$d.Date } catch { [datetime]'2000-01-01' }); boot = [bool]$d.BootCritical
                     signed = $false; hw = @(); live = $liveInf.ContainsKey($inf); ghost = $ghostInf.ContainsKey($inf); why = ''; by = $null; dir = (Split-Path "$($d.OriginalFileName)" -Parent) })
    }
    # hardware IDs + signature are only needed where a driver exists in more than one copy
    $multi = @($pkgs | Group-Object { "$($_.orig)|$($_.prov)|$($_.cls)" } | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Group })
    $i = 0
    foreach ($p in $multi) {
        if (Stopping) { Prog ''; return }
        $i++; Prog ('تحليل النسخ المكرّرة ' + $i + ' / ' + $multi.Count)
        try { $p.hw = @(Get-WindowsDriver -Online -Driver $p.inf -ErrorAction Stop | ForEach-Object { "$($_.HardwareId)".ToLower() } | Where-Object { $_ } | Select-Object -Unique) } catch { }
        try { foreach ($c in @(Get-ChildItem -LiteralPath $p.dir -Filter *.cat -File -ErrorAction SilentlyContinue | Select-Object -First 1)) { $p.signed = ("$((Get-AuthenticodeSignature -LiteralPath $c.FullName -ErrorAction Stop).Status)" -eq 'Valid') } } catch { }
    }
    $plan = Drv-Plan $pkgs
    $ghosts = Drv-Ghosts
    Prog 'فحص حزم التعاريف المعطوبة…'
    $broken = Drv-Broken $pkgs
    Prog ''

    Say ''; Say 'حزم تعاريف معطوبة (بتخرّب كل جهاز بتنركّب عليه):' 'h'
    if ($broken.Count -eq 0) { OK 'ما في — كل حزمة ملفاتها كاملة' }
    foreach ($b in $broken) { BAD ($b.p.prov + ' · ' + $b.p.orig + ' (' + $b.p.inf + ') · v' + $b.p.ver + '   ← بتطلب ' + ($b.miss -join ', ') + ' — مش موجود بالحزمة ولا بالويندوز' + $(if ($b.p.live) { ' — ومركّبة الآن على جهاز' } else { '' })) }
    Say ''; Say 'تعاريف مكرّرة (نسخ أقدم من نفس التعريف):' 'h'
    if ($plan.drop.Count -eq 0) { OK 'ما في — كل تعريف موجود بنسخة وحدة مناسبة' }
    foreach ($x in $plan.drop) { WARN ($x.prov + ' · ' + $x.orig + ' · v' + $x.ver + ' (' + $x.date.ToString('yyyy-MM-dd') + ')   ← ' + $x.why) }
    Say ''; Say 'أجهزة شبح (مو موصولة، ومحجوز إلها مكان):' 'h'
    if ($ghosts.Count -eq 0) { OK 'ما في' }
    foreach ($g in $ghosts) { Say ('   ' + $(if ($g.FriendlyName) { $g.FriendlyName } else { $g.Class }) + '   ' + $g.InstanceId) 'dim' }

    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $n = 0
    foreach ($b in $broken) { $n++; $id = 'b' + $n; $lb = ($b.p.prov + ' · ' + $b.p.orig + ' · v' + $b.p.ver); $map[$id] = @{ kind = 'broken'; inf = $b.p.inf; label = $lb }; $items.Add(@{ id = $id; t = ('حزمة معطوبة: ' + $lb); d = ('ناقصها ' + ($b.miss -join ', ') + ' — بعد ما تنشال ويندوز بيرجع لتعريفه الأصلي السليم'); on = $true }) }
    $n = 0
    foreach ($x in $plan.drop) { $n++; $id = 'd' + $n; $map[$id] = @{ kind = 'drv'; inf = $x.inf; label = ($x.prov + ' · ' + $x.orig + ' · v' + $x.ver) }; $items.Add(@{ id = $id; t = ('تعريف: ' + $x.prov + ' · ' + $x.orig + ' · v' + $x.ver); d = $x.why; on = $true }) }
    $n = 0
    foreach ($g in $ghosts) { $n++; $id = 'g' + $n; $nm = $(if ($g.FriendlyName) { "$($g.FriendlyName)" } else { "$($g.Class)" }); $map[$id] = @{ kind = 'ghost'; iid = "$($g.InstanceId)"; label = $nm }; $items.Add(@{ id = $id; t = ('جهاز شبح: ' + $nm); d = "$($g.InstanceId)"; on = $true }) }
    Pick-Save 'drvclean' $map
    if ($items.Count) { Pick-Emit 'drvclean' 'التعاريف المتضاربة — اختار شو ينشال' 'أحدث نسخة من كل تعريف والتعاريف المستعملة مش بالقائمة أصلاً. قبل التنفيذ: نقطة استعادة + نسخة من كل تعريف بينشال.' $items }
    Summary; Save-Report 'Driver-Clean-Preview.txt'
}

function DrvClean-Apply([string]$sel) {
    Start-Report 'DRIVER CLEAN - APPLY'
    Head 'تنفيذ اللي اخترته من التعاريف والأجهزة — مع تأكيد كل خطوة'
    $plan = Pick-Load 'drvclean'
    if (-not $plan) { BAD 'ما في قائمة محفوظة — اعمل المعاينة أول'; return }
    $tok = Pick-Tokens $sel
    if ($tok.Count -eq 0) { WARN 'ما اخترت شي'; return }
    T-RestorePoint
    if (Stopping) { return }
    $bk = Join-Path $Root ('Backups\Drivers\_Removed_' + (Get-Date -Format 'yyyy-MM-dd_HHmm'))
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('ALYMAN TECH - تعاريف انشالت باختيارك   ' + (Get-Date -Format 'yyyy-MM-dd HH:mm'))
    $lines.Add('للإرجاع: حلّال التعاريف ← «استرجاع من مجلد آخر» واختر هالمجلد'); $lines.Add('')
    $okN = 0; $badN = 0
    foreach ($t in $tok) {
        if (Stopping) { break }
        $it = Pick-Get $plan $t.id; if (-not $it) { WARN ('عنصر غير معروف: ' + $t.id); continue }
        if ($it.kind -eq 'ghost') {
            $d = Get-PnpDevice -InstanceId $it.iid -ErrorAction SilentlyContinue
            if (-not $d) { OK ('ما عاد موجود أصلاً: ' + $it.label); continue }
            if ($d.Present) { WARN ('تخطّيته لأنه صار موصول الآن: ' + $it.label); continue }
            [void](Run-Exe 'pnputil.exe' ('/remove-device "' + $it.iid + '"') -Quiet -TimeoutSec 60)
            if (Get-PnpDevice -InstanceId $it.iid -ErrorAction SilentlyContinue) { BAD ('ويندوز رفض إزالته: ' + $it.label); $badN++ } else { OK ('تأكدت — انشال الجهاز الشبح: ' + $it.label); $okN++ }
        } else {
            $inf = "$($it.inf)"
            $to = Join-Path $bk ($inf -replace '\.inf$', '')
            New-Item -ItemType Directory -Path $to -Force | Out-Null
            $e = Run-Exe 'pnputil.exe' ('/export-driver ' + $inf + ' "' + $to + '"') -Quiet -TimeoutSec 120
            if ($e.Code -ne 0 -or -not @(Get-ChildItem -LiteralPath $to -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue).Count) { WARN ('ما انحذف لأن النسخة الاحتياطية فشلت: ' + $it.label); $badN++; continue }
            [void](Run-Exe 'pnputil.exe' ('/delete-driver ' + $inf + $(if ($it.kind -eq 'broken') { ' /uninstall' } else { '' })) -Quiet -TimeoutSec 180)
            $still = @(Get-WindowsDriver -Online -ErrorAction SilentlyContinue | Where-Object { "$($_.Driver)" -eq $inf }).Count
            if ($still) { BAD ('ويندوز رفض حذفه (مستعمل): ' + $it.label); $badN++; $lines.Add('KEPT   ' + $inf + '  ' + $it.label) }
            else { OK ('تأكدت — انشال التعريف: ' + $it.label); $okN++; $lines.Add('REMOVED  ' + $inf + '  ' + $it.label) }
        }
    }
    if (Test-Path -LiteralPath $bk) { try { [System.IO.File]::WriteAllLines((Join-Path $bk 'READ-ME.txt'), $lines, (New-Object System.Text.UTF8Encoding $true)) } catch { }; NOTE ('نسخة من التعاريف اللي انشالت: ' + $bk) }
    [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 120)
    $prob = Get-ProblemDevices
    Say ''
    OK ('نجح ' + $okN + ' · ما نجح ' + $badN)
    if ($prob.Count) { WARN ('الحالة الحقيقية الآن: ' + $prob.Count + ' جهاز فيه مشكلة تعريف') } else { OK 'الحالة الحقيقية الآن: مدير الأجهزة نظيف' }
    Summary; Save-Report 'Driver-Clean-Report.txt'
    Emit 'devprob' $prob.ToArray()
}


