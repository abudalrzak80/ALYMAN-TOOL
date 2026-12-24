# The extension and the real Claude app: installs Anthropic's own package from claude.ai on a clean Windows, lets a real
# ALYMAN write its extension, and opens it the way ALYMAN does. No account is used: what needs one is not looked at.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$null = New-Item -ItemType Directory $Out -Force
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
function Shot([string]$name) {
  $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
  [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save((Join-Path $Out "$name.png")); $bmp.Dispose()
}
function WaitFor([scriptblock]$ok, [int]$sec) { for ($i = 0; $i -lt $sec * 2; $i++) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 500 }; $false }

'--- Claude'
$msix = Join-Path $env:RUNNER_TEMP 'claude.msix'
curl.exe -sSfL -o $msix 'https://claude.ai/api/desktop/win32/x64/msix/latest/redirect'
$sig = Get-AuthenticodeSignature $msix; "signature: $($sig.Status) $($sig.SignerCertificate.Subject.Split(',')[0])"
Add-AppxPackage $msix
$p = Get-AppxPackage Claude; "$($p.PackageFullName)"; "$($p.InstallLocation)"
$alias = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\claude-desktop.exe'
"alias: $(Test-Path $alias)   HKCR\.mcpb: $(Test-Path 'Registry::HKEY_CLASSES_ROOT\.mcpb')"

'--- ALYMAN'
$station = Join-Path $env:SystemDrive 'alyman-claude'; $null = New-Item -ItemType Directory $station -Force
Copy-Item $Exe (Join-Path $station 'ALYMAN.exe')
[IO.File]::WriteAllText((Join-Path $station 'settings.json'), '{ "autoHeal": false, "claudeLink": true }')
Start-Process (Join-Path $station 'ALYMAN.exe') '--tray'
"link open: $(WaitFor { Test-Path '\\.\pipe\alyman-mcp' } 40)"
$file = Join-Path $station 'Claude\ALYMAN.mcpb'

'--- closed app, opened with the file'
Start-Process $alias "`"$file`""
Start-Sleep 20; Shot '1-cold'
Get-Process claude -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | ForEach-Object { "window: $($_.MainWindowTitle)" }
'--- running app, opened with the file again'
Start-Process $alias "`"$file`""
Start-Sleep 10; Shot '2-warm'
'--- what the app wrote'
foreach ($d in "$env:LOCALAPPDATA\Claude\logs", "$env:APPDATA\Claude\logs", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Roaming\Claude\logs", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Local\Claude\logs") {
  if (Test-Path $d) { "[$d]"; Get-ChildItem $d -File | ForEach-Object { "== $($_.Name)"; Get-Content $_ -Encoding utf8 | Select-String 'mcpb|dxt|extension|argv|open-file|alyman' | Select-Object -First 40 | ForEach-Object { $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length)) } } }
}
foreach ($d in "$env:APPDATA\Claude", "$env:LOCALAPPDATA\Claude-Data", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Roaming\Claude") { "[$d] $(if (Test-Path $d) { (Get-ChildItem $d).Name -join ' ' } else { 'none' })" }
'--- ALYMAN heard'
Get-ChildItem (Join-Path $station 'logs') -Filter *.log | Get-Content -Encoding utf8 | Select-Object -Last 15
