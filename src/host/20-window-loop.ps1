# ---------------------------------------------------------------- open the window, then serve until it closes
if ($Dev) { Write-Host ('ALYMAN dev server: ' + $Url) }
if (-not $NoWindow) { [void](Open-AppWindow $Url) }
try {
    if (-not ('AlymanCon.Win' -as [type])) { Add-Type -Name Win -Namespace AlymanCon -MemberDefinition '[DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow(); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int n);' }
    if (-not $Dev) { $hw = [AlymanCon.Win]::GetConsoleWindow(); if ($hw -ne [IntPtr]::Zero) { [void][AlymanCon.Win]::ShowWindow($hw, 0) } }
} catch { }

$script:LastSeen = Get-Date; $script:Connected = $false; $script:ByeAt = $null; $script:Tick = Get-Date
$started = Get-Date; $fallbackDone = $false
$pending = $Listener.GetContextAsync()
while ($true) {
    $got = $false
    try { $got = $pending.Wait(40) } catch { break }
    if ($got) {
        $c0 = $null
        try { $c0 = $pending.Result } catch { break }
        try { $pending = $Listener.GetContextAsync() } catch { break }
        try { $null = Handle-Request $c0 } catch { try { Send-Json $c0 ('{"error":' + (JS "$($_.Exception.Message)") + '}') 500 } catch { } }
    }
    [void](Pump)
    $null = Flush-Parked
    try { Check-Inbox } catch { }
    $now = Get-Date
    if (($now - $script:Tick).TotalSeconds -gt 8) { $script:LastSeen = $now; $started = $now; if ($script:ByeAt) { $script:ByeAt = $now } }   # the PC slept, or a dialog held this thread
    $script:Tick = $now
    if ($NoWindow) { continue }
    if ($State.Busy) { continue }                              # never quit under a running task; reopening the tool re-attaches to it
    if ($script:ByeAt -and ($now - $script:ByeAt).TotalSeconds -gt 3) { if ($script:LastSeen -le $script:ByeAt) { break } else { $script:ByeAt = $null } }
    if ($script:Connected) { if (($now - $script:LastSeen).TotalSeconds -gt 45) { break } }
    else {
        $w = ($now - $started).TotalSeconds
        if ($w -gt 25 -and -not $fallbackDone) { $fallbackDone = $true; Open-Url $Url }
        if ($w -gt 240) { break }
    }
}

