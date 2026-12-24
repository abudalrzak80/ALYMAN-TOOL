param([string]$Exe, [int]$Seconds = 75)
$names = 'ALYMAN','msedgewebview2','WmiPrvSE','WmiApSrv','MsMpEng','adb','pnputil','svchost','dwm'
function Snap {
  $h = @{}
  foreach ($p in Get-CimInstance Win32_Process) {
    $n = [IO.Path]::GetFileNameWithoutExtension($p.Name)
    if ($names -notcontains $n) { continue }
    if (-not $h[$n]) { $h[$n] = [pscustomobject]@{ Cpu=0.0; ReadMB=0.0; WriteMB=0.0; ReadOps=0; Count=0; MB=0 } }
    $h[$n].Cpu += ($p.KernelModeTime + $p.UserModeTime) / 1e7
    $h[$n].ReadMB += $p.ReadTransferCount / 1MB; $h[$n].WriteMB += $p.WriteTransferCount / 1MB; $h[$n].ReadOps += $p.ReadOperationCount
    $h[$n].Count++; $h[$n].MB += [int]($p.WorkingSetSize / 1MB)
  }
  $h
}
function Report($title, $a, $b, $sec) {
  "== $title ($sec s)"
  foreach ($n in $names) { if ($b[$n]) { $o = $a[$n]; if (-not $o) { $o = [pscustomobject]@{Cpu=0;ReadMB=0;WriteMB=0;ReadOps=0} }
    '{0,-15} n={1,2}  cpu={2,7:N2}s ({3,5:N1}% of one core)  read={4,8:N1}MB ops={5,7}  mem={6}MB' -f $n, $b[$n].Count, ($b[$n].Cpu-$o.Cpu), (($b[$n].Cpu-$o.Cpu)/$sec*100), ($b[$n].ReadMB-$o.ReadMB), ($b[$n].ReadOps-$o.ReadOps), $b[$n].MB } }
}
$a = Snap; Start-Sleep 30; $b = Snap; Report 'baseline, no ALYMAN' $a $b 30
$p = Start-Process $Exe -PassThru; $null = $p.Handle
$s0 = $b; Start-Sleep 15; $s1 = Snap; Report 'first 15 s' $s0 $s1 15
Start-Sleep 35; $s2 = Snap; Report '15..50 s (index built here)' $s1 $s2 35
Start-Sleep $Seconds; $s3 = Snap; Report 'idle, window visible' $s2 $s3 $Seconds
"window: $((Get-Process ALYMAN).MainWindowTitle)"
(Get-Process ALYMAN).CloseMainWindow() | Out-Null; Start-Sleep 5
$s4 = Snap; Start-Sleep $Seconds; $s5 = Snap; Report 'idle, hidden beside the clock' $s4 $s5 $Seconds
Stop-Process -Name ALYMAN -Force
Get-Content C:\ALYMAN\logs\*.log -ErrorAction SilentlyContinue
