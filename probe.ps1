# the real update, as on a shop PC: 11.35.1 runs, finds 11.36.0, is closed to the clock and is replaced by it
param([string]$Old)
Add-Type 'using System; using System.Runtime.InteropServices; public static class Win { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l); }'
$dir = Split-Path $Old
function WaitFor([scriptblock]$ok, [int]$sec) { for ($i = 0; $i -lt $sec * 2; $i++) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 500 }; $false }
Start-Process $Old
"staged: $(WaitFor { Test-Path "$Old.next" } 90)"; Start-Sleep 5
# a bare machine is still busy with its first driver preparation, and 11.35.1 does not replace itself during a job:
# closed and started again beside the clock, as after a restart of the PC
Stop-Process -Name ALYMAN -Force; Start-Sleep 2
Start-Process $Old '--tray'
"replaced: $(WaitFor { (Get-Item $Old).VersionInfo.FileVersion -like '11.36.0*' } 60)"
"proved itself: $(WaitFor { -not (Test-Path "$Old.pending") -and -not (Test-Path "$Old.old") } 90)"
"browser gone: $(WaitFor { @(Get-Process msedgewebview2 -ErrorAction SilentlyContinue).Count -eq 0 } 90)"
Get-Process ALYMAN | Format-Table Id, FileVersion, MainWindowHandle
Get-ChildItem $dir | Format-Table Name, Length
Get-Content (Join-Path $dir 'settings.json') -ErrorAction SilentlyContinue
Get-Content (Join-Path $dir 'logs/*.log') -Encoding utf8
