# ==================================================================
#  v10.8  -  DRIVER FROM THE INTERNET (one button, any device)
#  Source: the Microsoft Update Catalog - the official driver library
#  where MediaTek, Qualcomm, Unisoc, Samsung, FTDI, Intel, AMD ... publish
#  signed drivers. Search by the device's own hardware ID, newest first.
#  Safety, every package:
#    - download only from Microsoft's download hosts
#    - keep only INF files that name THIS device's hardware ID
#    - the package catalog (.cat) must carry a valid digital signature
#    - install with pnputil, then confirm in Device Manager
#  Everything fetched stays in Drivers\_Web\... so the next time it works
#  offline (auto-heal step 2 finds it there).
# ==================================================================
$CatBase = 'https://www.catalog.update.microsoft.com/'
$CatHostsOk = 'download.windowsupdate.com$|download.microsoft.com$|delivery.mp.microsoft.com$'

function Web-Init { try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { } }
function Web-Get([string]$url, [string]$body = '') {
    $p = @{ Uri = $url; UseBasicParsing = $true; TimeoutSec = 60; UserAgent = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) ALYMAN'; ErrorAction = 'Stop' }
    if ($body) { $p.Method = 'Post'; $p.Body = $body; $p.ContentType = 'application/x-www-form-urlencoded' }
    return (Invoke-WebRequest @p).Content
}
# search results -> rows (guid, title, products, class, date, version, size)
function Cat-Parse([string]$html) {
    $rows = New-Object System.Collections.Generic.List[object]
    $seen = @{}
    foreach ($m in [regex]::Matches($html, 'id=[''"]([0-9a-fA-F\-]{36})_R\d+[''"]')) {
        $g = $m.Groups[1].Value; if ($seen[$g]) { continue }; $seen[$g] = 1
        $q = [regex]::Escape($g)
        $cell = { param($rx) $x = [regex]::Match($html, $rx, 'Singleline'); if ($x.Success) { ([System.Net.WebUtility]::HtmlDecode($x.Groups[1].Value) -replace '\s+', ' ').Trim() } else { '' } }
        $title = & $cell ('id=[''"]' + $q + '_link[''"][^>]*>(.*?)</a>')
        if (-not $title) { $title = & $cell ('goToDetails\("' + $q + '"\)[^>]*>(.*?)</a>') }
        if (-not $title) { $title = & $cell ('id="' + $q + '_C1_R\d+"[^>]*>(.*?)</td>') -replace '<[^>]+>', '' }
        $prod  = & $cell ('id="' + $q + '_C2_R\d+"[^>]*>(.*?)</td>')
        $cls   = & $cell ('id="' + $q + '_C3_R\d+"[^>]*>(.*?)</td>')
        $date  = & $cell ('id="' + $q + '_C4_R\d+"[^>]*>(.*?)</td>')
        $ver   = & $cell ('id="' + $q + '_C5_R\d+"[^>]*>(.*?)</td>')
        $size  = & $cell ('id="' + $q + '_size"[^>]*>(.*?)</span>')
        $d = [datetime]::MinValue; [void][datetime]::TryParse($date, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$d)
        $rows.Add([pscustomobject]@{ guid = $g; title = $title; prod = $prod; cls = $cls; date = $d; ver = $ver; size = $size })
    }
    return , $rows
}
function Cat-Search([string]$q) {
    $html = Web-Get ($CatBase + 'Search.aspx?q=' + [uri]::EscapeDataString($q))
    try { [System.IO.File]::WriteAllText((Join-Path $LogDir 'Catalog-Last.html'), "<!-- $q -->`n" + $html, (New-Object System.Text.UTF8Encoding $false)) } catch { }
    $rows = Cat-Parse $html
    # drivers for Windows 10/11 x64 first, newest first
    $ok = @($rows | Where-Object { $_.cls -match 'Driver' -and $_.prod -match 'Windows 1[01]|Windows 10 and later|Windows 11' -and $_.title -notmatch '(?i)\bARM64\b|\bx86\b' })
    if ($ok.Count -eq 0) { $ok = @($rows | Where-Object { $_.cls -match 'Driver' }) }
    # the chip/brand maker's own package first (e.g. Qualcomm for 05C6, not a modem OEM that re-uses the ID), then newest
    $vend = @{ '0E8D' = 'MediaTek'; '05C6' = 'Qualcomm'; '1782' = 'Unisoc|Spreadtrum|SPRD'; '04E8' = 'Samsung'; '18D1' = 'Google'; '0403' = 'FTDI|Future Technology'; '12D1' = 'Huawei'; '339B' = 'Honor'; '2717' = 'Xiaomi'; '22D9' = 'OPPO|OPLUS|realme'; '1A86' = 'WCH|QinHeng'; '067B' = 'Prolific'; '10C4' = 'Silicon Lab' }
    $vx = ''; if ($q -match 'VID_([0-9A-Fa-f]{4})') { $vx = "$($vend[$matches[1].ToUpper()])" }
    return , @($ok | Sort-Object @{ Expression = { if ($vx -and $_.title -match $vx) { 0 } else { 1 } } }, @{ Expression = { $_.date }; Descending = $true })
}
function Cat-Links([string]$guid) {
    $j = '[{"size":0,"languages":"","uidInfo":"' + $guid + '","updateID":"' + $guid + '"}]'
    $body = 'updateIDs=' + [uri]::EscapeDataString($j) + '&updateIDsBlockedForImport=&wsusApiPresent=&contentImport=&sku=&serverName=&ssl=&portNumber=&version='
    $html = Web-Get ($CatBase + 'DownloadDialog.aspx') $body
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($m in [regex]::Matches($html, "files\[\d+\]\.url\s*=\s*'([^']+)'")) {
        $u = $m.Groups[1].Value
        try { $h = ([uri]$u).Host.ToLower() } catch { continue }
        if ($h -match $CatHostsOk -and $u -match '(?i)\.cab$') { $out.Add($u) }
    }
    return , $out
}
# expand a .cab, keep it only if an INF names this device and its catalog is signed
function Cat-Unpack([string]$cab, [string]$dir, $keys) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    [void](Run-Exe 'expand.exe' ('-F:* "' + $cab + '" "' + $dir + '"') -Quiet -TimeoutSec 300)
    $infs = New-Object System.Collections.Generic.List[string]
    foreach ($f in @(Get-ChildItem -LiteralPath $dir -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue)) {
        $t = ''; try { $t = (Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop).ToUpper() } catch { continue }
        foreach ($k in $keys) { if ($t.Contains($k)) { $infs.Add($f.FullName); break } }
    }
    $sigOk = $false
    foreach ($c in @(Get-ChildItem -LiteralPath $dir -Filter *.cat -Recurse -File -ErrorAction SilentlyContinue)) {
        try { if ((Get-AuthenticodeSignature -LiteralPath $c.FullName).Status -eq 'Valid') { $sigOk = $true } } catch { }
    }
    return @{ infs = $infs; signed = $sigOk }
}
# the search terms for one device, most exact first
function Web-Queries($ids) {
    $q = New-Object System.Collections.Generic.List[string]
    foreach ($i in $ids) {
        $u = "$i".ToUpper() -replace '&REV_[0-9A-F]+', ''
        if ($u -match '^USB\\(CLASS|COMPAT_|COMPOSITE)' -or $u -match '^(USB|PCI|HID|ACPI)\\?$') { continue }
        if (-not $q.Contains($u)) { $q.Add($u) }
        if ($u -match '^(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4})&MI_') { if (-not $q.Contains($matches[1])) { $q.Add($matches[1]) } }
        if ($u -match '^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})') { if (-not $q.Contains($matches[1])) { $q.Add($matches[1]) } }
    }
    return , @($q | Select-Object -First 4)
}

# one device: catalog search -> download -> verify -> install -> confirm. Returns 'ok' | 'gone' | 'none' | 'fail'
function Web-FixDevice($dev, $ids, $keys) {
    Web-Init
    if (-not $script:WebMiss) { $script:WebMiss = @{} }
    $fam = "$(@($keys)[0])" -replace '&MI_[0-9A-F]{2}$', ''
    if ($script:WebMiss.ContainsKey($fam) -and ((Get-Date) - $script:WebMiss[$fam]).TotalMinutes -lt 10) { Say '  نفس الجهاز انبحث عنه قبل شوي — ما في تعريف بالمكتبة' 'dim'; return 'none' }
    $id = "$($dev.DeviceID)"
    $tag = ("$(@($keys)[0])" -replace '[^A-Za-z0-9_&]', '_' -replace '&', '_')
    $root = Join-Path $DrvDir ('_Web\' + $tag)
    $tried = 0; $found = 0
    foreach ($q in (Web-Queries $ids)) {
        if (Stopping) { return 'fail' }
        Prog ('البحث بمكتبة تعاريف مايكروسوفت: ' + $q)
        $rows = @()
        try { $rows = Cat-Search $q } catch { WARN ('  ما قدرت أوصل لمكتبة مايكروسوفت: ' + $_.Exception.Message); return 'fail' }
        if ($rows.Count -eq 0) { Say ('  ما في نتائج لـ ' + $q) 'dim'; continue }
        $found += $rows.Count
        Say ('  ' + $rows.Count + ' تعريف بالمكتبة لـ ' + $q) 'ok'
        foreach ($r in ($rows | Select-Object -First 3)) {
            if (Stopping) { return 'fail' }
            $tried++
            Say ('  ↓ ' + $r.title + '   v' + $r.ver + '   ' + $(if ($r.date -gt [datetime]::MinValue) { $r.date.ToString('yyyy-MM-dd') } else { '' }) + '   ' + $r.size) 'h'
            $links = @(); try { $links = Cat-Links $r.guid } catch { WARN ('    تعذّر جلب رابط التنزيل: ' + $_.Exception.Message); continue }
            if ($links.Count -eq 0) { Say '    ما في رابط تنزيل رسمي' 'dim'; continue }
            $dir = Join-Path $root $r.guid.Substring(0, 8)
            $installed = 0
            foreach ($u in $links) {
                $cab = Join-Path $root (Split-Path ([uri]$u).AbsolutePath -Leaf)
                try {
                    New-Item -ItemType Directory -Path $root -Force | Out-Null
                    Prog ('تنزيل ' + (Split-Path $cab -Leaf))
                    Invoke-WebRequest -Uri $u -OutFile $cab -UseBasicParsing -TimeoutSec 900 -ErrorAction Stop
                } catch { WARN ('    فشل التنزيل: ' + $_.Exception.Message); continue }
                $pk = Cat-Unpack $cab $dir $keys
                try { Remove-Item -LiteralPath $cab -Force -ErrorAction SilentlyContinue } catch { }
                if (-not $pk.signed) { WARN '    الحزمة بدون توقيع صالح — انرفضت'; try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } catch { }; continue }
                if ($pk.infs.Count -eq 0) { Say '    الحزمة ما فيها ملف بيسمّي جهازك — تجاوزتها' 'dim'; try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } catch { }; continue }
                foreach ($inf in $pk.infs) {
                    $x = Run-Exe 'pnputil.exe' ('/add-driver "' + $inf + '" /install') -Quiet -TimeoutSec 180
                    if ($x.Code -in 0, 259, 3010) { $installed++; OK ('    ✔ موقّع ومثبّت: ' + (Split-Path $inf -Leaf)) } else { WARN ('    ويندوز رفض ' + (Split-Path $inf -Leaf) + ' (رمز ' + $x.Code + ')') }
                }
            }
            if ($installed) {
                [void](Run-Exe 'pnputil.exe' '/scan-devices' -Quiet -TimeoutSec 90); Start-Sleep -Seconds 3
                $s = Heal-State $id
                if ($s -eq 'ok') { return 'ok' }
                if ($s -eq 'gone') { return 'gone' }
                NOTE ('    التعريف انثبّت بس الجهاز لسا ' + $s + ' — بجرّب اللي بعده')
            }
        }
    }
    Prog ''
    if ($found -eq 0) { $script:WebMiss[$fam] = Get-Date; return 'none' } else { return 'fail' }
}

function T-DrvWeb {
    # arg: '' = every broken device now | an InstanceId | "hw:<hardware id>" (search + save only)
    Start-Report 'DRIVER FROM INTERNET'
    Head 'جلب التعريف من الإنترنت — مكتبة تعاريف مايكروسوفت الرسمية'
    $a = "$TaskArg"
    if ($a -like 'hw:*') {
        Web-Init
        $q = $a.Substring(3).Trim().ToUpper()
        try { $rows = Cat-Search $q } catch { BAD ('ما قدرت أوصل لمكتبة مايكروسوفت: ' + $_.Exception.Message); Summary; Save-Report 'DRIVER-WEB.txt'; return }
        if ($rows.Count -eq 0) { WARN ('ما في تعريف بالمكتبة لـ ' + $q) } else { foreach ($r in ($rows | Select-Object -First 10)) { Say ('   ' + $r.title + '   v' + $r.ver + '   ' + $(if ($r.date -gt [datetime]::MinValue) { $r.date.ToString('yyyy-MM-dd') } else { '' }) + '   ' + $r.size) } }
        Emit 'url' ($CatBase + 'Search.aspx?q=' + [uri]::EscapeDataString($q))
        Summary; Save-Report 'DRIVER-WEB.txt'; return
    }
    $targets = New-Object System.Collections.Generic.List[string]
    if ($a) { $targets.Add($a) } else { foreach ($r in (Get-ProblemDevices)) { $targets.Add("$($r.id)") } }
    if ($targets.Count -eq 0) { OK 'مدير الأجهزة نظيف — ما في جهاز ناقصه تعريف'; Summary; Save-Report 'DRIVER-WEB.txt'; return }
    $done = @{}
    foreach ($id in $targets) {
        if (Stopping) { break }
        $dev = Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -eq $id } | Select-Object -First 1
        if (-not $dev) { NOTE ('انفصل: ' + $id); continue }
        if ([int]$dev.ConfigManagerErrorCode -eq 0) { OK ('شغّال أصلاً: ' + $dev.Name); continue }
        $cc = [int]$dev.ConfigManagerErrorCode
        if ($DevCodes[$cc] -and $DevCodes[$cc][1] -in 'none', 'reboot', 'bios') { WARN ($dev.Name + ' — Code ' + $cc + ': ' + $DevCodes[$cc][0] + ' — مش ناقصه تعريف'); Heal-Solved "$($dev.DeviceID)"; continue }
        $ids = Heal-Ids $dev; $keys = Heal-Keys $ids
        $fam = "$(@($keys)[0])" -replace '&MI_[0-9A-F]{2}$', ''
        Say ''; Say ('■ ' + $(if ($dev.Name) { $dev.Name } else { 'جهاز غير معروف' }) + '   Code ' + [int]$dev.ConfigManagerErrorCode) 'h'
        Say ('  ' + "$(@($ids)[0])") 'dim'
        if ($done.ContainsKey($fam) -and $done[$fam] -in 'none') { Say '  نفس الجهاز (واجهة تانية) — النتيجة فوق' 'dim'; Heal-Need $dev $ids 'no web driver'; $script:Todo++; continue }
        $res = Web-FixDevice $dev $ids $keys
        $done[$fam] = $res
        switch ($res) {
            'ok'   { OK ('✔ انحلّت من الإنترنت: ' + $dev.Name); Heal-Solved $id }
            'gone' { OK ('✔ التعريف انثبّت والجهاز انفصل — بيشتغل عالتوصيلة الجاية'); Heal-Solved $id }
            'none' { BAD 'مكتبة مايكروسوفت ما فيها تعريف لهالمعرّف'; Heal-Need $dev $ids 'no web driver'; NOTE 'انحفظ بـ Driver-Needed.json — ابعت لـ Claude «دوّر على التعريف»'; $script:Todo++ }
            default { BAD 'لقيت تعاريف بس ولا وحدة ركبت على الجهاز'; Heal-Need $dev $ids 'web driver did not bind'; $script:Todo++ }
        }
    }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
    Summary; Save-Report 'DRIVER-WEB.txt'
}
