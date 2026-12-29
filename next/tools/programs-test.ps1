# «برامج المحل», played through with the published exe on a real Windows: the page, a format after which programs of the
# shop are missing, one button that brings them back from their makers' own sites, and what has to be fetched by hand.
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
. "$PSScriptRoot/page.ps1"
$station = 'C:\pr' + [Guid]::NewGuid().ToString('N').Substring(0, 6); $app = "$station\ALYMAN.exe"; $null = New-Item -ItemType Directory $station
$memory = "$station\Tools\shop-programs.json"
function Tab { Press "document.querySelector('[data-page=pc]')"; Press "document.querySelector('.tabs[data-tabs=pc] [data-tab=programs]')"; Read-Rows }
function Read-Rows { if (-not (WaitFor { Ask "!document.getElementById('prog-refresh').disabled && document.querySelectorAll('#prog-list .row').length > 0" } 60)) { throw "no list: $(Ask "document.getElementById('prog-list').innerText")" } }
function Row([string]$id) { "$(Ask "(document.querySelector('#prog-list .row[data-id=""$id""]') || {}).innerText || ''")" }
function Chosen { "$(Ask "[...document.querySelectorAll('#prog-list input:checked')].map((c) => c.dataset.id).join(',')")" }
function Installed([string]$like) { @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -like $like }).Count -gt 0 }
$quiet = "document.getElementById('prog-notice').hidden"
try {
  [IO.File]::WriteAllText("$station\settings.json", '{ "autoHeal": false }', $utf8)
  Copy-Item $Exe $app
  '== a PC that was never formatted'
  Open $app
  Tab
  Check ((Ask "document.querySelectorAll('#prog-list .row[data-id]').length") -ge 25) 'every program of the catalogue is there'
  Check ((Row 'vc2015').Contains('منصّب') -and -not (Row 'vc2015').Contains('مش')) 'what is installed is seen'
  Check ((Row 'vc2005').Contains('ناقص')) 'what flashing tools need and is not there is seen'
  Check ((Chosen) -match 'vc2005' -and (Chosen) -notmatch 'anydesk|teamviewer|ultraviewer') "the basics are chosen, remote access is not: $(Chosen)"
  Check (Ask "document.getElementById('prog-had').hidden") 'nothing was there before'
  Check (WaitFor { Test-Path $memory } 20) 'it writes down what this Windows has'
  Start-Sleep 6; Check (Ask $quiet) 'the first page is quiet'
  Check ("$(Ask "new Promise((r) => { const w = window.chrome.webview, id = 99001; w.addEventListener('message', (e) => { if (e.data.id === id) r(e.data.ok + ' ' + e.data.error); }); w.postMessage({ id, cmd: 'job.start', args: { task: 'programs.install', arg: 'vc2005,https://example.com/x.exe', title: 'x' } }); })")".StartsWith('false')) 'only programs of the catalogue can be asked for'
  Close $app

  '== after a format'
  # the file as an earlier Windows left it: it comes back with the kit or the weekly copy
  $m = Get-Content $memory -Raw -Encoding utf8 | ConvertFrom-Json
  $m.Windows = '1234567890'
  $m.Now = @($m.Now) + @([pscustomobject]@{ Name = 'SumatraPDF'; Version = '3.5'; Publisher = 'Krzysztof Kowalczyk'; Site = '' }, [pscustomobject]@{ Name = 'Everything 1.4.1.1026 (x64)'; Version = '1.4.1.1026'; Publisher = 'voidtools'; Site = '' },
    [pscustomobject]@{ Name = 'Chimera Tool'; Version = '40.1'; Publisher = 'Chimera'; Site = 'https://chimera.example.com/' })
  [IO.File]::WriteAllText($memory, ($m | ConvertTo-Json -Depth 5), $utf8)
  Open $app
  Check (WaitFor { Ask "!$quiet && document.getElementById('prog-notice-text').textContent.includes('SumatraPDF')" } 30) 'the first page names what is missing'
  Press "document.getElementById('prog-notice-go')"; Read-Rows
  Check ((Row 'sumatra').Contains('كان عندك') -and (Row 'everything').Contains('كان عندك')) 'and so does the list'
  Check ((Chosen) -match 'sumatra' -and (Chosen) -match 'everything') "they are chosen: $(Chosen)"
  $text = "$(Ask "document.getElementById('prog-list').innerText")"
  Check ($text.Contains('بدها إيدك') -and $text.Contains('Chimera Tool') -and $text.Contains('chimera.example.com')) 'a box tool is named, with the site it wrote itself, and not fetched'

  '== one button'
  Ask "document.querySelectorAll('#prog-list input').forEach((c) => { c.checked = ['sumatra', 'everything', 'vc2005'].includes(c.dataset.id); c.dispatchEvent(new Event('change')); }); 1" | Out-Null
  Check ("$(Ask "document.getElementById('prog-install').textContent")".Contains('(3)')) 'the button says how many'
  Press "document.getElementById('prog-install')"
  $clock = [Diagnostics.Stopwatch]::StartNew(); WaitJob 400; 'installing took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Check ((JobText).Contains('Krzysztof Kowalczyk') -and (JobText).Contains('انتهت المهمة بنجاح')) 'the job says whose signature it checked, and ends well'
  Check ((Installed 'SumatraPDF*') -and (Installed 'Everything*') -and (Installed 'Microsoft Visual C++ 2005*')) 'Windows has them'
  Read-Rows
  Check (WaitFor { (Row 'sumatra').Contains('منصّب') -and (Row 'everything').Contains('منصّب') -and (Row 'vc2005').Contains('منصّب') } 30) 'the list shows it by itself'
  Check (-not (Get-ChildItem $env:ProgramData -Directory -Filter 'ALYMAN-Setup-*')) 'no installer is left behind'
  Check (WaitFor { Ask "!$quiet && document.getElementById('prog-notice-text').textContent.includes('Chimera')" } 20) 'what is still missing is still said'
  if ($Shot) {
    Ask "document.getElementById('job').hidden = true; document.querySelector('.tabs[data-tabs=pc]').scrollIntoView(); 1" | Out-Null; Start-Sleep 1
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $r = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($r.Width, $r.Height)
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
  }
  Press "document.getElementById('prog-forget')"
  Check (WaitFor { Ask "$quiet && document.getElementById('prog-had').hidden" } 20) 'the rest is not wanted: quiet'
  Close $app; Open $app; Start-Sleep 8
  Check (Ask $quiet) 'and it stays quiet after a start'
  Close $app
}
finally {
  Get-Process ALYMAN, msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Remove-Item $policy -Recurse -Force
  if (Test-Path "$station\logs\*.log") { 'log:'; Get-Content "$station\logs\*.log" -Encoding utf8 | Select-String 'خطأ|ERROR|WARN|تحذير' | Select-Object -First 30 }
}
if ($bad.Count) { throw "the shop's programs: $($bad -join '; ')" }
'the shop has its programs back'
