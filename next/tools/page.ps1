# Shared by the tests that use the published exe the way the technician does: its own page and buttons, asked over the
# browser's debugging port. Dot-sourced; the caller has set $utf8 and removes $policy at its end.
$bad = [Collections.Generic.List[string]]::new()
function Check([bool]$ok, [string]$what) { if ($ok) { "  ok   $what" } else { "  BAD  $what"; $bad.Add($what) } }
function WaitFor([scriptblock]$ok, [int]$sec) { $c = [Diagnostics.Stopwatch]::StartNew(); while ($c.Elapsed.TotalSeconds -lt $sec) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 400 }; $false }
function Running([string]$path) { @(Get-Process ALYMAN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $path }) }

# the page's debugging port, on this build machine only: an elevated program takes it from the machine's policy
$port = '--remote-debugging-port=9333 --remote-allow-origins=*'

$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = $port
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments'
$null = New-Item $policy -Force
$null = New-ItemProperty $policy -Name 'ALYMAN.exe' -Value $port -Force
$script:why = 'nothing was asked'
# one question to the page, one answer; $null when there is no page (yet)
function Ask([string]$js) {
  $ws = [Net.WebSockets.ClientWebSocket]::new()
  try {
    $page = @(Invoke-RestMethod 'http://127.0.0.1:9333/json' -TimeoutSec 5 | ForEach-Object { $_ } | Where-Object type -eq 'page')[0]
    if (-not $page) { $script:why = 'the port answers, but shows no page'; return $null }
    $cts = [Threading.CancellationTokenSource]::new(20000)
    $ws.ConnectAsync($page.webSocketDebuggerUrl, $cts.Token).Wait()
    $q = @{ id = 1; method = 'Runtime.evaluate'; params = @{ expression = $js; awaitPromise = $true; returnByValue = $true } } | ConvertTo-Json -Depth 5 -Compress
    $ws.SendAsync([ArraySegment[byte]]::new($utf8.GetBytes($q)), 'Text', $true, $cts.Token).Wait()
    $all = [IO.MemoryStream]::new(); $buf = [byte[]]::new(65536)
    do { $r = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $cts.Token).GetAwaiter().GetResult(); $all.Write($buf, 0, $r.Count) } until ($r.EndOfMessage)
    $a = $utf8.GetString($all.ToArray()) | ConvertFrom-Json
    if ($a.result.exceptionDetails) { throw "the page: $($a.result.exceptionDetails.exception.description)" }
    $a.result.result.value
  }
  catch { if ("$_" -like '*the page:*') { throw }; $script:why = "$_"; $null }      # no page yet, or it is just being closed
  finally { $ws.Dispose() }
}
function Press([string]$js) { $null = Ask "window.confirm = (m) => { window.asked = m; return true; }; ($js).click(); 1" }
function JobText { Ask "document.getElementById('job-log').innerText" }
# a job is over when its panel can be closed
function WaitJob([int]$sec) { $ok = WaitFor { Ask "!document.getElementById('job').hidden && !document.getElementById('job-close').hidden" } $sec; if (-not $ok) { '  BAD  the job did not end:' }; JobText | ForEach-Object { ($_ -split "`n") | ForEach-Object { "    $_" } }; if (-not $ok) { throw 'the job did not end' } }
# what there is to see when the page cannot be asked
function Lost {
  "running: $(Get-Process ALYMAN -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Id) '$($_.MainWindowTitle)' $($_.Path)" })"
  Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" | Where-Object CommandLine -notlike '*--type=*' | ForEach-Object { "  $($_.CommandLine)" }
  "port: $(Get-NetTCPConnection -LocalPort 9333 -ErrorAction SilentlyContinue | ForEach-Object { "$($_.LocalAddress) $($_.State)" })"
  try { (Invoke-WebRequest 'http://127.0.0.1:9333/json' -TimeoutSec 5).Content } catch { "$_" }
}
function Open([string]$path) { Start-Process $path; if (-not (WaitFor { Ask "!!document.querySelector('[data-page=pc]') && document.getElementById('ver').textContent.length > 1" } 90)) { Lost; throw "no page from ${path}: $why" } }
function Close([string]$path) { Running $path | Stop-Process -Force; $null = WaitFor { -not (Get-Process msedgewebview2 -ErrorAction SilentlyContinue) } 10; Get-Process msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
