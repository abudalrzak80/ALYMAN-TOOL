# The weekly copy of the shop, played through with the published exe on a real Windows: a disk is chosen on the page, the
# copy held against the originals by something other than ALYMAN, a second one that keeps what it replaces, a file that
# rots on the disk, a week that goes by (the copy is made by itself, the disk on another letter), a new empty station that
# gets everything back, and a disk that is not there.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
. "$PSScriptRoot/page.ps1"
$name = 'bt' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$station = "C:\$name-shop"; $next = "C:\$name-next"; $vhd = "C:\$name.vhdx"
function Disk([string[]]$lines) { $lines -join "`n" | Set-Content "$env:RUNNER_TEMP\dp.txt" -Encoding ascii; diskpart /s "$env:RUNNER_TEMP\dp.txt" | Out-Host }
function Put([string]$path, [string]$text) { $null = New-Item -ItemType Directory (Split-Path $path) -Force; [IO.File]::WriteAllText($path, $text, $utf8) }
function List([string]$copy) { @(Get-Content "$copy\backup-files.txt" -Encoding utf8 | Where-Object { $_ -notlike '#*' } | ForEach-Object { $p = $_ -split "`t"; [pscustomobject]@{ Sha = $p[0]; Bytes = [long]$p[1]; Path = $p[3] } }) }
# every file of the copy by another program's own reading: what the list says is there, nothing else is, and each is right
function Whole([string]$copy, [string]$what) {
  $list = List $copy; $there = @(Get-ChildItem "$copy\Data" -Recurse -File -Force)
  Check ($list.Count -eq $there.Count -and $list.Count -gt 5) "${what}: the list names every file ($($list.Count) of $($there.Count))"
  $wrong = @($list | Where-Object { (Get-FileHash -LiteralPath "$copy\Data\$($_.Path)" -Algorithm SHA256).Hash -ne $_.Sha })
  Check ($wrong.Count -eq 0) "${what}: every fingerprint is right $($wrong.Path)"
}
function Backup { Press "document.querySelector('[data-page=backup]')"; Press "document.getElementById('bk-refresh')"; if (-not (WaitFor { Ask "!document.getElementById('bk-refresh').disabled && !!document.querySelector('#bk-state h2')" } 60)) { throw 'the page of the copy does not answer' } }
function State { Ask "document.getElementById('bk-state').innerText" }
function Run { Press "document.getElementById('bk-run')"; WaitJob 200 }

try {
  $app = "$station\ALYMAN.exe"
  Put "$station\settings.json" '{ "autoHeal": false }'
  Put "$station\Jobs\visits.json" '{"Version":1,"Visits":[{"Id":"abc123def456","Start":"2026-12-20T10:00:00","Last":"2026-12-20T10:30:00","Model":"SM-A546E","Brand":"Samsung","Modes":["MTP"],"Done":[],"Keys":["VID_04E8&PID_6860"],"Open":false,"Customer":"زبون تجربة","Work":"شاشة","Price":"500"}]}'
  Put "$station\Drivers\Mine\deep\تعريف.inf" 'version one'
  Put "$station\MyOwnFolder\x.txt" 'put here by hand'
  Put "$station\MyOwnFolder\gone.txt" 'soon gone'
  Put "$station\Tools\update-private-key.pem" 'never leaves the shop'
  $bytes = [byte[]]::new(9MB + 13); [Random]::new(5).NextBytes($bytes); $null = New-Item -ItemType Directory "$station\Reports" -Force; [IO.File]::WriteAllBytes("$station\Reports\big.bin", $bytes)
  Copy-Item $Exe $app
  Disk "create vdisk file=`"$vhd`" maximum=4000 type=expandable", "select vdisk file=`"$vhd`"", 'attach vdisk', 'create partition primary', 'format fs=exfat quick label=WEEKLY', 'assign letter=K'
  if (-not (Test-Path 'K:\')) { throw 'the test drive is not there' }

  '== a disk is chosen'
  Open $app
  Check (WaitFor { Ask "!document.getElementById('bk-notice').hidden" } 30) 'the first page says that there is no copy'
  Backup
  State
  Ask "document.getElementById('bk-disks').innerText"
  Check ((State).Contains('ما إلها نسخة') -and (Ask "document.getElementById('bk-run').disabled")) 'no copy yet, and nothing to press before a disk is chosen'
  Check (-not (Ask "[...document.querySelectorAll('#bk-disks .row')].some((r) => r.innerText.includes('(C:)') && r.querySelector('button'))")) 'the disk of Windows is not offered'
  Press "[...document.querySelectorAll('#bk-disks .row')].find((r) => r.innerText.includes('WEEKLY')).querySelector('button')"
  "asked: $(Ask 'window.asked')"
  WaitJob 200
  Check ((JobText).Contains('✔ بالنسخة')) 'the first copy is whole'
  $copy = @(Get-ChildItem 'K:\' -Directory -Filter 'ALYMAN-Backup_*')[0].FullName
  "$copy"; Get-ChildItem $copy | ForEach-Object { "    $($_.Name)" }
  Whole $copy 'the first copy'
  foreach ($f in 'Drivers\Mine\deep\تعريف.inf', 'MyOwnFolder\x.txt', 'Reports\big.bin') { Check ((Get-FileHash -LiteralPath "$station\$f").Hash -eq (Get-FileHash -LiteralPath "$copy\Data\$f").Hash) "the same as the original: $f" }
  Check ([IO.File]::ReadAllText("$copy\Data\Jobs\visits.json").Contains('زبون تجربة') -or [IO.File]::ReadAllText("$copy\Data\Jobs\visits.json").Contains('\u0632')) 'the customers'' log'
  Check (@(Get-ChildItem $copy -Recurse -File | Where-Object { $_.Name -like '*private-key*' -or $_.Name -like 'ALYMAN.exe*' -or $_.Name -like '*.log' }).Count -eq 0) 'no key, no program, no logs in it'
  Backup; State
  Check ((State).Contains('محميّة')) 'the page says so'
  Check (Ask "document.getElementById('bk-notice').hidden") 'and the first page is quiet again'

  '== the next one'
  Put "$station\Drivers\Mine\deep\تعريف.inf" 'version two'
  Put "$station\Drivers\New\n.inf" 'new'
  Remove-Item "$station\MyOwnFolder\gone.txt"
  $untouched = (Get-Item "$copy\Data\Reports\big.bin").CreationTimeUtc
  Run
  Whole $copy 'the second copy'
  Check ([IO.File]::ReadAllText("$copy\Data\Drivers\Mine\deep\تعريف.inf") -eq 'version two' -and (Test-Path "$copy\Data\Drivers\New\n.inf") -and -not (Test-Path "$copy\Data\MyOwnFolder\gone.txt")) 'it is the shop as it is now'
  Check ((Get-Item "$copy\Data\Reports\big.bin").CreationTimeUtc -eq $untouched) 'what did not change was not written again'
  $old = @(Get-ChildItem "$copy\Old" -Recurse -File)
  $old | ForEach-Object { "    $($_.FullName)" }
  Check (@($old | Where-Object { $_.Name -eq 'تعريف.inf' -and [IO.File]::ReadAllText($_.FullName) -eq 'version one' }).Count -eq 1 -and @($old | Where-Object Name -eq 'gone.txt').Count -eq 1) 'what it replaced and dropped is kept'

  '== a file rots on the disk'
  $victim = "$copy\Data\Reports\big.bin"; $date = (Get-Item $victim).LastWriteTimeUtc
  $f = [IO.File]::Open($victim, 'Open', 'ReadWrite'); $f.Position = 5MB; $was = $f.ReadByte(); $f.Position = 5MB; $f.WriteByte($was -bxor 1); $f.Dispose(); [IO.File]::SetLastWriteTimeUtc($victim, $date)
  $check = "[...document.querySelectorAll('#bk-copies .row')].find((r) => r.innerText.includes('ALYMAN-Backup_')).querySelectorAll('button')[0]"
  Backup; Press $check; WaitJob 200
  Check ((JobText).Contains('big.bin') -and (JobText).Contains('خربان')) 'one wrong bit is found'
  Run
  Check ((JobText).Contains('كان خربان')) 'and written again'
  Whole $copy 'after that'
  Backup; Press $check; WaitJob 200
  Check ((JobText).Contains('كلهم سليمين')) 'checked again: whole'
  Close $app

  '== a week goes by, and the disk gets another letter'
  $s = Get-Content "$station\settings.json" -Raw | ConvertFrom-Json
  Check ($s.weekly.on -and $s.weekly.problem -eq '') 'the settings know the disk'
  $s.weekly.at = [DateTime]::UtcNow.AddDays(-8).ToString('o'); $s | ConvertTo-Json -Depth 5 | Set-Content "$station\settings.json" -Encoding utf8
  Put "$station\MyOwnFolder\of-this-week.txt" 'by itself'
  Disk "select vdisk file=`"$vhd`"", 'select partition 1', 'remove letter=K', 'assign letter=M'
  $copy = 'M' + $copy.Substring(1)
  Check ((Test-Path $copy) -and -not (Test-Path 'K:\')) 'the disk is M: now'
  $clock = [Diagnostics.Stopwatch]::StartNew()
  Start-Process $app '--tray'
  Check (WaitFor { try { ([DateTime](Get-Content "$station\settings.json" -Raw | ConvertFrom-Json).weekly.at).ToUniversalTime() -gt [DateTime]::UtcNow.AddHours(-1) } catch { $false } } 480) 'the copy was made by itself, beside the clock'
  'it came after {0:N0} s' -f $clock.Elapsed.TotalSeconds
  Check ((Test-Path "$copy\Data\MyOwnFolder\of-this-week.txt") -and [IO.File]::ReadAllText("$copy\Data\MyOwnFolder\of-this-week.txt") -eq 'by itself') 'with what is new'
  Whole $copy 'the one by itself'
  Get-Content "$station\logs\*.log" -Encoding utf8 | Select-String 'نسخة المحل' | Select-Object -Last 12 | ForEach-Object { "    $_" }
  Close $app

  '== the disk of the shop died: a new station, and the copy'
  $app = "$next\ALYMAN.exe"; $null = New-Item -ItemType Directory $next; Copy-Item $Exe $app
  Put "$next\MyOwnFolder\x.txt" 'something else was here'
  Open $app; Backup
  Ask "document.getElementById('bk-copies').innerText"
  Press "[...document.querySelectorAll('#bk-copies .row')].find((r) => r.innerText.includes('ALYMAN-Backup_')).querySelectorAll('button')[1]"
  "asked: $(Ask 'window.asked')"
  WaitJob 200
  Check ((JobText).Contains('✔ بيانات المحل رجعت')) 'the shop is back'
  foreach ($f in List $copy | Where-Object Path -notlike 'settings.json' | Where-Object Path -notlike 'Backups\*' | Where-Object Path -notlike 'Jobs\*' | Where-Object Path -notlike '*.json') { if (-not ((Test-Path -LiteralPath "$next\$($f.Path)") -and (Get-FileHash -LiteralPath "$next\$($f.Path)").Hash -eq $f.Sha)) { Check $false "came back: $($f.Path)" } }
  Check (@(Get-ChildItem "$next\Backups" -Directory -Filter 'BeforeReturn-*' | Get-ChildItem -Recurse -Filter x.txt).Count -eq 1) 'what was there and differed is kept'
  Press "document.querySelector('[data-page=jobs]')"
  Press "(document.getElementById('jobs-from').value = '2026-12-01', document.getElementById('jobs-from').dispatchEvent(new Event('change')), document.getElementById('jobs-from'))"
  Check (WaitFor { Ask "document.getElementById('jobs-list').innerText.includes('SM-A546E')" } 20) 'the customers'' log shows its visit'
  Backup; State
  Check ((State).Contains('WEEKLY')) 'and the weekly copy goes on with the same disk'

  '== the disk is not there'
  Disk "select vdisk file=`"$vhd`"", 'detach vdisk'
  Backup; State
  Check ((State).Contains('مش موصول') -and (Ask "document.getElementById('bk-run').disabled")) 'the page says that the disk is not connected'
  Close $app
}
finally {
  Get-Process ALYMAN, msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Remove-Item $policy -Recurse -Force
  foreach ($dir in "$station\logs", "$next\logs") { if (Test-Path "$dir\*.log") { "log in ${dir}:"; Get-Content "$dir\*.log" -Encoding utf8 | Select-String 'خطأ|ERROR|WARN|تحذير' | Select-Object -First 30 } }
}
if ($bad.Count) { throw "the weekly copy: $($bad -join '; ')" }
'the shop has a copy that comes back whole'
