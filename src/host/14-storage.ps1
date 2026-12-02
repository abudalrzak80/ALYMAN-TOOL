# ---------------------------------------------------------------- storage (customer log + config)
$JobsPath   = Join-Path $Ctx.LogDir 'ALYMAN-Jobs.json'
$CfgPath    = Join-Path $Ctx.LogDir 'ALYMAN-Config.json'
$MainLog    = Join-Path $Ctx.LogDir 'ALYMAN.log'
$DoctorPath = Join-Path $Ctx.LogDir 'ALYMAN-Doctor.json'
$InstFile   = Join-Path $Ctx.LogDir 'ALYMAN-Instance.json'
$SeenFile   = Join-Path $Ctx.LogDir ('PC-' + $env:COMPUTERNAME + '.seen')
$script:NewPc = -not (Test-Path -LiteralPath $SeenFile)
try { if (-not $script:NewPc) { $os0 = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop; if (((Get-Date) - $os0.InstallDate).TotalDays -lt 14 -and -not (Test-Path -LiteralPath ($SeenFile + '.setup'))) { $script:NewPc = $true } } } catch { }
$LiveLog    = Join-Path $Ctx.LogDir 'ALYMAN-Live.log'
$InboxFile  = Join-Path $Ctx.LogDir 'ALYMAN-Inbox.json'
$InboxAck   = Join-Path $Ctx.LogDir 'ALYMAN-Inbox.done.txt'
# tasks the inbox may queue: the same buttons the window has, nothing else
$InboxAllowed = 'provision', 'doctor', 'devdoctor', 'drvhealth', 'av', 'full', 'hardware', 'disk', 'net', 'security', 'yellow', 'usb',
                'flash', 'win11', 'perf', 'startup', 'install', 'upgrade', 'pins', 'drivers', 'drvbackup', 'winold', 'watcher', 'fixmtp',
                'samfix', 'filterfix', 'restorepoint', 'repair', 'fixnow', 'timesync', 'debloat', 'winupdate', 'preformat', 'drvfix', 'threatlist', 'drvclean', 'threatclean', 'threats', 'devheal', 'drvweb', 'drvmodes', 'drvbind', 'usbmtp', 'export', 'pcseen'
$script:LiveBuf = New-Object System.Collections.Generic.List[string]
try { if (Test-Path -LiteralPath $LiveLog) { Move-Item -LiteralPath $LiveLog -Destination ($LiveLog + '.1') -Force -ErrorAction SilentlyContinue } } catch { }
$Cfg = @{ shop = 'اليمان للاتصالات'; addr = 'نزيب — غازي عنتاب'; tel = '0534 118 22 67'; theme = 'civic'; ui = 2; sound = $true; autoheal = $true; lang = 'ar'; font = 'segoe'; scale = 100
         terms = "يرجى إحضار هذا الإيصال عند الاستلام.`nالمحل غير مسؤول عن البيانات والصور — يُنصح بالنسخ الاحتياطي قبل التسليم.`nالضمان يشمل العطل المُصلَّح فقط، ولا يشمل الكسر أو السوائل أو الفتح عند غيرنا."
         subs = @{ 'ChimeraTool' = ''; 'DFT Pro' = ''; 'TR Tools PRO' = ''; 'EFT Dongle' = '' } }
function Merge-Cfg($j) {
    if ($null -eq $j) { return }
    foreach ($k in 'shop', 'addr', 'tel', 'terms') { $p = $j.PSObject.Properties[$k]; if ($p -and $null -ne $p.Value) { $Cfg[$k] = "$($p.Value)" } }
    $p = $j.PSObject.Properties['theme']; if ($p -and "$($p.Value)" -in 'civic', 'civicdark', 'dark', 'light', 'ocean', 'amber', 'violet', 'sand') { $Cfg.theme = "$($p.Value)" }
    if (-not $j.PSObject.Properties['ui']) { $Cfg.theme = 'civic' }   # first start after v10.11: show the new design once
    $Cfg.ui = 2
    $p = $j.PSObject.Properties['lang']; if ($p -and "$($p.Value)" -in 'ar', 'en') { $Cfg.lang = "$($p.Value)" }
    $p = $j.PSObject.Properties['font']; if ($p -and "$($p.Value)" -match '^(segoe|dubai|tahoma|cairo|tajawal|naskh|ibm)$') { $Cfg.font = "$($p.Value)" }
    $p = $j.PSObject.Properties['scale']; if ($p -and "$($p.Value)" -match '^\d{2,3}$') { $Cfg.scale = [math]::Max(80, [math]::Min(140, [int]$p.Value)) }
    $p = $j.PSObject.Properties['autoheal']; if ($p -and $null -ne $p.Value) { $Cfg.autoheal = [bool]$p.Value }
    $p = $j.PSObject.Properties['sound']; if ($p -and $null -ne $p.Value) { $Cfg.sound = [bool]$p.Value }
    $p = $j.PSObject.Properties['subs']; if ($p -and $p.Value) { foreach ($sp in $p.Value.PSObject.Properties) { if ($sp.MemberType -eq 'NoteProperty') { $Cfg.subs[$sp.Name] = "$($sp.Value)" } } }
}
try { if (Test-Path -LiteralPath $CfgPath) { Merge-Cfg (Get-Content -LiteralPath $CfgPath -Raw -Encoding UTF8 | ConvertFrom-Json) } } catch { }
# write to .tmp first, then swap in: a power cut mid-write can never leave a 0-byte file
function Save-Atomic([string]$path, [string]$text) {
    $tmp = $path + '.tmp'
    [System.IO.File]::WriteAllText($tmp, $text, (New-Object System.Text.UTF8Encoding $true))
    if ((Get-Item -LiteralPath $tmp).Length -gt 0) { Move-Item -LiteralPath $tmp -Destination $path -Force }
}
function Save-Cfg { try { Save-Atomic $CfgPath (To-Json $Cfg) } catch { } }

$JobFields = 'id', 'date', 'status', 'name', 'phone', 'model', 'imei', 'fault', 'acc', 'cond', 'lock', 'work', 'price', 'paid', 'warrantyDays', 'backup', 'noBackup', 'readyAt', 'deliveredAt'
function JP($o, [string]$n) { if ($null -eq $o) { return $null }; $p = $o.PSObject.Properties[$n]; if ($p) { return $p.Value }; return $null }
$Jobs = New-Object System.Collections.ArrayList
try {
    if (Test-Path -LiteralPath $JobsPath) {
        $raw = Get-Content -LiteralPath $JobsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($raw -and $raw.PSObject.Properties['value'] -and $raw.PSObject.Properties['Count']) { $raw = $raw.value }   # tolerate the PS 5.1 array-wrapper shape
        foreach ($j in @($raw)) { if ($j) { [void]$Jobs.Add($j) } }
    }
} catch { }
function Save-Jobs { try { Save-Atomic $JobsPath (To-Json @($Jobs)) } catch { } }
function Next-JobId { $m = 1000; foreach ($j in $Jobs) { $n = 0; if ([int]::TryParse("$(JP $j 'id')", [ref]$n) -and $n -gt $m) { $m = $n } }; return $m + 1 }
function Upsert-Job($in) {
    $rec = [ordered]@{}
    foreach ($f in $JobFields) { $v = JP $in $f; if ($f -eq 'noBackup') { $rec[$f] = [bool]$v } elseif ($null -eq $v) { $rec[$f] = '' } else { $rec[$f] = "$v" } }
    if (-not $rec.date) { $rec.date = (Get-Date).ToString('s') }
    if ($rec.status -notin 'received', 'working', 'ready', 'delivered') { $rec.status = 'delivered' }
    if ($rec.status -eq 'delivered') { $rec.lock = '' }          # privacy: the customer's screen code never outlives the job
    $idx = -1
    for ($i = 0; $i -lt $Jobs.Count; $i++) { if ("$(JP $Jobs[$i] 'date')" -eq $rec.date -and ("$(JP $Jobs[$i] 'id')" -eq $rec.id -or -not $rec.id)) { $idx = $i; break } }
    if (-not $rec.id) { if ($idx -ge 0 -and (JP $Jobs[$idx] 'id')) { $rec.id = "$(JP $Jobs[$idx] 'id')" } else { $rec.id = "$(Next-JobId)" } }
    $obj = New-Object psobject -Property $rec
    if ($idx -ge 0) { $Jobs[$idx] = $obj } else { [void]$Jobs.Add($obj) }
    Save-Jobs
    return $obj
}

# rolling monthly backup of the accounting data (once per month, silent)
try {
    if (Test-Path -LiteralPath $JobsPath) {
        $dbDir = Join-Path $Ctx.Root 'Backups\Database'
        New-Item -ItemType Directory -Path $dbDir -Force | Out-Null
        $mb = Join-Path $dbDir ('ALYMAN-Jobs_' + (Get-Date -Format 'yyyy-MM') + '.bak')
        if (-not (Test-Path -LiteralPath $mb)) { Copy-Item -LiteralPath $JobsPath -Destination $mb -Force }
    }
} catch { }
# keep the main log from growing without limit (trim to last 3000 lines above 2 MB)
try { if ((Test-Path -LiteralPath $MainLog) -and (Get-Item -LiteralPath $MainLog).Length -gt 2MB) { $t = Get-Content -LiteralPath $MainLog -Tail 3000 -Encoding UTF8; [System.IO.File]::WriteAllLines($MainLog, $t, (New-Object System.Text.UTF8Encoding $true)) } } catch { }

