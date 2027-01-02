# «برامج المحل», played through with the published exe on a real Windows: the page, a format after which programs of the
# shop are missing, one button that brings them back from their makers' own sites, and what has to be fetched by hand.
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
. "$PSScriptRoot/page.ps1"
$station = 'C:\pr' + [Guid]::NewGuid().ToString('N').Substring(0, 6); $app = "$station\ALYMAN.exe"; $null = New-Item -ItemType Directory $station
$memory = "$station\Tools\shop-programs.json"
function Tab { Press "document.querySelector('[data-page=setup]')"; Press "document.querySelector('.tabs[data-tabs=setup] [data-tab=programs]')"; Read-Rows }
function Read-Rows { if (-not (WaitFor { Ask "!document.getElementById('prog-refresh').disabled && document.querySelectorAll('#prog-list .row').length > 0" } 60)) { throw "no list: $(Ask "document.getElementById('prog-list').innerText")" } }
function Row([string]$id) { "$(Ask "([...document.querySelectorAll('#prog-list .row')].find((r) => r.dataset.id === '$id') || {}).innerText || ''")" }
function Chosen { "$(Ask "[...document.querySelectorAll('#prog-list input:checked')].map((c) => c.dataset.id).join(',')")" }
function Installed([string]$like) { @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -like $like }).Count -gt 0 }
function Run([string]$exe, [string]$with) { $r = Start-Process $exe -ArgumentList $with -Wait -PassThru; "  $(Split-Path $exe -Leaf) $with ended with $($r.ExitCode)" }
$quiet = "document.getElementById('prog-notice').hidden"
try {
  [IO.File]::WriteAllText("$station\settings.json", '{ "autoHeal": false }', $utf8)
  Copy-Item $Exe $app
  '== the PC: an old Visual C++ and none from 2005, as many a shop has'
  & "$PSScriptRoot/programs-remove.ps1" -Ids 'vc2015'
  $old = Join-Path $env:RUNNER_TEMP 'old-vc.exe'      # Microsoft's own copy of an earlier version, by the fingerprint its list gives
  $sha = '1AD7988C17663CC742B01BEF1A6DF2ED1741173009579AD50A94434E54F56073'
  Invoke-WebRequest "https://download.visualstudio.microsoft.com/download/pr/6ba404bb-6312-403e-83be-04b062914c98/$sha/VC_redist.x64.exe" -OutFile $old -MaximumRetryCount 3 -RetryIntervalSec 5
  if ((Get-FileHash $old).Hash -ne $sha) { throw 'not the file that was examined' }
  Run $old '/quiet /install /norestart'

  '== a PC that was never formatted'
  Open $app
  Tab
  Check ((Ask "document.querySelectorAll('#prog-list .row[data-id]').length") -ge 25) 'every program of the catalogue is there'
  Check ((Row 'net10').Contains('منصّب 10.0.') -and -not (Row 'net10').Contains('مش')) "what is installed is seen: $((Row 'net10') -replace '\s+', ' ')"
  Check ((Row 'vc2015').Contains('ناقص')) "one half of it is not enough: $((Row 'vc2015') -replace '\s+', ' ')"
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

  '== a tool is added whose icon was installed for all users'
  $null = New-Item -ItemType Directory "$station\DFT"; Copy-Item "$env:SystemRoot\System32\charmap.exe" "$station\DFT\DFTPRO.exe"
  $icon = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'DFTPRO.lnk'
  $link = (New-Object -ComObject WScript.Shell).CreateShortcut($icon); $link.TargetPath = "$station\DFT\DFTPRO.exe"; $link.Save()
  # and one set up by Windows Installer: its icon names a product, not a file
  $msi = Join-Path $env:RUNNER_TEMP 'box.msi'
  [IO.File]::WriteAllText("$env:RUNNER_TEMP\box.wxs", @"
<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi"><Product Id="*" Name="Box Tool" Language="1033" Version="1.0.0" Manufacturer="Test" UpgradeCode="6B0C1F0E-7C0B-4F0A-9E53-0E5D4C1A7A11">
  <Package InstallerVersion="500" Compressed="yes" InstallScope="perMachine" /><Media Id="1" Cabinet="a.cab" EmbedCab="yes" /><Icon Id="box.exe" SourceFile="$station\DFT\DFTPRO.exe" />
  <Directory Id="TARGETDIR" Name="SourceDir"><Directory Id="DesktopFolder" /><Directory Id="ProgramFilesFolder"><Directory Id="Box" Name="Box Tool">
    <Component Id="C" Guid="0B4B8F37-6E3C-4C0E-8C29-5B0A3B7C2D42"><File Id="F" Name="BoxTool.exe" Source="$station\DFT\DFTPRO.exe" KeyPath="yes"><Shortcut Id="S" Directory="DesktopFolder" Name="Box Tool" Icon="box.exe" Advertise="yes" /></File></Component>
  </Directory></Directory></Directory><Feature Id="Main" Level="1"><ComponentRef Id="C" /></Feature></Product></Wix>
"@, $utf8)
  & "$env:WIX\bin\candle.exe" -nologo -o "$env:RUNNER_TEMP\box.wixobj" "$env:RUNNER_TEMP\box.wxs"; & "$env:WIX\bin\light.exe" -nologo -sval -o $msi "$env:RUNNER_TEMP\box.wixobj"
  Run msiexec.exe "/i `"$msi`" /qn"
  Add-Type 'using System; using System.Runtime.InteropServices; public static class Msi {
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiGetShortcutTargetW(string s, [Out] char[] p, [Out] char[] f, [Out] char[] c);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern int MsiGetComponentPathW(char[] p, char[] c, [Out] char[] path, ref int n);
    public static string Ask(string s) { char[] p = new char[39], f = new char[39], c = new char[39], o = new char[1024]; int n = 1024; uint r = MsiGetShortcutTargetW(s, p, f, c); int k = MsiGetComponentPathW(p, c, o, ref n); return r + " " + new string(p) + " " + new string(f) + " " + new string(c) + " " + k + " " + n + " " + new string(o, 0, Math.Min(n, 200)); }
    public static string Else() { string r = null; var t = new System.Threading.Thread(() => r = Ask(Lnk)); t.SetApartmentState(System.Threading.ApartmentState.MTA); t.Start(); t.Join(); return r; } public static string Lnk; }'
  foreach ($d in 'CommonDesktopDirectory', 'Desktop') { Get-ChildItem ([Environment]::GetFolderPath($d)) -Filter *.lnk | ForEach-Object {
    "  $($_.FullName): $((New-Object -ComObject WScript.Shell).CreateShortcut($_.FullName).TargetPath)"; if ($_.Name -like 'Box*') { [Msi]::Lnk = $_.FullName; "  STA: $([Msi]::Ask($_.FullName) -replace "`0", '')"; "  MTA: $([Msi]::Else() -replace "`0", '')" } } }
  "  set up: $(Test-Path "${env:ProgramFiles(x86)}\Box Tool\BoxTool.exe")"
  Press "document.querySelector('[data-page=home]')"; Press "document.getElementById('tool-add')"
  $it = "[...document.querySelectorAll('.desk button')].find((b) => b.innerText.includes('DFTPRO'))"
  Check (WaitFor { Ask "!!$it" } 20) "its icon is offered, among: $((Ask "document.getElementById('tool-edit').innerText") -replace '\s+', ' ')"
  $box = Ask "([...document.querySelectorAll('.desk button')].find((b) => b.innerText.includes('Box Tool')) || {}).title || ''"
  Check ($box -eq "${env:ProgramFiles(x86)}\Box Tool\BoxTool.exe") "the program behind an icon of Windows Installer is known: $box"
  Run msiexec.exe "/x `"$msi`" /qn"
  Press $it; Press "document.querySelector('.tool-form .primary')"
  Check (WaitFor { Ask "document.getElementById('tool-list').innerText.includes('DFTPRO')" } 10) 'one press puts it on the list'
  Check ((Get-Content "$station\Tools\shop-tools.json" -Raw -Encoding utf8 | ConvertFrom-Json).Tools.Path -contains "$station\DFT\DFTPRO.exe") 'with the program behind the icon'
  Press "document.getElementById('tool-add')"
  Check (WaitFor { Ask "!document.getElementById('tool-edit').hidden && !$it" } 10) 'and it is not offered again'
  Tab

  '== a flashing tool is open'
  # opened by the technician, not through ALYMAN; it only has to be on the list
  [IO.File]::WriteAllText("$station\Tools\shop-tools.json", '{ "Version": 1, "Tools": [ { "Id": "t1", "Name": "Flash Tool", "Path": "C:\\Windows\\System32\\charmap.exe", "Families": [ "All" ] } ] }', $utf8)
  $tool = Start-Process charmap.exe -PassThru
  Press "document.getElementById('prog-install')"
  Check (WaitFor { (JobText).Contains('سكّر Flash Tool') } 20) 'nothing is installed while it runs'
  Check ("$(Ask 'window.asked')".Contains('جوال عم يتفلّش')) 'and the question before warns of it'
  $tool | Stop-Process; Start-Sleep 1

  '== one button'
  Ask "document.querySelectorAll('#prog-list input').forEach((c) => { c.checked = ['sumatra', 'everything', 'vc2005', 'vc2015'].includes(c.dataset.id); c.dispatchEvent(new Event('change')); }); 1" | Out-Null
  Check ("$(Ask "document.getElementById('prog-install').textContent")".Contains('(4)')) 'the button says how many'
  $me = (Running $app).Id
  Press "document.getElementById('prog-install')"
  $clock = [Diagnostics.Stopwatch]::StartNew(); WaitJob 400; 'installing took {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Check ((JobText).Contains('Krzysztof Kowalczyk') -and (JobText).Contains('انتهت المهمة بنجاح')) 'the job says whose signature it checked, and ends well'
  Check ((Installed 'SumatraPDF*') -and (Installed 'Everything*') -and (Installed 'Microsoft Visual C++ 2005*')) 'Windows has them'
  Check ((Running $app).Id -eq $me) 'and ALYMAN itself was not closed by any of them'
  Read-Rows
  Check (WaitFor { (Row 'sumatra').Contains('منصّب') -and (Row 'everything').Contains('منصّب') -and (Row 'vc2005').Contains('منصّب') -and (Row 'vc2015').Contains('منصّب 14.') } 30) 'the list shows it by itself'
  Check (-not (Get-ChildItem $env:ProgramData -Directory -Filter 'ALYMAN-Setup-*')) 'no installer is left behind'
  Check (WaitFor { Ask "!$quiet && document.getElementById('prog-notice-text').textContent.includes('Chimera')" } 20) 'what is still missing is still said'
  if ($Shot) {
    Ask "document.getElementById('job').hidden = true; document.querySelector('.tabs[data-tabs=setup]').scrollIntoView(); 1" | Out-Null; Start-Sleep 1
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
