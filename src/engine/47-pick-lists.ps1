# ==================================================================
#  v10.6  -  REAL STATE + YOU CHOOSE
#  1. Nothing is deleted or removed without a list the technician ticks first.
#     scan  -> prints the real state, saves the plan, opens a pick list in the window
#     apply|id,id:opt,...  -> does ONLY the ticked items
#  2. Every result is verified after the action (re-read from Windows), and the log
#     says what really happened — never "done" when Windows refused.
# ==================================================================
function Pick-File([string]$k) { Join-Path $LogDir ('Pick-' + $k + '.json') }
function Pick-Save([string]$k, $map) {
    $o = @{ made = (Get-Date).ToString('s'); items = $map }
    try { [System.IO.File]::WriteAllText((Pick-File $k), ($o | ConvertTo-Json -Depth 6), (New-Object System.Text.UTF8Encoding $false)) } catch { }
}
function Pick-Load([string]$k) {
    $f = Pick-File $k
    if (-not (Test-Path -LiteralPath $f)) { return $null }
    try { return ([System.IO.File]::ReadAllText($f) | ConvertFrom-Json) } catch { return $null }
}
function Pick-Get($plan, [string]$id) { try { return $plan.items.$id } catch { return $null } }
function Pick-Tokens([string]$s) {
    $out = New-Object System.Collections.Generic.List[object]
    foreach ($t in ("$s" -split ',')) { $t = $t.Trim(); if (-not $t) { continue }; $p = $t.Split(':'); $out.Add(@{ id = $p[0]; opt = $(if ($p.Count -gt 1) { $p[1] } else { '' }) }) }
    return , $out
}
function Pick-Emit([string]$k, [string]$title, [string]$note, $items) {
    $arr = New-Object System.Collections.Generic.List[object]; foreach ($x in $items) { $arr.Add($x) }
    Emit 'pick' @{ k = $k; title = $title; note = $note; items = $arr.ToArray() }
    Say ''
    NOTE 'انفتحت قائمة بالنافذة — علّم اللي بدك ياه واضغط «تنفيذ المحدد». ما بينحذف شي بدون اختيارك.'
}

# Defender resources look like  file:_D:\x\y.exe   or  containerfile:_D:\a.rar->inner\b.exe
function Mp-FileOf($res) {
    $r = "$res"
    if ($r -notmatch '^(file|containerfile):_(.+)$') { return '' }
    $p = $matches[2]; $i = $p.IndexOf('->'); if ($i -gt 0) { $p = $p.Substring(0, $i) }
    return $p.Trim()
}
function Get-ThreatRows {
    $rows = New-Object System.Collections.Generic.List[object]
    $names = @{}; foreach ($t in @(Get-MpThreat -ErrorAction SilentlyContinue)) { $names["$($t.ThreatID)"] = "$($t.ThreatName)" }
    foreach ($d in @(Get-MpThreatDetection -ErrorAction SilentlyContinue)) {
        $sid = [int]$d.ThreatStatusID
        $nm = $(if ($names["$($d.ThreatID)"]) { $names["$($d.ThreatID)"] } else { 'ThreatID ' + $d.ThreatID })
        foreach ($r in @($d.Resources)) {
            $f = Mp-FileOf $r; if (-not $f) { continue }
            $rows.Add(@{ name = $nm; file = $f; sid = $sid; exists = (Test-Path -LiteralPath $f); unres = ($sid -in 1, 102, 103, 105, 107)
                         archive = ("$r" -match '->' -or $f -match '(?i)\.(rar|zip|7z|cab|iso)$') })
        }
    }
    return , $rows
}

function T-Threats {
    $a = "$TaskArg"
    if ($a -like 'apply|*') { Threats-Apply $a.Substring(6); return }
    Start-Report 'THREATS'
    Head 'التهديدات — الحالة الحقيقية الآن'
    Prog 'قراءة سجل Defender والتأكد من كل ملف على القرص…'
    $rows = Get-ThreatRows
    Prog ''
    $real = @($rows | Where-Object { $_.exists -and $_.unres } | Group-Object { $_.file.ToLower() } | ForEach-Object { $_.Group[0] })
    $hist = @($rows | Where-Object { -not $_.exists } | Group-Object { $_.file.ToLower() } | ForEach-Object { $_.Group[0] })
    $done = @($rows | Where-Object { -not $_.unres }).Count
    Say ''; Say 'ملفات مصابة موجودة فعلاً على الجهاز:' 'h'
    if ($real.Count -eq 0) { OK 'ولا ملف — ما في أي ملف مصاب موجود على القرص الآن' }
    foreach ($x in $real) { BAD ($x.name + '   ' + $x.file) }
    Say ''; Say 'سجل قديم (الملف ما عاد موجود — مو تهديد):' 'h'
    if ($hist.Count -eq 0) { OK 'ما في' } else { NOTE ($hist.Count.ToString() + ' سجل'); foreach ($x in ($hist | Select-Object -First 15)) { Say ('   ' + $x.name + '   ' + $x.file) 'dim' }; if ($hist.Count -gt 15) { Say ('   … و ' + ($hist.Count - 15) + ' غيرهم') 'dim' } }
    if ($done) { Say ''; OK ('Defender عالج سابقاً ' + $done + ' كشف (محجور/منظّف)') }

    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $i = 0
    foreach ($x in $real) {
        $i++; $id = 't' + $i; $map[$id] = @{ file = $x.file; name = $x.name }
        $items.Add(@{ id = $id; t = $x.name; d = $x.file; on = $true; def = $(if ($x.archive) { 'bin' } else { 'mp' })
                      opts = @(@{ v = 'mp'; label = 'معالجة Defender (حجر)' }, @{ v = 'bin'; label = 'سلة المحذوفات' }, @{ v = 'del'; label = 'حذف نهائي' }) })
    }
    if ($hist.Count) { $map['h'] = @{ n = $hist.Count }; $items.Add(@{ id = 'h'; t = ('مسح سجل الحماية القديم (' + $hist.Count + ' سجل لملفات محذوفة)'); d = 'بيمسح سجل Defender — الملفات المصابة الموجودة (إن وُجدت) بتنكشف من جديد بأي فحص'; on = ($real.Count -eq 0) }) }
    Pick-Save 'threats' $map
    if ($items.Count) { Pick-Emit 'threats' 'التهديدات — اختار شو بدك تعالج' 'الموجود فعلاً على القرص بس، مع خيار طريقة المعالجة لكل ملف.' $items }
    Summary; Save-Report 'Threats.txt'
    Emit 'av' (Get-AvState)
}

function Threats-Apply([string]$sel) {
    Start-Report 'THREATS - APPLY'
    Head 'تنفيذ اللي اخترته — مع تأكيد النتيجة'
    $plan = Pick-Load 'threats'
    if (-not $plan) { BAD 'ما في قائمة محفوظة — اعمل «التهديدات» أول'; return }
    $mp = Get-MpCmd
    try { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction Stop } catch { }
    foreach ($t in (Pick-Tokens $sel)) {
        if (Stopping) { break }
        $it = Pick-Get $plan $t.id; if (-not $it) { WARN ('عنصر غير معروف: ' + $t.id); continue }
        if ($t.id -eq 'h') { Mp-HistoryClear; continue }
        $f = "$($it.file)"
        if (-not (Test-Path -LiteralPath $f)) { OK ('ما عاد موجود أصلاً: ' + $f); continue }
        switch ($t.opt) {
            'bin' { try { [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($f, 'OnlyErrorDialogs', 'SendToRecycleBin') } catch { WARN ('تعذّر: ' + $_.Exception.Message) } }
            'del' { try { Remove-Item -LiteralPath $f -Force -ErrorAction Stop } catch { WARN ('تعذّر: ' + $_.Exception.Message) } }
            default {
                if ($mp) { Prog ('Defender يعالج ' + (Split-Path $f -Leaf)); [void](Run-Exe $mp ('-Scan -ScanType 3 -File "' + $f + '"') -Quiet -TimeoutSec 900); Prog '' }
            }
        }
        if (Test-Path -LiteralPath $f) { BAD ('لسا موجود: ' + $f + $(if ($t.opt -in '', 'mp') { $(if ("$f" -match '(?i)\.(rar|zip|7z|cab|iso)$') { '   ← Defender ما بيحجر الأرشيفات — اختار «سلة المحذوفات» أو «حذف نهائي»' } else { '   ← Defender ما حجره (ممكن يكون مسموح له بسجل الحماية أو الملف مقفول) — اختار «سلة المحذوفات» أو «حذف نهائي»' }) } else { '' })) }
        else { OK ('تأكدت — ما عاد موجود: ' + $f + '   (' + $(switch ($t.opt) { 'bin' { 'بسلة المحذوفات' } 'del' { 'انحذف نهائياً' } default { 'Defender حجره' } }) + ')') }
    }
    $allRows = Get-ThreatRows   # returned as one list object: unroll it before filtering
    $left = @($allRows | Where-Object { $_.exists -and $_.unres } | Group-Object { $_.file.ToLower() })
    Say ''
    if ($left.Count) { WARN ('الحالة الحقيقية الآن: ' + $left.Count + ' ملف مصاب لسا موجود'); foreach ($g in $left) { Say ('   ' + $g.Group[0].name + '   ' + $g.Group[0].file) 'dim' } } else { OK 'الحالة الحقيقية الآن: ولا ملف مصاب موجود على القرص' }
    Summary; Save-Report 'Threats-Apply.txt'
    Emit 'av' (Get-AvState)
}

function Mp-HistoryClear {
    $before = @(Get-MpThreatDetection -ErrorAction SilentlyContinue).Count
    $hd = Join-Path $env:ProgramData 'Microsoft\Windows Defender\Scans\History\Service\DetectionHistory'
    $err = ''
    if (Test-Path -LiteralPath $hd) { try { Get-ChildItem -LiteralPath $hd -Force -ErrorAction Stop | Remove-Item -Recurse -Force -ErrorAction Stop } catch { $err = $_.Exception.Message } }
    $after = @(Get-MpThreatDetection -ErrorAction SilentlyContinue).Count
    if ($after -lt $before) { OK ('سجل الحماية: كان ' + $before + ' — صار ' + $after) }
    elseif ($err) { WARN ('ويندوز رفض مسح السجل: ' + $err) }
    else { WARN ('انمسحت ملفات السجل، بس Defender لسا عم يعرض ' + $after + ' سجل من ذاكرته — بيختفي بعد إعادة التشغيل، والطبيب بيأكّد') }
}

# ---------------- Windows apps: list -> pick -> remove only the ticked ----------------
function T-Debloat {
    $a = "$TaskArg"
    if ($a -like 'apply|*') {
        Head 'إزالة التطبيقات اللي اخترتها'
        $plan = Pick-Load 'debloat'; if (-not $plan) { BAD 'ما في قائمة محفوظة'; return }
        foreach ($t in (Pick-Tokens $a.Substring(6))) {
            $it = Pick-Get $plan $t.id; if (-not $it) { continue }; $name = "$($it.name)"
            try { foreach ($p in @(Get-AppxPackage -AllUsers -Name $name -ErrorAction SilentlyContinue)) { try { Remove-AppxPackage -Package $p.PackageFullName -AllUsers -ErrorAction Stop } catch { try { Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop } catch { } } } } catch { }
            try { foreach ($p in @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq $name })) { try { Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -ErrorAction Stop | Out-Null } catch { } } } catch { }
            if (@(Get-AppxPackage -AllUsers -Name $name -ErrorAction SilentlyContinue).Count) { BAD ('لسا مثبّت: ' + $name) } else { OK ('تأكدت — انشال: ' + $name) }
        }
        return
    }
    Head 'تطبيقات ويندوز اللي ما بتلزم الورشة — اختار شو ينشال'
    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $i = 0
    foreach ($name in $BloatApps) {
        if (@(Get-AppxPackage -AllUsers -Name $name -ErrorAction SilentlyContinue).Count) { $i++; $map['b' + $i] = @{ name = $name }; $items.Add(@{ id = 'b' + $i; t = $name; d = ''; on = $true }); Say ('  موجود: ' + $name) 'dim' }
    }
    if ($items.Count -eq 0) { OK 'ما في ولا تطبيق زايد مثبّت'; Prov-Sum 'تطبيقات زائدة: لا يوجد'; return }
    Pick-Save 'debloat' $map
    Pick-Emit 'debloat' 'تطبيقات ويندوز — اختار شو ينشال' 'المتجر و Edge و winget والحماية مش بالقائمة أصلاً.' $items
    Prov-Sum ('تطبيقات زائدة موجودة: ' + $items.Count + ' — بانتظار اختيارك')
}

# ---------------- startup entries: list -> pick ----------------
function T-StartupClean {
    $a = "$TaskArg"
    if ($a -like 'apply|*') {
        Head 'إيقاف التشغيل التلقائي للي اخترته'
        $plan = Pick-Load 'startup'; if (-not $plan) { BAD 'ما في قائمة محفوظة'; return }
        try { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction Stop } catch { }
        foreach ($t in (Pick-Tokens $a.Substring(6))) {
            $it = Pick-Get $plan $t.id; if (-not $it) { continue }
            if ($it.kind -eq 'reg') {
                try { Remove-ItemProperty -Path $it.key -Name $it.name -ErrorAction Stop } catch { }
                if ($null -ne (Get-ItemProperty -Path $it.key -Name $it.name -ErrorAction SilentlyContinue)) { BAD ('لسا موجود: ' + $it.name) } else { OK ('تأكدت — ما عاد يشتغل تلقائياً: ' + $it.name) }
            } else {
                try { [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($it.path, 'OnlyErrorDialogs', 'SendToRecycleBin') } catch { }
                if (Test-Path -LiteralPath $it.path) { BAD ('لسا موجود: ' + $it.path) } else { OK ('تأكدت — انتقل لسلة المحذوفات: ' + (Split-Path $it.path -Leaf)) }
            }
        }
        return
    }
    Head 'التشغيل التلقائي — اختار شو يوقف'
    $map = @{}; $items = New-Object System.Collections.Generic.List[object]; $i = 0
    foreach ($k in 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run') {
        $pp = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue; if (-not $pp) { continue }
        foreach ($pr in ($pp.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' })) {
            if ($pr.Name -match '^(SecurityHealth|RtkAudUService|WindowsDefender)') { continue }      # never offer Windows' own security / audio
            $i++; $id = 's' + $i; $map[$id] = @{ kind = 'reg'; key = $k; name = $pr.Name }
            $items.Add(@{ id = $id; t = $pr.Name; d = "$($pr.Value)"; on = ($pr.Name -match '^(MicrosoftEdgeAutoLaunch|GoogleChromeAutoLaunch)') })
            Say ('  ' + $pr.Name + '   ' + $pr.Value) 'dim'
        }
    }
    foreach ($sf in @([Environment]::GetFolderPath('Startup'), [Environment]::GetFolderPath('CommonStartup'))) {
        foreach ($f in @(Get-ChildItem -LiteralPath $sf -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'desktop.ini' })) {
            $i++; $id = 's' + $i; $map[$id] = @{ kind = 'file'; path = $f.FullName }
            $items.Add(@{ id = $id; t = $f.BaseName; d = $f.FullName; on = $false }); Say ('  ' + $f.Name) 'dim'
        }
    }
    if ($items.Count -eq 0) { OK 'ما في برامج بتشتغل تلقائياً'; return }
    Pick-Save 'startup' $map
    Pick-Emit 'startup' 'التشغيل التلقائي — اختار شو يوقف' 'إيقافها ما بيحذف البرنامج، بس ما عاد يفتح لحاله مع الويندوز.' $items
}



