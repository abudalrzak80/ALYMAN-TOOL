# The driver policy alarm, played through with the published exe on a real Windows that evaluates the policy: a driver on
# Microsoft's list, one that is not (Windows writes it down, ALYMAN tells it, once), an old phone driver that is only in
# the driver store, the reminder near the end of the evaluation, and its replacement signed by Microsoft. The policy
# itself is held against its state before: nothing of it may change.
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
. "$PSScriptRoot/page.ps1"
$station = 'C:\pt' + [Guid]::NewGuid().ToString('N').Substring(0, 6); $app = "$station\ALYMAN.exe"
$work = Join-Path $env:RUNNER_TEMP ('policy-' + [Guid]::NewGuid().ToString('N')); $null = New-Item -ItemType Directory $work, $station
$drivers = "$env:windir\System32\drivers"
$CiPolicies = "$env:windir\System32\CodeIntegrity\CiPolicies"
function Policies { @(Get-ChildItem $CiPolicies -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.FullName) $((Get-FileHash $_.FullName).Hash)" }) -join "`n" }
function Get-Pinned([string]$url, [string]$file, [string]$sha) { Invoke-WebRequest $url -OutFile $file -UserAgent 'curl/8' -MaximumRetryCount 3 -RetryIntervalSec 5; if ((Get-FileHash $file).Hash -ne $sha) { throw "not the file that was examined: $url" } }
function Log { (Get-Content "$station\logs\*.log" -Encoding utf8 -ErrorAction SilentlyContinue | Where-Object { $_ -like '*إنذار سياسة ويندوز*' }) -join "`n" }
function Times([string]$text, [string]$what) { [regex]::Matches($text, [regex]::Escape($what)).Count }
function Look {
  Press "document.querySelector('[data-page=pc]')"; Press "document.querySelector('.tabs[data-tabs=pc] [data-tab=ready]')"; Press "document.getElementById('policy-run')"
  if (-not (WaitFor { Ask "!document.getElementById('policy-run').disabled && !document.querySelector('#policy .spin')" } 90)) { throw 'the scan does not end' }
  Ask "document.querySelectorAll('#policy details').forEach((d) => { d.open = true; }); document.getElementById('policy').innerText"
}
function Row([string]$with) { Ask "([...document.querySelectorAll('#policy .row')].find((r) => r.innerText.includes($(ConvertTo-Json $with))) || {}).innerText || ''" }
function Load([string]$service) { sc.exe start $service | Out-Null; Start-Sleep 1; "  ${service}: $((sc.exe query $service | Select-String 'STATE') -replace '\s+', ' ')" }

$before = Policies
try {
  [IO.File]::WriteAllText("$station\settings.json", '{ "autoHeal": false }', $utf8)
  Copy-Item $Exe $app
  '== a clean Windows'
  Open $app
  $text = Look; $text
  Check ($text.Contains('وضع التقييم')) 'it sees that Windows evaluates the policy'
  Check ($text.Contains('الحكم من لائحة هالويندوز نفسه')) 'it judges by the list of this very Windows'
  Check (-not $text.Contains('ما انقرأ ملفه')) 'it finds the files of every driver in the store'
  Check (Ask "document.getElementById('policy-prepare').hidden") 'nothing to prepare: no button'
  Check (Ask "document.getElementById('policy-notice').hidden") 'the first page is quiet'

  '== a driver on the list, and one that is not'
  Get-Pinned 'https://downloads.sourceforge.net/project/libusb-win32/libusb-win32-releases/1.2.6.0/libusb-win32-bin-1.2.6.0.zip' "$work\a.zip" 'AC19715E6ACE496D1A41DF3714038AB0AD9B8059834ED65C55FF4E0B9BA0D2E9'
  Expand-Archive "$work\a.zip" "$work\a"
  $listed = "$work\a\libusb-win32-bin-1.2.6.0\bin\amd64\libusb0.sys"
  Get-Pinned 'https://github.com/desowin/usbpcap/releases/download/1.5.4.0/USBPcapSetup-1.5.4.0.exe' "$work\b.exe" '87A7EDF9BBBCF07B5F4373D9A192A6770D2FF3ADD7AA1E276E82E38582CCB622'
  & 7z.exe x -y "-o$work\b" "$work\b.exe" USBPcap.sys | Out-Null      # the last of that name is the 32-bit one, which is not on the list
  Copy-Item $listed "$drivers\alyman-old.sys"; Copy-Item "$work\b\USBPcap.sys" "$drivers\alyman-new.sys"
  sc.exe create alymanold type= kernel start= demand binPath= "$drivers\alyman-old.sys" | Out-Null
  sc.exe create alymannew type= kernel start= demand binPath= "$drivers\alyman-new.sys" | Out-Null
  Load alymanold; Load alymannew
  Check (WaitFor { (Log).Contains('تعريف رح يوقّفه ويندوز') } 60) 'it tells the technician as soon as Windows wrote it down'
  Log
  Check ((Log).Contains('USBPcap') -and -not (Log).Contains('Robinson')) 'the one that is not on the list, and only that'
  $text = Look; $text
  Check ((Row 'alymanold').Contains('على لائحة السماح')) 'the listed one goes on'
  Check ((Row 'alyman-new.sys').Contains('رح يوقف') -and (Row 'alyman-new.sys').Contains('ويندوز نفسه سجّل')) 'the other one stops, as Windows itself wrote'
  Load alymannew; Start-Sleep 20
  Check ((Times (Log) 'USBPcap') -eq 1) "told once, not at every start ($(Times (Log) 'USBPcap'))"

  '== an old phone driver in the store'
  # a kernel file nobody knows, signed by a maker nobody knows: never loaded, only judged
  $b = [IO.File]::ReadAllBytes($listed); $pe = [BitConverter]::ToInt32($b, 0x3C); $dir = $pe + 24 + 112 + 32
  $end = [BitConverter]::ToInt32($b, $dir); for ($i = 0; $i -lt 8; $i++) { $b[$dir + $i] = 0 }; $b[0x60] = $b[0x60] -bxor 1
  $null = New-Item -ItemType Directory "$work\old"; [IO.File]::WriteAllBytes("$work\old\oldspd.sys", [byte[]]$b[0..($end - 1)])
  $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Old Maker Ltd.' -CertStoreLocation Cert:\LocalMachine\My
  [IO.File]::WriteAllBytes("$work\old.cer", $cert.RawData)
  foreach ($s in 'Root', 'TrustedPublisher') { certutil.exe -f -addstore $s "$work\old.cer" | Out-Null; if ($LASTEXITCODE) { throw "the test certificate did not go into $s" } }
  $sign = Set-AuthenticodeSignature -FilePath "$work\old\oldspd.sys" -Certificate $cert -HashAlgorithm SHA256; "  oldspd.sys: $($sign.Status)"
  @'
[Version]
Signature="$Windows NT$"
Class=Ports
ClassGuid={4D36E978-E325-11CE-BFC1-08002BE10318}
Provider=%Mfg%
CatalogFile=oldspd.cat
DriverVer=05/05/2015,4.0.0.1
[Manufacturer]
%Mfg%=Dev,NTamd64
[Dev.NTamd64]
%Name%=Inst,USB\VID_1782&PID_4D00
[DestinationDirs]
DefaultDestDir=12
[SourceDisksNames]
1=disk
[SourceDisksFiles]
oldspd.sys=1
[Inst]
CopyFiles=Files
[Files]
oldspd.sys
[Inst.Services]
AddService=oldspd,2,Svc
[Svc]
ServiceType=1
StartType=3
ErrorControl=1
ServiceBinary=%12%\oldspd.sys
[Strings]
Mfg="Old Maker Ltd."
Name="Old SPRD Port"
'@ | Set-Content "$work\old\oldspd.inf" -Encoding ascii
  "[CatalogHeader]`nName=oldspd.cat`nPublicVersion=0x0000001`nEncodingType=0x00010001`nCATATTR1=0x10010001:OSAttr:2:10.0`n[CatalogFiles]`n<hash>oldspd.inf=oldspd.inf`n<hash>oldspd.sys=oldspd.sys`n" | Set-Content "$work\old\oldspd.cdf" -Encoding ascii
  $makecat = @(Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\10.*\x64\makecat.exe' | Sort-Object FullName)[-1].FullName
  Push-Location "$work\old"; & $makecat oldspd.cdf | Out-Host; Pop-Location
  $sign = Set-AuthenticodeSignature -FilePath "$work\old\oldspd.cat" -Certificate $cert -HashAlgorithm SHA256; "  oldspd.cat: $($sign.Status)"
  $add = pnputil.exe /add-driver "$work\old\oldspd.inf"; $add
  if (-not ($add -match 'oem\d+\.inf')) { throw 'Windows did not take the test driver' }
  $text = Look; $text
  $row = Row 'oldspd.sys'
  Check ($row.Contains('رح يوقف') -and $row.Contains('Old Maker Ltd.') -and $row.Contains('ما في لهلّق بديل موقّع')) 'the old phone driver stops, and nothing takes over'
  Check (Ask "!document.getElementById('policy-prepare').hidden") 'now there is something to prepare'

  '== 25 days later'
  $file = "$station\Drivers\driver-policy.json"
  Close $app
  $m = Get-Content $file -Raw -Encoding utf8 | ConvertFrom-Json; $m.Since = [DateTime]::UtcNow.AddDays(-25).ToString('o'); [IO.File]::WriteAllText($file, ($m | ConvertTo-Json -Depth 6), $utf8)
  Open $app; Start-Sleep 5; Load alymannew
  Check (WaitFor { (Log).Contains('Old Maker Ltd.') } 60) 'the old phone driver is told'
  Check (WaitFor { Ask "!document.getElementById('policy-notice').hidden && document.getElementById('policy-notice-text').textContent.includes('Old Maker Ltd.')" } 20) 'the first page says it'
  Check (WaitFor { (Log).Contains('تذكير') } 200) 'and near the end of the evaluation it reminds'
  Log

  '== the replacement'
  Press "document.getElementById('policy-notice-go')"; $null = WaitFor { Ask "!document.getElementById('policy-run').disabled && !document.querySelector('#policy .spin')" } 90
  Press "document.getElementById('policy-prepare')"; WaitJob 240
  $row = Row 'oldspd.sys'; $row
  Check (WaitFor { (Row 'oldspd.sys').Contains('بديله الموقّع موجود بويندوز') } 60) 'a driver signed by Microsoft takes over'
  Check (WaitFor { Ask "document.getElementById('policy-prepare').hidden" } 30) 'nothing left to prepare'
  $store = (pnputil.exe /enum-drivers) -join "`n"
  Check ($store.Contains('oldspd.inf')) 'the old one was left where it is'
  Check (Ask "document.getElementById('policy-notice').hidden") 'the first page is quiet again'
  if ($Shot) {
    Ask "document.getElementById('policy').scrollIntoView(); 1" | Out-Null; Start-Sleep 1
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $r = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($r.Width, $r.Height)
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
  }
  Check ((Policies) -eq $before) 'the policy itself is as it was'
  Close $app
}
finally {
  Get-Process ALYMAN, msedgewebview2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Remove-Item $policy -Recurse -Force
  sc.exe delete alymanold | Out-Null; sc.exe delete alymannew | Out-Null
  if (Test-Path "$station\logs\*.log") { 'log:'; Get-Content "$station\logs\*.log" -Encoding utf8 | Select-String 'خطأ|ERROR|WARN|تحذير' | Select-Object -First 30 }
}
if ($bad.Count) { throw "the driver policy: $($bad -join '; ')" }
'the technician knows it before Windows does it'
