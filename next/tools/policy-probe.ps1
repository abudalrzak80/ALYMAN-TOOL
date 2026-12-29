# What Windows itself keeps and writes about its driver policy (2026: cross-signed kernel drivers), as raw text: the
# reader in ALYMAN is built on this and nothing else. Loads one old, cross-signed driver (libusb-win32 of 2012, an open
# source one that serves no device here) and shows what Windows makes of it.
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
"windows: $($cv.ProductName) $($cv.EditionID) $($cv.CurrentBuildNumber).$($cv.UBR)   secure boot: $((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State' -ErrorAction SilentlyContinue).UEFISecureBootEnabled)   up since $((Get-CimInstance Win32_OperatingSystem).LastBootUpTime)"
function Key([string]$path) {
  if (-not (Test-Path $path)) { "  no key $path"; return }
  $k = Get-Item $path
  "  $path"
  foreach ($n in $k.GetValueNames()) { $v = $k.GetValue($n); "    $n ($($k.GetValueKind($n))) = $(if ($v -is [byte[]]) { [Convert]::ToHexString($v) } else { $v })$(if ($v -is [long] -and $v -gt 1e17) { '   ' + [DateTime]::FromFileTimeUtc($v).ToString('u') })" }
}
'== registry'
Key 'HKLM:\SYSTEM\CurrentControlSet\Control\CI'
Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\CI' -Recurse -ErrorAction SilentlyContinue | ForEach-Object { Key $_.PSPath.Replace('Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE', 'HKLM:') }
'== policies'
if (Test-Path "$env:windir\System32\CiTool.exe") { $t = [Diagnostics.Stopwatch]::StartNew(); $json = & "$env:windir\System32\CiTool.exe" -lp -json; "exit $LASTEXITCODE after $($t.ElapsedMilliseconds) ms"; $json }
Get-ChildItem "$env:windir\System32\CodeIntegrity\CiPolicies" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { "  $($_.FullName) $($_.Length) $($_.LastWriteTimeUtc.ToString('u'))" }
function Events([string]$ids, [int]$count) {
  $q = '*[System[(' + (($ids -split ',' | ForEach-Object { "EventID=$_" }) -join ' or ') + ')]]'
  "-- events $ids"
  & wevtutil.exe qe 'Microsoft-Windows-CodeIntegrity/Operational' "/q:$q" "/c:$count" /rd:true /f:xml
}
'== events before'
& wevtutil.exe gl 'Microsoft-Windows-CodeIntegrity/Operational'
& wevtutil.exe gli 'Microsoft-Windows-CodeIntegrity/Operational'
Get-WinEvent -LogName 'Microsoft-Windows-CodeIntegrity/Operational' -ErrorAction SilentlyContinue | Group-Object Id | ForEach-Object { "  $($_.Name): $($_.Count)" }
Events '3076,3077' 3
Events '3099' 3
'== an old driver'
$dir = Join-Path $env:RUNNER_TEMP ('old-' + [Guid]::NewGuid().ToString('N')); $null = New-Item -ItemType Directory $dir
Invoke-WebRequest 'https://downloads.sourceforge.net/project/libusb-win32/libusb-win32-releases/1.2.6.0/libusb-win32-bin-1.2.6.0.zip' -OutFile "$dir\a.zip" -UserAgent 'curl/8' -MaximumRetryCount 3 -RetryIntervalSec 5
if ((Get-FileHash "$dir\a.zip").Hash -ne 'AC19715E6ACE496D1A41DF3714038AB0AD9B8059834ED65C55FF4E0B9BA0D2E9') { throw 'not the file that was examined' }
Expand-Archive "$dir\a.zip" "$dir\x"
$sys = "$env:windir\System32\drivers\alyman-old.sys"; Copy-Item "$dir\x\libusb-win32-bin-1.2.6.0\bin\amd64\libusb0.sys" $sys
Get-AuthenticodeSignature $sys | Format-List Status, StatusMessage, @{ n = 'Signer'; e = { $_.SignerCertificate.Subject } }
sc.exe create alymanold type= kernel start= demand binPath= $sys
for ($i = 1; $i -le 2; $i++) { "-- start $i"; sc.exe start alymanold; Start-Sleep 2; sc.exe query alymanold; sc.exe stop alymanold; Start-Sleep 1 }
'== events after'
Events '3076,3077,3089,3004,3033,3082' 12
'== registry after'
Key 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\WhqlOnlyEvaluation'
sc.exe delete alymanold; Remove-Item $sys -Force -ErrorAction SilentlyContinue   # stays loaded until the machine goes
exit 0
