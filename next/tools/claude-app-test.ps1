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
# PowerShell 7 cannot load the Appx module on every Windows
powershell.exe -NoProfile -Command "Add-AppxPackage '$msix'"
$p = powershell.exe -NoProfile -Command 'Get-AppxPackage Claude | Select-Object PackageFullName, InstallLocation, PackageFamilyName | ConvertTo-Json' | ConvertFrom-Json; "$($p.PackageFullName)"; "$($p.InstallLocation)"
$alias = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\claude-desktop.exe'
if (-not $p) { throw 'Claude was not installed' }
"alias: $(Test-Path $alias)   HKCR\.mcpb: $(Test-Path 'Registry::HKEY_CLASSES_ROOT\.mcpb')"

'--- ALYMAN'
$station = Join-Path $env:SystemDrive 'alyman-claude'; $null = New-Item -ItemType Directory $station -Force
Copy-Item $Exe (Join-Path $station 'ALYMAN.exe')
[IO.File]::WriteAllText((Join-Path $station 'settings.json'), '{ "autoHeal": false, "claudeLink": true }')
Start-Process (Join-Path $station 'ALYMAN.exe') '--tray'
"link open: $(WaitFor { Test-Path '\\.\pipe\alyman-mcp' } 40)"
$file = Join-Path $station 'Claude\ALYMAN.mcpb'

$tests = Join-Path $PSScriptRoot '../tests/Alyman.Windows.Tests'
Set-Location (Join-Path $PSScriptRoot '..')       # global.json there says which SDK, and how the tests are run
dotnet build $tests -c Release -v q --nologo; if ($LASTEXITCODE) { throw 'build' }
$env:ALYMAN_REAL_CLAUDE = $file
# Windows 11 and later leave the app's log where it writes it; before that it stays inside the package's own folder
$logs = "$env:LOCALAPPDATA\Claude\logs\main.log", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Local\Claude\logs\main.log"
function Taken { @($logs | Where-Object { Test-Path $_ } | ForEach-Object { Select-String -Path $_ -Pattern 'Handling DXT/MCPB file' }).Count }
$bad = @()
foreach ($how in 'closed app', 'running app') {
  "--- $how"
  $before = Taken
  dotnet test --project $tests -c Release --no-build --filter 'FullyQualifiedName~The_real_app_gets_the_file'; if ($LASTEXITCODE) { $bad += "$how`: the test failed" }
  $ok = WaitFor { (Taken) -gt $before } 20
  "the app took the file: $ok"; if (-not $ok) { $bad += "$how`: the app did not take the file" }
  Shot ($how -replace ' ', '-')
}
'--- what the app wrote'
foreach ($d in "$env:LOCALAPPDATA\Claude\logs", "$env:APPDATA\Claude\logs", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Roaming\Claude\logs", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Local\Claude\logs") {
  if (Test-Path $d) { "[$d]"; Get-ChildItem $d -File | ForEach-Object { "== $($_.Name)"; Get-Content $_ -Encoding utf8 | Select-String 'mcpb|dxt|extension|argv|open-file|alyman' | Select-Object -First 40 | ForEach-Object { $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length)) } } }
}
foreach ($d in "$env:APPDATA\Claude", "$env:LOCALAPPDATA\Claude-Data", "$env:LOCALAPPDATA\Packages\$($p.PackageFamilyName)\LocalCache\Roaming\Claude") { "[$d] $(if (Test-Path $d) { (Get-ChildItem $d).Name -join ' ' } else { 'none' })" }
'--- ALYMAN heard'
Get-ChildItem (Join-Path $station 'logs') -Filter *.log | Get-Content -Encoding utf8 | Select-Object -Last 15
Get-Process ALYMAN, claude -ErrorAction SilentlyContinue | Stop-Process -Force
if ($bad) { throw ($bad -join "`n") }
