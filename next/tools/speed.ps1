# How long the technician waits: from the double click to the page, and for every list the page asks for. The version that
# is out now is measured beside the new one on the same machine, so a page that got slower is seen before it is released.
param([Parameter(Mandatory)][string]$Exe, [int]$Rounds = 2)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
. "$PSScriptRoot/page.ps1"
$root = 'C:\sp' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$apps = [ordered]@{ out = "$root\out\ALYMAN.exe"; new = "$root\new\ALYMAN.exe" }
foreach ($a in $apps.Values) { $null = New-Item -ItemType Directory (Split-Path $a); [IO.File]::WriteAllText((Join-Path (Split-Path $a) 'settings.json'), '{ "autoHeal": false }', $utf8) }
Copy-Item $Exe $apps.new
Invoke-WebRequest 'https://github.com/abudalrzak80/alyman-updates/releases/latest/download/ALYMAN.exe' -OutFile $apps.out

# what each page asks for when it is opened, and the longest a technician should ever wait for it (seconds)
$asks = [ordered]@{
  'usb.scan' = 1; 'all.look' = 2; 'pc.problems' = 2; 'pc.info' = 6; 'pc.readiness' = 3; 'drivers.policy' = 8; 'format.check' = 10; 'drivers.health' = 5; 'modes.status' = 3
  'guard.list' = 2; 'vault.list' = 1; 'clean.scan' = 8; 'programs.list' = 4; 'kit.targets' = 5; 'netstick.targets' = 4; 'backup.state' = 4; 'jobs.list' = 1; 'tools.list' = 1; 'security.review' = 20
}
function Time([string]$cmd) {
  Ask "new Promise((done) => { const w = window.chrome.webview, id = 700000 + Math.floor(Math.random() * 90000), t = performance.now();
    const f = (e) => { if (e.data && e.data.id === id) { w.removeEventListener('message', f); done(e.data.ok ? performance.now() - t : -1); } };
    w.addEventListener('message', f); w.postMessage({ id, cmd: '$cmd', args: {} }); })"
}
$took = @{}
function Note([string]$who, [string]$what, [double]$ms) { $k = "$who $what"; if (-not $took.ContainsKey($k) -or $ms -lt $took[$k]) { $took[$k] = $ms } }
try {
  foreach ($round in 1..$Rounds) {
    foreach ($who in $apps.Keys) {
      $clock = [Diagnostics.Stopwatch]::StartNew(); Open $apps[$who]; Note $who 'start' $clock.ElapsedMilliseconds
      Start-Sleep 6
      foreach ($cmd in $asks.Keys) { $ms = Time $cmd; if ($null -ne $ms) { Note $who $cmd $ms } }
      Close $apps[$who]; Start-Sleep 1
    }
  }
  '{0,-18}{1,10}{2,10}   (ms, the better of {3})' -f 'asked', 'out now', 'new', $Rounds
  foreach ($cmd in @('start') + $asks.Keys) {
    $old = $took["out $cmd"]; $new = $took["new $cmd"]
    '{0,-18}{1,10:N0}{2,10:N0}' -f $cmd, $old, $new
    if ($cmd -eq 'start') { if ($new -gt 12000) { $bad.Add("the page took $([int]$new) ms to open") }; continue }
    if ($null -eq $new -or $new -lt 0) { $bad.Add("$cmd was not answered") }
    elseif ($new -gt 1000 * $asks[$cmd]) { $bad.Add("$cmd took $([int]$new) ms (limit $($asks[$cmd]) s)") }
  }
}
finally {
  Get-Process ALYMAN, msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Remove-Item $policy -Recurse -Force
  if (Test-Path "$root\new\logs\*.log") { 'log:'; Get-Content "$root\new\logs\*.log" -Encoding utf8 | Select-String 'خطأ|ERROR|WARN|تحذير' | Select-Object -First 20 }
}
if ($bad.Count) { $bad | ForEach-Object { "::error::$_" }; exit 1 }
'nobody waits long'
