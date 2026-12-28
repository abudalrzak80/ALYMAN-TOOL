# A format, played through with the published exe on a real Windows: the check of the PC, the kit on another drive, what
# lies on that drive held against the originals by something other than ALYMAN, a kit that got damaged, and then the
# "new" Windows: the exe started from the kit puts the shop back and hands over to the copy on C:. The page is used as
# the technician uses it: its own buttons, over the browser's debugging port.
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
$name = 'kt' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$station = "C:\$name-shop"; $own = "C:\$name-files"; $vhd = "C:\$name.vhdx"; $drive = 'K:\'
$desktop = [Environment]::GetFolderPath('Desktop'); $mark = Join-Path $desktop "$name.txt"
$bad = [Collections.Generic.List[string]]::new()
function Check([bool]$ok, [string]$what) { if ($ok) { "  ok   $what" } else { "  BAD  $what"; $bad.Add($what) } }
function WaitFor([scriptblock]$ok, [int]$sec) { $c = [Diagnostics.Stopwatch]::StartNew(); while ($c.Elapsed.TotalSeconds -lt $sec) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 400 }; $false }
function Running([string]$path) { @(Get-Process ALYMAN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $path }) }

# the page's debugging port, on this build machine only: an elevated program takes it from the machine's policy
$port = '--remote-debugging-port=9333 --remote-allow-origins=*'
# where the desktop's icons of ALYMAN lead
function Links { $sh = New-Object -ComObject WScript.Shell; @(Get-ChildItem $desktop -Filter *.lnk | ForEach-Object { $sh.CreateShortcut($_.FullName).TargetPath } | Where-Object { $_ -like '*ALYMAN*' }) }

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

try {
  # the shop's PC: its station, files of the technician, and a drive of its own for the kit
  New-Item -ItemType Directory $station, "$station\Drivers\Mine\deep", "$station\Jobs", "$station\MyOwnFolder", "$own\sub" | Out-Null
  $app = Join-Path $station 'ALYMAN.exe'; Copy-Item $Exe $app
  [IO.File]::WriteAllText("$station\settings.json", '{ "autoHeal": false }', $utf8)
  [IO.File]::WriteAllText("$station\Jobs\note.txt", 'the shop''s work', $utf8)
  [IO.File]::WriteAllText("$station\MyOwnFolder\x.txt", 'put here by hand', $utf8)
  $bytes = [byte[]]::new(7MB + 13); [Random]::new(5).NextBytes($bytes); [IO.File]::WriteAllBytes("$own\sub\روم سامسونج.bin", $bytes)
  [IO.File]::WriteAllText($mark, 'from the old desktop', $utf8)
  @"
create vdisk file="$vhd" maximum=24000 type=expandable
select vdisk file="$vhd"
attach vdisk
create partition primary
format fs=exfat quick label=KITTEST
assign letter=K
"@ | Set-Content "$env:RUNNER_TEMP\dp.txt" -Encoding ascii
  diskpart /s "$env:RUNNER_TEMP\dp.txt" | Out-Host
  if (-not (Test-Path $drive)) { throw 'the test drive is not there' }

  '== the check of the PC'
  Open $app
  Press "document.querySelector('[data-page=pc]')"
  Press "document.querySelector('[data-tab=format]')"
  Check (WaitFor { (Ask "document.querySelectorAll('#fmt-rows .row').length") -ge 6 } 90) 'the check of the PC answers'
  Ask "document.getElementById('fmt-verdict').innerText + '\n' + document.getElementById('fmt-rows').innerText + '\n' + document.getElementById('fmt-map').innerText"
  Check ((Ask "document.querySelectorAll('#fmt-steps li').length") -ge 12) 'the steps are there'
  $clock = [Diagnostics.Stopwatch]::StartNew()
  Check (WaitFor { (Ask "document.querySelectorAll('#fmt-files input').length") -gt 0 } 600) 'the technician''s folders are listed'
  Check (-not (Ask "document.getElementById('fmt-files').innerText.includes('[object')")) 'each by its name'
  'the look at C: took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Ask "document.getElementById('fmt-files').innerText"
  if ($Shot) {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
  }

  '== the kit'
  schtasks /Create /TN 'ALYMAN TOOL' /TR "$app --tray" /SC ONLOGON /F | Out-Host       # it starts with Windows, as the shop's does
  # of the build machine's own folders only what this test put there
  $n = Ask "(() => { let n = 0; for (const i of document.querySelectorAll('#fmt-files input')) { const t = i.closest('.row').innerText; const on = t.includes('$name-files') || t.includes($(ConvertTo-Json $desktop)); if (i.checked !== on) i.click(); if (on) n++; } return n; })()"
  Check ($n -eq 2) "two folders chosen ($n)"
  Press "[...document.querySelectorAll('#kit-list .row')].find((r) => r.innerText.includes('KITTEST')).querySelector('button')"
  "asked: $(Ask 'window.asked')"
  $clock.Restart(); WaitJob 400; 'the kit took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Check ((JobText).Contains('✔ الحقيبة كاملة وانفحصت')) 'the kit is whole'
  $kit = @(Get-ChildItem $drive -Directory -Filter 'ALYMAN-Kit_*')[0].FullName
  "$kit"; Get-ChildItem $kit | ForEach-Object { "    $($_.Name)" }

  # held against the originals without ALYMAN's help
  $list = @(Get-Content "$kit\kit-files.txt" -Encoding utf8 | Where-Object { $_ -notlike '#*' } | ForEach-Object { $p = $_ -split "`t"; [pscustomobject]@{ Sha = $p[0]; Bytes = [long]$p[1]; Path = $p[2] } })
  $there = @(Get-ChildItem $kit -Recurse -File -Force | Where-Object Name -notin 'kit-files.txt', 'kit.json')
  Check ($list.Count -eq $there.Count -and $list.Count -gt 5) "the list names every file: $($list.Count) of $($there.Count)"
  $wrong = @($list | Where-Object { (Get-FileHash -LiteralPath (Join-Path $kit $_.Path) -Algorithm SHA256).Hash -ne $_.Sha })
  Check ($wrong.Count -eq 0) "every fingerprint is right: $($wrong.Path)"
  function Same([string]$a, [string]$b) { (Test-Path -LiteralPath $b) -and (Get-FileHash -LiteralPath $a).Hash -eq (Get-FileHash -LiteralPath $b).Hash }
  Check (Same $app "$kit\ALYMAN.exe") 'the program'
  Check (Same "$station\MyOwnFolder\x.txt" "$kit\MyOwnFolder\x.txt") 'a folder the technician put in the station'
  Check (Same "$own\sub\روم سامسونج.bin" "$kit\Files\C\$name-files\sub\روم سامسونج.bin") 'a folder from C:\'
  Check (Same $mark "$kit\Files\Desktop\$name.txt") 'the desktop'
  $drivers = @(Get-ChildItem "$kit\DriverBackup" -Recurse -Filter *.inf -ErrorAction SilentlyContinue).Count
  "drivers: $drivers of $(@(Get-ChildItem "$env:windir\INF\oem*.inf").Count); for the setup: $(@(Get-ChildItem "$kit\Setup-Drivers" -Recurse -Filter *.inf -ErrorAction SilentlyContinue).FullName -join ', ')"
  Get-Content "$kit\Disk-Map.txt" -Encoding utf8
  $json = Get-Content "$kit\kit.json" -Raw -Encoding utf8 | ConvertFrom-Json
  Check ($json.complete -and $json.files -eq $list.Count -and $json.version -eq 2) 'kit.json says so too'
  Check (-not ($json.PSObject.Properties.Name -match 'key|password')) 'no key in it'

  '== a kit that got damaged'
  $check = "[...document.querySelectorAll('#kit-made .row')].find((r) => r.innerText.includes('ALYMAN-Kit_')).querySelector('button')"
  Check (WaitFor { Ask "!!document.querySelector('#kit-made button')" } 600) 'the page lists the kit'
  Press $check; WaitJob 200
  Check ((JobText).Contains('✔ الحقيبة سليمة')) 'checked again: whole'
  $victim = "$kit\Files\C\$name-files\sub\روم سامسونج.bin"; $date = (Get-Item -LiteralPath $victim).LastWriteTimeUtc
  $f = [IO.File]::Open($victim, 'Open', 'ReadWrite'); $f.Position = 5MB; $was = $f.ReadByte(); $f.Position = 5MB; $f.WriteByte($was -bxor 1); $f.Dispose(); [IO.File]::SetLastWriteTimeUtc($victim, $date)
  Press $check; WaitJob 200
  Check ((JobText).Contains('خربان') -and (JobText).Contains('لا تعتمد')) 'one wrong bit is found'
  $f = [IO.File]::Open($victim, 'Open', 'ReadWrite'); $f.Position = 5MB; $f.WriteByte($was); $f.Dispose(); [IO.File]::SetLastWriteTimeUtc($victim, $date)
  Close $app

  '== the new Windows'
  # another install of Windows (its own number differs), nothing of the technician's on it, something at the place of the station
  Check (@(Links).Count -eq 1 -and @(Links)[0] -eq $app) "one icon of ALYMAN on the desktop: $(Links)"
  Remove-Item $station, $own, $mark, (Join-Path $desktop 'ALYMAN TOOL.lnk') -Recurse -Force
  Remove-Item "$env:LOCALAPPDATA\ALYMAN\desktop-shortcut.txt" -Force
  schtasks /Delete /TN 'ALYMAN TOOL' /F | Out-Host
  Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Cryptography' MachineGuid ([Guid]::NewGuid().ToString())
  New-Item -ItemType Directory 'C:\ALYMAN' -Force | Out-Null
  [IO.File]::WriteAllText('C:\ALYMAN\settings.json', '{ "autoHeal": true }', $utf8)
  # the kit comes from Windows 10, as the shop's will
  $text = [IO.File]::ReadAllText("$kit\kit.json"); [IO.File]::WriteAllText("$kit\kit.json", ($text -replace '"build": \d+', '"build": 19044'), $utf8)
  Open "$kit\ALYMAN.exe"
  Check (WaitFor { Ask "!document.getElementById('kit-banner').hidden" } 30) 'the exe in the kit offers to set up the shop'
  Check (@(Links).Count -eq 0) "the copy in the kit puts no icon on the desktop: $(Links)"
  Press "document.getElementById('kit-restore')"
  $clock.Restart(); WaitJob 900; 'setting up took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Check ((JobText).Contains('المحل تركّب على')) 'the shop is set up'
  Check (Same "$kit\ALYMAN.exe" 'C:\ALYMAN\ALYMAN.exe') 'the program is in its place'
  Check (([IO.File]::ReadAllText('C:\ALYMAN\settings.json')) -match 'false') 'its settings are the kit''s'
  Check (@(Get-ChildItem 'C:\ALYMAN\Backups' -Directory -Filter 'BeforeKit-*' | Get-ChildItem -Recurse -Filter settings.json).Count -eq 1) 'and the ones that were there are kept'
  Check ([IO.File]::ReadAllText('C:\ALYMAN\Jobs\note.txt') -eq 'the shop''s work' -and (Test-Path 'C:\ALYMAN\MyOwnFolder\x.txt')) 'the shop''s work is back'
  Check (-not (Test-Path 'C:\ALYMAN\Files')) 'the technician''s files are not in it twice'
  Check ((Test-Path $mark) -and [IO.File]::ReadAllText($mark) -eq 'from the old desktop') 'the desktop is back'
  Check ((Test-Path -LiteralPath "$own\sub\روم سامسونج.bin") -and [Linq.Enumerable]::SequenceEqual($bytes, [IO.File]::ReadAllBytes("$own\sub\روم سامسونج.bin"))) 'the folder at C:\ is back, bit for bit'
  Check (Ask "document.getElementById('kit-banner').hidden") 'it is not offered again'

  Press "[...document.querySelectorAll('#job-links button')].find((b) => b.innerText.includes('مكانه الجديد'))"
  Check (WaitFor { (Running 'C:\ALYMAN\ALYMAN.exe').Count -eq 1 -and (Running "$kit\ALYMAN.exe").Count -eq 0 } 60) 'the program on C: took over, the one on the kit is closed'
  Check (WaitFor { Ask "document.getElementById('ver').textContent.length > 1" } 90) 'and its page opens'
  Start-Sleep 2
  Check (Ask "document.getElementById('kit-banner').hidden") 'the shop is set up there: no offer'
  Check (WaitFor { @(Links).Count -eq 1 -and @(Links)[0] -eq 'C:\ALYMAN\ALYMAN.exe' } 20) "one icon on the desktop, and it opens the program on C: $(Links)"
  Check (([xml](schtasks /Query /TN 'ALYMAN TOOL' /XML | Out-String)).Task.Actions.Exec.Command.Trim('"') -eq 'C:\ALYMAN\ALYMAN.exe') 'it starts with Windows, from C:'
  Close 'C:\ALYMAN\ALYMAN.exe'
}
finally {
  Get-Process ALYMAN, msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Remove-Item $policy -Recurse -Force
  foreach ($dir in "$station\logs", "$kit\logs", 'C:\ALYMAN\logs') { if (Test-Path "$dir\*.log") { "log in ${dir}:"; Get-Content "$dir\*.log" -Encoding utf8 | Select-String 'خطأ|ERROR|WARN|تحذير' | Select-Object -First 30 } }
  if (Test-Path $vhd) { "select vdisk file=`"$vhd`"`ndetach vdisk" | Set-Content "$env:RUNNER_TEMP\dp.txt" -Encoding ascii; diskpart /s "$env:RUNNER_TEMP\dp.txt" | Out-Null }
}
if ($bad.Count) { throw "the format: $($bad -join '; ')" }
'the shop went into the kit and came back whole'
