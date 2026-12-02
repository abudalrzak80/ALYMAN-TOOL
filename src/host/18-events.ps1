# ---------------------------------------------------------------- event log the window reads from
$Ring = New-Object 'System.Collections.Generic.List[string]'
$script:Seq = 0; $script:RingBase = 0
$State = @{ Busy = $false; Queue = (New-Object System.Collections.ArrayList); Log = (New-Object 'System.Collections.Generic.Queue[object]') }
$Sticky = @{}
$StickyKinds = 'kb', 'doctor', 'status', 'devices', 'av', 'devprob', 'drvhealth', 'devcard', 'selfcheck'
try { if (Test-Path -LiteralPath $DoctorPath) { $dj = [System.IO.File]::ReadAllText($DoctorPath); $null = $dj | ConvertFrom-Json; $Sticky['doctor'] = $dj.Trim([char]0xFEFF, ' ', "`r", "`n") } } catch { }
function Push-Raw([string]$k, [string]$dJson) {
    $script:Seq++
    $Ring.Add('{"s":' + $script:Seq + ',"k":' + (JS $k) + ',"d":' + $dJson + '}')
    if ($Ring.Count -gt 6000) { $Ring.RemoveRange(0, 1500); $script:RingBase += 1500 }
}
function Push-Ev([string]$k, $d) { Push-Raw $k (To-Json $d) }
function Pump {
    $it = $null; $n = 0
    while ($n -lt 500 -and $Sync.Q.TryDequeue([ref]$it)) {
        $n++
        if ($null -eq $it) { continue }
        $k = "$($it.k)"
        try {
            switch ($k) {
                'line' {
                    $script:Seq++
                    $Ring.Add('{"s":' + $script:Seq + ',"k":"line","t":' + (JS "$($it.t)") + ',"l":' + (JS "$($it.l)") + '}')
                    $State.Log.Enqueue(@{ t = "$($it.t)"; l = "$($it.l)" }); if ($State.Log.Count -gt 400) { [void]$State.Log.Dequeue() }
                    $script:LiveBuf.Add("$($it.t)")
                }
                'open' { [void](Open-Path "$($it.d)" -Select) }
                'url'  { $u = "$($it.d)"; try { if ($UrlHosts.Contains(([uri]$u).Host.ToLower())) { Open-Url $u } } catch { } }
                'beep' { }
                'busy' { $State.Busy = [bool]$it.d; Push-Ev $k ([bool]$it.d) }
                'done' { $script:LiveBuf.Add('[' + (Get-Date -Format 'HH:mm:ss') + '] ✓ انتهت المهمة: ' + "$($it.d)"); if ($State.Queue.Count) { $State.Queue.RemoveAt(0) }; if ($State.Queue.Count -eq 0) { $State.Busy = $false }; Push-Ev $k "$($it.d)" }
                'heal' {
                    Push-Ev 'heal' $it.d
                    if ($it.d.fixed) { $script:LiveBuf.Add('[' + (Get-Date -Format 'HH:mm:ss') + '] ✔ انربط فوراً (منفذ COM): ' + "$($it.d.name)") }
                    elseif ($Cfg.autoheal) {
                        $hid = "$($it.d.id)"
                        if (-not (@($State.Queue) | Where-Object { $_.k -eq 'devheal' -and $_.a -eq $hid })) { Queue-Run 'devheal' $hid ('إصلاح تلقائي: ' + "$($it.d.name)") }
                    }
                }
                'usbev' {
                    if ("$($it.d.ev)" -eq 'in' -and -not $script:Prestaged) { $script:Prestaged = $true; Queue-Run 'drvmodes' 'auto' 'تجهيز تعاريف كل أوضاع الجوال (تلقائي)' } if ("$($it.d.ev)" -eq 'in') { if ($it.d.ok) { Play-Alert 'ok' } else { Play-Alert 'warn' } }; Push-Ev $k $it.d }
                default {
                    $j = To-Json $it.d
                    if ($StickyKinds -contains $k) { $Sticky[$k] = $j }
                    if ($k -eq 'doctor') { try { Save-Atomic $DoctorPath $j } catch { } }
                    Push-Raw $k $j
                }
            }
        } catch { }
    }
    if ($Ring.Count -gt 6000) { $Ring.RemoveRange(0, 1500); $script:RingBase += 1500 }
    if ($script:LiveBuf.Count) {
        try { [System.IO.File]::AppendAllText($LiveLog, (($script:LiveBuf -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding $false)) } catch { }
        $script:LiveBuf.Clear()
    }
    return $n
}
function Events-Since([int]$since) {
    $i = $since - $script:RingBase
    if ($i -lt 0) { $i = 0 }
    if ($i -ge $Ring.Count) { return '[]' }
    return '[' + ($Ring.GetRange($i, $Ring.Count - $i) -join ',') + ']'
}

