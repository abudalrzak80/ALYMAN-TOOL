# ==================================================================
#  v10.7  -  AUTO-HEAL
#  Any device that shows up broken (phone, box, PC part) is repaired in
#  one pass, every step verified against Device Manager:
#    1) the matching repair for its error code (filters, enable, restart)
#    2) a driver from the shop's own Drivers folder - only INF files that
#       name this exact hardware ID
#    3) the official driver from Microsoft Update - only an update whose
#       hardware ID matches this device (nothing else is touched)
#    4) still nothing: the hardware IDs go to Logs\Driver-Needed.json with
#       a Microsoft Catalog link, so the right driver can be found and
#       dropped into the Drivers folder - the next connect installs it.
# ==================================================================
$HealNeedFile = Join-Path $LogDir 'Driver-Needed.json'

function Heal-Ids($dev) {
    $ids = New-Object System.Collections.Generic.List[string]
    foreach ($x in @($dev.HardwareID) + @($dev.CompatibleID)) { if ($x -and -not $ids.Contains("$x")) { $ids.Add("$x") } }
    if ($ids.Count -eq 0 -and "$($dev.DeviceID)" -match '^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})') { $ids.Add($matches[1]) }
    return , $ids
}
# short forms worth matching inside an INF: USB\VID_xxxx&PID_yyyy (with and without &MI_zz)
function Heal-Keys($ids) {
    $k = New-Object System.Collections.Generic.List[string]
    foreach ($i in $ids) {
        $u = "$i".ToUpper()
        if ($u -match '^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(&MI_[0-9A-F]{2})?)') { if (-not $k.Contains($matches[1])) { $k.Add($matches[1]) } }
        elseif ($u -match '^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})') { if (-not $k.Contains($matches[1])) { $k.Add($matches[1]) } }
        elseif ($u -notmatch '^USB\\(CLASS|COMPOSITE)' -and $u.Length -gt 8) { if (-not $k.Contains($u)) { $k.Add($u) } }
    }
    return , $k
}
function Heal-LocalInfs($keys) {
    $hit = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $DrvDir) -or $keys.Count -eq 0) { return , $hit }
    foreach ($f in @(Get-ChildItem -LiteralPath $DrvDir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)) {
        $t = ''; try { $t = (Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop).ToUpper() } catch { continue }
        foreach ($k in $keys) { if ($t.Contains($k)) { $hit.Add($f.FullName); break } }
    }
    return , $hit
}
function Heal-State([string]$id) {
    $d = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
    if (-not $d) { return 'gone' }
    if ([int]$d.ConfigManagerErrorCode -eq 0) { return 'ok' }
    return ('code ' + [int]$d.ConfigManagerErrorCode)
}
function Heal-WU($ids) {
    # official drivers from Microsoft Update, only the ones built for this exact device
    $dsPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching'
    $old = (Get-ItemProperty -Path $dsPath -Name SearchOrderConfig -ErrorAction SilentlyContinue).SearchOrderConfig
    Set-ItemProperty -Path $dsPath -Name SearchOrderConfig -Value 1 -Force -ErrorAction SilentlyContinue
    $got = 0
    try {
        $up = @($ids | ForEach-Object { "$_".ToUpper() })
        $ses = New-Object -ComObject Microsoft.Update.Session
        $res = $ses.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'")
        $want = New-Object -ComObject Microsoft.Update.UpdateColl
        for ($i = 0; $i -lt $res.Updates.Count; $i++) {
            $u = $res.Updates.Item($i); $h = "$($u.DriverHardwareID)".ToUpper()
            if ($h -and ($up -contains $h)) { Say ('  تعريف رسمي من مايكروسوفت: ' + $u.Title) 'ok'; [void]$want.Add($u) }
        }
        if ($want.Count) {
            Prog 'تنزيل التعريف الرسمي…'; $dl = $ses.CreateUpdateDownloader(); $dl.Updates = $want; [void]$dl.Download()
            Prog 'تثبيت…'; $in = $ses.CreateUpdateInstaller(); $in.Updates = $want; $r = $in.Install()
            if ($r.ResultCode -eq 2) { $got = $want.Count } else { WARN ('مايكروسوفت أبديت رجّع النتيجة ' + $r.ResultCode) }
        }
    } catch { NOTE ('ما قدرت أسأل مايكروسوفت أبديت: ' + $_.Exception.Message) }
    finally { $v = if ($null -ne $old) { $old } else { 0 }; Set-ItemProperty -Path $dsPath -Name SearchOrderConfig -Value $v -Force -ErrorAction SilentlyContinue; Prog '' }
    return $got
}
function Heal-Need($dev, $ids, [string]$state) {
    $list = New-Object System.Collections.Generic.List[object]
    try { if (Test-Path -LiteralPath $HealNeedFile) { foreach ($x in @((Get-Content -LiteralPath $HealNeedFile -Raw -Encoding UTF8 | ConvertFrom-Json))) { if ("$($x.id)" -ne "$($dev.DeviceID)") { $list.Add($x) } } } } catch { }
    $hw = "$(@($ids)[0])"
    $list.Add([pscustomobject]@{ id = "$($dev.DeviceID)"; name = "$($dev.Name)"; mode = "$(Phone-Mode "$($dev.DeviceID)")"; hw = @($ids); state = $state; at = (Get-Date).ToString('s')
                                  catalog = ('https://www.catalog.update.microsoft.com/Search.aspx?q=' + [uri]::EscapeDataString(($hw -replace '&REV_[0-9A-F]+', ''))) })
    try { [System.IO.File]::WriteAllText($HealNeedFile, (ConvertTo-Json @($list.ToArray()) -Depth 5), (New-Object System.Text.UTF8Encoding $false)) } catch { }
}
function Heal-Solved([string]$id) {
    try {
        if (-not (Test-Path -LiteralPath $HealNeedFile)) { return }
        $keep = @(@((Get-Content -LiteralPath $HealNeedFile -Raw -Encoding UTF8 | ConvertFrom-Json)) | Where-Object { "$($_.id)" -ne $id })
        [System.IO.File]::WriteAllText($HealNeedFile, (ConvertTo-Json @($keep) -Depth 5), (New-Object System.Text.UTF8Encoding $false))
    } catch { }
}

function T-DevHeal {
    # arg: InstanceId of one device, or empty = every broken device now
    Start-Report 'AUTO HEAL'
    $targets = New-Object System.Collections.Generic.List[string]
    if ("$TaskArg") { $targets.Add("$TaskArg") } else { foreach ($r in (Get-ProblemDevices)) { $targets.Add("$($r.id)") } }
    Head 'الإصلاح التلقائي — كل خطوة بتتأكد من مدير الأجهزة'
    if ($targets.Count -eq 0) { OK 'مدير الأجهزة نظيف — ما في شي يحتاج إصلاح'; Summary; Save-Report 'AUTO-HEAL.txt'; return }
    foreach ($id in $targets) {
        if (Stopping) { break }
        $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
        if (-not $dev) { NOTE ('انفصل قبل الإصلاح: ' + $id); continue }
        $code = [int]$dev.ConfigManagerErrorCode
        if ($code -eq 0) { OK ('شغّال أصلاً: ' + $dev.Name); Heal-Solved $id; continue }
        $mode = Phone-Mode $id
        Say ''; Say ('■ ' + $(if ($dev.Name) { $dev.Name } else { 'جهاز غير معروف' }) + $(if ($mode) { '   [' + $mode + ']' } else { '' }) + '   Code ' + $code) 'h'
        $ids = Heal-Ids $dev; $keys = Heal-Keys $ids
        Say ('  المعرّف: ' + "$(@($ids)[0])") 'dim'
        $fixed = $false

        # 1) the repair that matches the error code (not "install a driver" - that is steps 2 and 3)
        $kind = $(if ($DevCodes[$code]) { $DevCodes[$code][1] } else { 'reinstall' })
        # codes that are NOT a missing driver: no driver hunting, no "not found" record - say what it really is
        if ($kind -in 'none', 'reboot', 'bios') {
            if ($code -eq 47) {   # held for safe removal: a restart of the device usually brings it back
                [void](Run-Exe 'pnputil.exe' ('/restart-device "' + $id + '"') -Quiet -TimeoutSec 60); Start-Sleep -Seconds 3
                if ((Heal-State $id) -eq 'ok') { OK '  رجع شغّال (كان مجهَّز للإزالة الآمنة)'; Heal-Solved $id; continue }
            }
            WARN ('  مش مشكلة تعريف: ' + $(if ($DevCodes[$code]) { $DevCodes[$code][0] } else { 'Code ' + $code }))
            NOTE $(switch ($kind) { 'reboot' { '  الحل: إعادة تشغيل الكمبيوتر' } 'bios' { '  الحل: من إعدادات BIOS' } default { '  الحل: افصله وأعد توصيله' } })
            Heal-Solved $id; $script:Todo++; continue
        }
        if ($kind -in 'enable', 'restart', 'filters', 'reinstall') {
            Prog 'الخطوة 1: إصلاح حسب نوع العطل…'
            switch ($kind) {
                'enable'  { [void](Run-Exe 'pnputil.exe' ('/enable-device "' + $id + '"') -Quiet -TimeoutSec 60) }
                'restart' { [void](Run-Exe 'pnputil.exe' ('/restart-device "' + $id + '"') -Quiet -TimeoutSec 60) }
                'filters' { foreach ($x in (Repair-ClassFilters "$($dev.ClassGuid)")) { OK ('  فلتر يتيم انشال: ' + $x) } }
                default   { [void](Run-Exe 'pnputil.exe' ('/remove-device "' + $id + '"') -Quiet -TimeoutSec 60) }
            }
            [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
            $s = Heal-State $id
            if ($s -eq 'ok') { OK '  الخطوة 1 حلّتها'; $fixed = $true }
        }
        # 1b) a known interface type (MTP / ADB / COM) on a vendor ID: bind the trusted Windows driver to it
        if (-not $fixed) {
            $bk = Bind-Guess $dev
            if ($bk) { Say ('  الخطوة 2: ربط تعريف موثوق (' + $bk + ')…') 'dim'; if (Bind-One $id $bk) { $fixed = $true } }
        }
        if (-not $fixed -and (Heal-State $id) -eq 'gone') { NOTE '  الجوال انفصل (أو بدّل وضعه) أثناء الإصلاح — التوصيلة الجاية بتتعرّف'; $fixed = $true; $gone = $true }
        # 2) the shop's own Drivers folder - only INF files that name this device
        if (-not $fixed) {
            Prog 'الخطوة 2: تعريف من مجلد Drivers…'
            $infs = Heal-LocalInfs $keys
            if ($infs.Count) {
                foreach ($f in $infs) {
                    $r = Run-Exe 'pnputil.exe' ('/add-driver "' + $f + '" /install') -Quiet -TimeoutSec 180
                    if ($r.Code -in 0, 259, 3010) { OK ('  انضاف للنظام: ' + (Split-Path $f -Leaf)) } else { WARN ('  ويندوز رفض: ' + (Split-Path $f -Leaf) + ' (رمز ' + $r.Code + ')' + $(if ($r.Code -eq -536870353 -or (($r.Lines -join ' ') -match 'signature|توقيع')) { ' — غير موقّع' } else { '' })) }
                }
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
                $s = Heal-State $id
                if ($s -eq 'ok') { OK '  الخطوة 2 حلّتها'; $fixed = $true } elseif ($s -eq 'gone') { NOTE '  الجهاز انفصل — التعريف صار بالنظام، بيشتغل عالتوصيلة الجاية'; $fixed = $true }
            } else { Say '  ما في تعريف لهالجهاز بمجلد Drivers' 'dim' }
        }
        if (-not $fixed -and (Heal-State $id) -eq 'gone') { NOTE '  الجوال انفصل (أو بدّل وضعه) أثناء الإصلاح — التوصيلة الجاية بتتعرّف'; $fixed = $true; $gone = $true }
        # 3) Microsoft Update - the official driver for this exact hardware ID
        if (-not $fixed) {
            Prog 'الخطوة 3: التعريف الرسمي من مايكروسوفت…'
            $n = Heal-WU $ids
            if ($n -gt 0) {
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
                $s = Heal-State $id
                if ($s -in 'ok', 'gone') { OK '  الخطوة 3 حلّتها — تعريف رسمي'; $fixed = $true }
            } else { Say '  ويندوز أبديت ما عنده تعريف لهالمعرّف' 'dim' }
        }
        if (-not $fixed -and (Heal-State $id) -eq 'gone') { NOTE '  الجوال انفصل (أو بدّل وضعه) أثناء الإصلاح — التوصيلة الجاية بتتعرّف'; $fixed = $true; $gone = $true }
        # 3b) the Microsoft Update Catalog on the internet - many more drivers than Windows Update offers this PC
        if (-not $fixed) {
            Say '  الخطوة 4: مكتبة تعاريف مايكروسوفت على الإنترنت…' 'dim'
            $w = Web-FixDevice $dev $ids $keys
            if ($w -in 'ok', 'gone') { OK '  الإنترنت حلّها — تعريف رسمي موقّع'; $fixed = $true }
        }
        # 4) phones: the brand driver the tool knows how to install
        if (-not $fixed) {
            $fam = Mode-Family "$mode"
            if ($fam -in 'samsung', 'adb', 'huawei', 'apple') { Prog 'الخطوة 4: تعريف الشركة…'; $script:TaskArg = $fam; T-DriverFix; $script:TaskArg = $id; Start-Sleep -Seconds 3; if ((Heal-State $id) -in 'ok', 'gone') { $fixed = $true; OK '  تعريف الشركة حلّها' } }
        }
        $final = Heal-State $id
        if ($gone) { $gone = $false; continue }
        if ($fixed -or $final -eq 'ok') { OK ('✔ انحلّت: ' + $dev.Name); Heal-Solved $id }
        else {
            Heal-Need $dev $ids $final
            BAD ('ما لقيت تعريف لـ ' + $dev.Name + ' — لا بالمجلد ولا بويندوز أبديت ولا بمكتبة مايكروسوفت')
            NOTE ('انحفظ معرّفه بـ Logs\Driver-Needed.json — ابعت لـ Claude «دوّر على التعريف» أو حط التعريف بمجلد Drivers، والتوصيلة الجاية بتنحل لحالها')
            $script:Todo++
        }
    }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
    Summary; Save-Report 'AUTO-HEAL.txt'
}



