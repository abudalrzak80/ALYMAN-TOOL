# ---------------------------------------------------------------- HTTP
$script:SrvKey = if ($Key) { $Key } else { ([guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')).Substring(0, 40) }
$Listener = $null; $script:SrvPort = 0
for ($try = 0; $try -lt 8 -and -not $Listener; $try++) {
    try {
        $p0 = $Port
        if (-not $p0) { $tl = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0); $tl.Start(); $p0 = $tl.LocalEndpoint.Port; $tl.Stop() }
        $l0 = New-Object System.Net.HttpListener
        $l0.Prefixes.Add('http://127.0.0.1:' + $p0 + '/')
        $l0.Start()
        $Listener = $l0; $script:SrvPort = $p0
    } catch { $Listener = $null; if ($Port) { break } }
}
if (-not $Listener) {
    try { [System.Windows.Forms.MessageBox]::Show('تعذّر تشغيل محرك الأداة المحلي (HTTP). أعد تشغيل الكمبيوتر وحاول من جديد.', 'ALYMAN TECH') | Out-Null } catch { }
    try { $Sync.Exit = $true } catch { }
    return
}
$Url = 'http://127.0.0.1:' + $script:SrvPort + '/?k=' + $script:SrvKey
try { Save-Atomic $InstFile (To-Json @{ pid = $PID; port = $script:SrvPort; url = $Url; started = (Get-Date).ToString('s') }) } catch { }
$HtmlBytes = [System.Text.Encoding]::UTF8.GetBytes($UiHtml)

function Send-Bytes($hc, [byte[]]$b, [string]$type, [int]$code = 200) {
    try {
        $r = $hc.Response
        $r.StatusCode = $code; $r.ContentType = $type
        $r.Headers['Cache-Control'] = 'no-store'; $r.Headers['X-Content-Type-Options'] = 'nosniff'
        $r.ContentLength64 = $b.Length
        if ($b.Length) { $r.OutputStream.Write($b, 0, $b.Length) }
        $r.OutputStream.Close()
    } catch { try { $hc.Response.Abort() } catch { } }
}
function Send-Json($hc, [string]$json, [int]$code = 200) { Send-Bytes $hc ([System.Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' $code }
function Read-Body($rq) {
    try {
        if (-not $rq.HasEntityBody) { return $null }
        $sr = New-Object System.IO.StreamReader($rq.InputStream, [System.Text.Encoding]::UTF8)
        $t = $sr.ReadToEnd(); $sr.Close()
        if ($t) { return ($t | ConvertFrom-Json) }
    } catch { }
    return $null
}
function Boot-Json {
    $hist = New-Object System.Collections.Generic.List[object]
    try { foreach ($l in @(Get-Content -LiteralPath (Join-Path $Ctx.LogDir 'ALYMAN-Doctor-History.txt') -Tail 30 -ErrorAction Stop)) { $x = "$l".Split('|'); if ($x.Count -ge 2) { $n = 0; if ([int]::TryParse($x[1].Trim(), [ref]$n)) { $hist.Add(@{ d = $x[0].Trim([char]0xFEFF, ' '); s = $n }) } } } } catch { }
    $st = New-Object System.Collections.Generic.List[string]
    foreach ($k in @($Sticky.Keys)) { $st.Add((JS $k) + ':' + $Sticky[$k]) }
    return '{"ver":' + (JS $Ctx.Ver) + ',"root":' + (JS $Ctx.Root) + ',"isExe":' + (To-Json ([bool]$Ctx.IsExe)) + ',"admin":' + (To-Json ([bool]$IsAdmin)) + ',"host":' + (JS "$env:COMPUTERNAME") + ',"newpc":' + (To-Json ([bool]$script:NewPc)) +
           ',"cfg":' + (To-Json $Cfg) + ',"jobs":' + (To-Json @($Jobs)) + ',"fault":' + $FaultJson + ',"seq":' + $script:Seq + ',"busy":' + (To-Json ([bool]$State.Busy)) + ',"queue":' + (To-Json @($State.Queue)) +
           ',"hist":' + (To-Json $hist.ToArray()) + ',"log":' + (To-Json @($State.Log.ToArray())) + ',"sticky":{' + ($st -join ',') + '}}'
}
function Queue-Run([string]$k, [string]$a, [string]$title) {
    $t = @{ k = $k; a = $a; t = $title }
    [void]$State.Queue.Add($t); $State.Busy = $true
    Push-Ev 'task' $t
    $script:LiveBuf.Add('[' + (Get-Date -Format 'HH:mm:ss') + '] ▶ ' + $(if ($title) { $title } else { $k }) + $(if ($a) { '  (' + $a + ')' } else { '' }))
    $Sync.Cmd.Enqueue(@{ key = $k; arg = $a })
}
# Inbox: Logs\ALYMAN-Inbox.json = {"key":"<this session's key>","tasks":[{"k":"doctor","a":"","t":"..."}]} or {"key":"...","stop":true}
# Only whitelisted buttons, only with the live session key (written to ALYMAN-Instance.json), read once then removed.
$script:InboxAt = Get-Date
function Check-Inbox {
    if (((Get-Date) - $script:InboxAt).TotalSeconds -lt 2) { return }
    $script:InboxAt = Get-Date
    if (-not (Test-Path -LiteralPath $InboxFile)) { return }
    $j = $null; $raw = ''
    try { $raw = [System.IO.File]::ReadAllText($InboxFile); $j = $raw | ConvertFrom-Json } catch { }
    try { Remove-Item -LiteralPath $InboxFile -Force -ErrorAction SilentlyContinue } catch { }
    $ack = New-Object System.Collections.Generic.List[string]
    $ack.Add((Get-Date).ToString('s'))
    if (-not $j -or "$($j.key)" -ne $script:SrvKey) { $ack.Add('rejected: key'); try { [System.IO.File]::WriteAllLines($InboxAck, $ack) } catch { }; return }
    if ($j.stop) { $x = $null; while ($Sync.Cmd.TryDequeue([ref]$x)) { }; while ($State.Queue.Count -gt 1) { $State.Queue.RemoveAt($State.Queue.Count - 1) }; $Sync.Stop = $true; try { if ($Sync.Proc -and -not $Sync.Proc.HasExited) { $Sync.Proc.Kill() } } catch { }; $ack.Add('stopped') }
    foreach ($t in @($j.tasks)) {
        $k = "$($t.k)"; $a = ("$($t.a)" -replace '["`]', '')
        if ($k -notmatch '^[a-z0-9]{2,20}$' -or $InboxAllowed -notcontains $k) { $ack.Add('skipped: ' + $k); continue }
        Queue-Run $k $a ("$($t.t)" -replace '["`]', '')
        $ack.Add('queued: ' + $k + ' ' + $a)
    }
    try { [System.IO.File]::WriteAllLines($InboxAck, $ack) } catch { }
}
$Parked = New-Object System.Collections.ArrayList
function Flush-Parked([switch]$All) {
    if ($Parked.Count -eq 0) { return }
    $now = Get-Date
    foreach ($p in @($Parked)) {
        if ($All -or $script:Seq -gt $p.since -or ($now - $p.t).TotalSeconds -gt 15) {
            [void]$Parked.Remove($p)
            Send-Json $p.ctx ('{"items":' + (Events-Since $p.since) + '}')
        }
    }
}
function Handle-Request($hc) {
    $rq = $hc.Request
    $path = $rq.Url.AbsolutePath
    $hostOk = "$($rq.UserHostName)" -in @(('127.0.0.1:' + $script:SrvPort), ('localhost:' + $script:SrvPort))
    if (-not $hostOk) { Send-Json $hc '{"error":"host"}' 403; return }
    $script:LastSeen = Get-Date
    if ($path -eq '/' -or $path -eq '/index.html') { Send-Bytes $hc $HtmlBytes 'text/html; charset=utf-8'; return }
    if ($path -eq '/favicon.ico') { Send-Bytes $hc (New-Object byte[] 0) 'image/x-icon' 204; return }
    if ($path -eq '/api/bye') { if ("$($rq.QueryString['k'])" -eq $script:SrvKey) { $script:ByeAt = Get-Date }; Send-Bytes $hc (New-Object byte[] 0) 'text/plain' 204; return }
    if ("$($rq.Headers['X-Alyman'])" -ne $script:SrvKey) { Send-Json $hc '{"error":"key"}' 403; return }
    $script:Connected = $true; $script:ByeAt = $null
    switch ($path) {
        '/api/ev' {
            $since = 0; [void][int]::TryParse("$($rq.QueryString['since'])", [ref]$since)
            if ($since -gt $script:Seq) { $since = 0 }
            if ($script:Seq -gt $since) { Send-Json $hc ('{"items":' + (Events-Since $since) + '}') } else { [void]$Parked.Add(@{ ctx = $hc; since = $since; t = (Get-Date) }) }
            return
        }
        '/api/boot' { Send-Json $hc (Boot-Json); return }
        '/api/run' {
            $b = Read-Body $rq; $k = "$($b.k)"
            if ($k -notmatch '^[a-z0-9]{2,20}$') { Send-Json $hc '{"error":"task"}' 400; return }
            Queue-Run $k "$($b.a)" "$($b.t)"
            Send-Json $hc '{"ok":true}'; return
        }
        '/api/stop' {
            $b = Read-Body $rq
            if ($b -and $b.all) { $x = $null; while ($Sync.Cmd.TryDequeue([ref]$x)) { }; while ($State.Queue.Count -gt 1) { $State.Queue.RemoveAt($State.Queue.Count - 1) }; Push-Ev 'stopped' $true }
            $Sync.Stop = $true
            try { if ($Sync.Proc -and -not $Sync.Proc.HasExited) { $Sync.Proc.Kill() } } catch { }
            Send-Json $hc '{"ok":true}'; return
        }
        '/api/bg' { $b = Read-Body $rq; if ("$($b.k)" -in 'status', 'devices', 'selfcheck', 'av', 'devprob') { $Sync.Bg.Enqueue(@{ k = "$($b.k)" }) }; Send-Json $hc '{"ok":true}'; return }
        '/api/tool' {
            $b = Read-Body $rq; $id = "$($b.id)"
            if (-not $Tools.ContainsKey($id)) { Send-Json $hc '{"error":"tool"}' 400; return }
            try { & $Tools[$id]; Send-Json $hc '{"ok":true}' } catch { Send-Json $hc '{"error":"failed"}' 500 }
            return
        }
        '/api/url' {
            $b = Read-Body $rq; $u = "$($b.u)"; $ok = $false
            try { $uri = [uri]$u; $ok = ($uri.Scheme -eq 'https' -and $UrlHosts.Contains($uri.Host.ToLower()) -and $u -notmatch '["\s]') } catch { }
            if (-not $ok) { Send-Json $hc '{"error":"url"}' 400; return }
            Open-Url $u; Send-Json $hc '{"ok":true}'; return
        }
        '/api/open' {
            $b = Read-Body $rq; $ok = $false
            if ($b.what) {
                $map = @{ root = $Ctx.Root; logs = $Ctx.LogDir; drivers = $Ctx.DrvDir; backups = (Join-Path $Ctx.Root 'Backups'); tools = $Ctx.ToolDir; firmware = (Join-Path $Ctx.Root 'Firmware') }
                $p = $map["$($b.what)"]; if ($p) { try { New-Item -ItemType Directory -Path $p -Force | Out-Null } catch { }; $ok = Open-Path $p }
            } elseif ($b.report) {
                $n = "$($b.report)"; if ($n -notmatch '[\\/:]') { $ok = Open-Path (Join-Path $Ctx.LogDir $n) }
            } elseif ($b.path) { $pp = "$($b.path)"; if (Test-Path -LiteralPath $pp -PathType Container) { $ok = Open-Path $pp } }   # folders only: never launches a file
            if ($ok) { Send-Json $hc '{"ok":true}' } else { Send-Json $hc '{"error":"path"}' 404 }
            return
        }
        '/api/pick' { $b = Read-Body $rq; $p = Pick-Path "$($b.kind)"; $script:LastSeen = Get-Date; $script:Tick = Get-Date; Send-Json $hc ('{"path":' + (JS "$p") + '}'); return }
        '/api/module' {
            $b = Read-Body $rq
            $mp = Join-Path $Ctx.ToolDir 'Modules\ADB-WIFI\ADB-WIFI.ps1'
            if (-not (Test-Path -LiteralPath $mp)) { Send-Json $hc '{"ok":false}'; return }
            $al = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $mp + '"'))
            if ("$($b.a)" -match '^[0-9]$') { $al += "$($b.a)" }
            try { Start-Process -FilePath 'powershell.exe' -ArgumentList $al -WorkingDirectory (Split-Path $mp -Parent); Send-Json $hc '{"ok":true}' } catch { Send-Json $hc '{"ok":false}' }
            return
        }
        '/api/cfg' {
            if ($rq.HttpMethod -eq 'POST') { Merge-Cfg (Read-Body $rq); Save-Cfg }
            Send-Json $hc ('{"cfg":' + (To-Json $Cfg) + '}'); return
        }
        '/api/job' {
            $b = Read-Body $rq
            if (-not $b -or -not $b.job) { Send-Json $hc '{"error":"job"}' 400; return }
            $o = Upsert-Job $b.job
            Send-Json $hc ('{"job":' + (To-Json $o) + '}'); return
        }
        '/api/jobs/export' {
            if ($Jobs.Count -eq 0) { Send-Json $hc '{"error":"empty"}' 404; return }
            $f = Join-Path $Ctx.LogDir ('ALYMAN-Jobs_' + (Get-Date -Format 'yyyy-MM-dd') + '.csv')
            try { @($Jobs) | Select-Object id, date, status, name, phone, model, imei, fault, acc, cond, work, price, paid, warrantyDays, readyAt, deliveredAt, backup | Export-Csv -LiteralPath $f -NoTypeInformation -Encoding UTF8; [void](Open-Path $f -Select); Send-Json $hc ('{"name":' + (JS (Split-Path $f -Leaf)) + '}') } catch { Send-Json $hc '{"error":"csv"}' 500 }
            return
        }
        '/api/reports' {
            $rows = New-Object System.Collections.Generic.List[object]
            try {
                foreach ($f in @(Get-ChildItem -LiteralPath $Ctx.LogDir -File -ErrorAction Stop | Where-Object { $_.Extension -in '.txt', '.csv', '.html', '.log' -and $_.Name -notlike '*.tmp' -and $_.Name -notlike 'RegBackup*' } | Sort-Object LastWriteTime -Descending | Select-Object -First 250)) {
                    $rows.Add(@{ name = $f.Name; when = $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm'); kb = [int][math]::Max(1, [math]::Round($f.Length / 1KB)) })
                }
            } catch { }
            Send-Json $hc ('{"files":' + (To-Json $rows.ToArray()) + '}'); return
        }
        '/api/report' {
            $n = "$($rq.QueryString['name'])"
            $fp = Join-Path $Ctx.LogDir $n
            if (-not $n -or $n -match '[\\/:]' -or -not (Test-Path -LiteralPath $fp -PathType Leaf)) { Send-Json $hc '{"error":"report"}' 404; return }
            $txt = ''; $trunc = $false
            try {
                $fi = Get-Item -LiteralPath $fp
                if ($fi.Length -gt 400KB) { $txt = (@(Get-Content -LiteralPath $fp -Tail 2500 -Encoding UTF8) -join "`n"); $trunc = $true } else { $txt = [System.IO.File]::ReadAllText($fp) }
            } catch { }
            Send-Json $hc ('{"text":' + (JS $txt) + ',"truncated":' + (To-Json $trunc) + '}'); return
        }
        default { Send-Json $hc '{"error":"route"}' 404; return }
    }
}

# the station folder can move: keep the MTP watcher pointed at a copy that exists
try {
    $wt0 = Get-ScheduledTask -TaskName 'ALYMAN TECH - MTP AutoFix' -ErrorAction SilentlyContinue
    if ($wt0) {
        $a0 = $wt0.Actions | Select-Object -First 1
        $t0 = "$($a0.Execute)"
        if ($t0 -match '(?i)powershell') { $t0 = if ("$($a0.Arguments)" -match '-File\s+"([^"]+)"') { $matches[1] } else { '' } }
        if (-not $t0 -or -not (Test-Path -LiteralPath $t0) -or "$($wt0.State)" -ne 'Running') {
            $Sync.Q.Enqueue(@{ k = 'line'; t = '  ↻ حارس MTP كان مربوطاً بمكان قديم أو متوقفاً — يُعاد تشغيله من الأداة الحالية'; l = 'warn' })
            Queue-Run 'watcher' '' 'إعادة ربط حارس MTP'
        }
    }
} catch { }

if ($script:TidyNotes.Count) { $Sync.Q.Enqueue(@{ k = 'line'; t = ('  ✔ ترتيب المجلد — إلى سلة المحذوفات: ' + ($script:TidyNotes -join ' · ')); l = 'ok' }) }

