
# ------------------------------------------------------------------
#  ALL PHONE MODES - put the official driver for every mode into the
#  Windows driver store ahead of time, so the phone is recognised the
#  moment it enters that mode (it is gone again in seconds in BROM/EDL).
#  Each entry: mode label, the hardware ID the phone shows in that mode.
# ------------------------------------------------------------------
$ModePacks = [ordered]@{
    mtk     = @{ n = 'MediaTek';  m = @(
                 @('Preloader (ميت مود)',      'USB\VID_0E8D&PID_2000'),
                 @('BROM',                     'USB\VID_0E8D&PID_0003'),
                 @('DA (أثناء الفلاش)',         'USB\VID_0E8D&PID_2001'),
                 @('META Mode',                'USB\VID_0E8D&PID_2007'),
                 @('META / ADB مركّب',          'USB\VID_0E8D&PID_2006&MI_02'),
                 @('ELT / Modem log',          'USB\VID_0E8D&PID_200A&MI_02')) }
    qc      = @{ n = 'Qualcomm';  m = @(
                 @('EDL 9008',                 'USB\VID_05C6&PID_9008'),
                 @('Diag 9091',                'USB\VID_05C6&PID_9091'),
                 @('Diag 901D',                'USB\VID_05C6&PID_901D'),
                 @('Sahara 900E (Dump)',       'USB\VID_05C6&PID_900E')) }
    spd     = @{ n = 'Unisoc / SPD'; m = @(
                 @('Download (SPD)',           'USB\VID_1782&PID_4D00'),
                 @('Diag (SPD)',               'USB\VID_1782&PID_4D01')) }
    adb     = @{ n = 'ADB / Fastboot (كل الماركات)'; m = @(
                 @('ADB',                      'USB\VID_18D1&PID_4EE7'),
                 @('Fastboot',                 'USB\VID_18D1&PID_4EE0'),
                 @('Fastboot (Xiaomi وغيرها)',  'USB\VID_18D1&PID_D00D'),
                 @('ADB Sideload / Recovery',  'USB\VID_18D1&PID_D001')) }
    samsung = @{ n = 'Samsung';   m = @(
                 @('Download / Odin',          'USB\VID_04E8&PID_685D'),
                 @('Modem / ADB / MTP',        'USB\VID_04E8&PID_6860')) }
    honor   = @{ n = 'Huawei / Honor'; m = @(
                 @('Honor (كل الأوضاع)',        'USB\VID_339B'),
                 @('Huawei HDB / Fastboot',    'USB\VID_12D1&PID_107E'),
                 @('Huawei Fastboot',          'USB\VID_12D1&PID_1057')) }
}

# fetch the newest signed package for one hardware ID into the driver store
function Web-StoreOne([string]$q, [string]$label) {
    $tag = ($q -replace '[^A-Za-z0-9_&]', '_' -replace '&', '_')
    $root = Join-Path $DrvDir ('_Web\' + $tag)
    $keys = @($q.ToUpper())
    # already fetched before: install from the shop copy, no internet needed
    $hl = Heal-LocalInfs $keys
    $have = @($hl)   # any INF already in the shop's Drivers folder that names this ID (e.g. the one MediaTek package covers 63 modes)
    if ($have.Count) {
        $n = 0; foreach ($inf in $have) { $x = Run-Exe 'pnputil.exe' ('/add-driver "' + $inf + '" /install') -Quiet -TimeoutSec 180; if ($x.Code -in 0, 259, 3010) { $n++ } }
        if ($n) { OK ($label + ' — موجود بالمحل، انضاف للنظام'); return 'ok' }
    }
    $rows = @(); try { $rows = Cat-Search $q } catch { WARN ($label + ' — ما قدرت أوصل لمكتبة مايكروسوفت'); return 'net' }
    if ($rows.Count -eq 0) { Say ('  ' + $label + ' — ما في تعريف بالمكتبة') 'dim'; return 'none' }
    foreach ($r in ($rows | Select-Object -First 3)) {
        if (Stopping) { return 'stop' }
        $links = @(); try { $links = Cat-Links $r.guid } catch { continue }
        foreach ($u in $links) {
            $cab = Join-Path $root (Split-Path ([uri]$u).AbsolutePath -Leaf)
            $dir = Join-Path $root $r.guid.Substring(0, 8)
            try { New-Item -ItemType Directory -Path $root -Force | Out-Null; Prog ($label + ' — تنزيل ' + $r.title); Invoke-WebRequest -Uri $u -OutFile $cab -UseBasicParsing -TimeoutSec 900 -ErrorAction Stop } catch { continue }
            $pk = Cat-Unpack $cab $dir $keys
            try { Remove-Item -LiteralPath $cab -Force -ErrorAction SilentlyContinue } catch { }
            if (-not $pk.signed -or $pk.infs.Count -eq 0) { try { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } catch { }; continue }
            $n = 0
            foreach ($inf in $pk.infs) { $x = Run-Exe 'pnputil.exe' ('/add-driver "' + $inf + '" /install') -Quiet -TimeoutSec 180; if ($x.Code -in 0, 259, 3010) { $n++ } }
            if ($n) { OK ($label + ' — ' + $r.title + '  v' + $r.ver + '  (موقّع)'); return 'ok' }
        }
    }
    WARN ($label + ' — لقيت بالمكتبة بس ولا حزمة نفعت'); return 'fail'
}

function T-DrvModes {
    # arg: all | mtk | qc | spd | adb | samsung | honor
    Start-Report 'PHONE MODE DRIVERS'
    Web-Init
    $quiet = ("$TaskArg" -eq 'auto')
    $fams = if ("$TaskArg" -and "$TaskArg" -notin 'all', 'auto') { @("$TaskArg") } else { @($ModePacks.Keys) }
    Head 'تعاريف كل أوضاع الجوال — من مكتبة مايكروسوفت الرسمية'
    NOTE 'كل تعريف بينحط بالنظام مسبقاً: الجوال بيتعرّف لحظة ما يدخل الوضع، حتى لو ما كان موصول الحين'
    $okN = 0; $miss = New-Object System.Collections.Generic.List[string]
    foreach ($f in $fams) {
        if (-not $ModePacks.Contains($f)) { continue }
        Say ''; Say ('[ ' + $ModePacks[$f].n + ' ]') 'h'
        foreach ($m in $ModePacks[$f].m) {
            if (Stopping) { break }
            $r = Web-StoreOne $m[1] $m[0]
            if ($r -eq 'ok') { $okN++ } elseif ($r -eq 'net') { BAD 'ما في إنترنت أو الموقع محجوب — وقفت'; Summary; Save-Report 'MODE-DRIVERS.txt'; return } else { $miss.Add($ModePacks[$f].n + ' · ' + $m[0]) }
        }
    }
    # brand tools that ship their own drivers
    if ($quiet) { Say ''; OK ('جاهزية كل الأوضاع: ' + $okN + ' تعريف بالنظام'); Summary; Save-Report 'MODE-DRIVERS.txt'; return }
    if ($fams -contains 'adb') { Say ''; [void](WG-Install 'ClockworkMod.UniversalADBDriver' 'Universal ADB Driver (احتياط لكل الماركات)') }
    if ($fams -contains 'samsung') { [void](WG-Install 'Samsung.SmartSwitch' 'Samsung Smart Switch (تعريف سامسونج الكامل)') }
    Say ''
    OK ('انضاف ' + $okN + ' تعريف وضع للنظام')
    if ($miss.Count) { NOTE ('ما لقيت بالمكتبة: ' + ($miss -join ' · ')); NOTE 'هدول بيجوا مع أداة الفلاش نفسها (SP Flash / QFIL / Research / Odin) أو ابعت لـ Claude' }
    Emit 'devprob' (Get-ProblemDevices).ToArray()
    Summary; Save-Report 'MODE-DRIVERS.txt'
}
