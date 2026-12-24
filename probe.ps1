# before: the released 11.35.1 at rest, window open and beside the clock; then the change-over to the new exe
param([string]$Old, [string]$New)
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l); }
'@
function Snap {
  $o = Get-CimInstance Win32_Process -Filter "Name='ALYMAN.exe'"; $w = Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'"
  $m = Get-CimInstance Win32_Process -Filter "Name='WmiPrvSE.exe'"
  $cpu = { param($x) (($x | ForEach-Object { $_.KernelModeTime + $_.UserModeTime } | Measure-Object -Sum).Sum) / 1e7 }
  @{ T = [DateTime]::UtcNow; App = & $cpu $o; Web = & $cpu $w; Wmi = & $cpu $m; Read = (($o | Measure-Object ReadTransferCount -Sum).Sum) / 1MB; Ops = ($o | Measure-Object ReadOperationCount -Sum).Sum
     Mem = (($o | Measure-Object WorkingSetSize -Sum).Sum) / 1MB; WebMem = (($w | Measure-Object WorkingSetSize -Sum).Sum) / 1MB; WebN = @($w).Count }
}
function Rest($what, $sec) {
  $a = Snap; Start-Sleep $sec; $b = Snap; $s = ($b.T - $a.T).TotalSeconds
  '{0,-22} ALYMAN {1:N2}% of one core, page {2:N2}%, WMI {3:N2}%, read {4:N1} MB in {5} operations, memory {6:N0} + {7:N0} MB in {8} page processes' -f $what, (100*($b.App-$a.App)/$s), (100*($b.Web-$a.Web)/$s), (100*($b.Wmi-$a.Wmi)/$s), ($b.Read-$a.Read), ($b.Ops-$a.Ops), $b.Mem, $b.WebMem, $b.WebN
}
Start-Process $Old
Start-Sleep 5
Rest 'first 40 s' 40
# its own daily preparation runs into the network on a bare machine: waited out
Start-Sleep 100
Rest 'window open' 40
$h = (Get-Process ALYMAN)[0].MainWindowHandle
$null = [Win]::PostMessage($h, 0x0112, [IntPtr]0xF060, [IntPtr]::Zero); Start-Sleep 20
Rest 'beside the clock' 40
Get-Content (Join-Path (Split-Path $Old) 'logs/*.log') -Encoding utf8 | Select-Object -Last 12
# the change-over: the old copy ends and the new one starts at once, on the same browser folder, with other browser options
if ($New) {
  Stop-Process -Name ALYMAN -Force
  $dir = Split-Path $New; Set-Content (Join-Path $dir 'settings.json') '{ "autoHeal": false }'
  Start-Process $New; Start-Sleep 25
  'after the change-over: {0} page processes, window {1}' -f @(Get-Process msedgewebview2 -ErrorAction SilentlyContinue).Count, (Get-Process ALYMAN).MainWindowTitle
  Get-Content (Join-Path $dir 'logs/*.log') -Encoding utf8
  Stop-Process -Name ALYMAN -Force
}
