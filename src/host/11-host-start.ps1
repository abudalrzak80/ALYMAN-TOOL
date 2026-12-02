# ==================================================================
#  HOST  -  the engine runs in background runspaces; this thread is a
#  tiny local web server (127.0.0.1 only, random port, random key) that
#  the app window talks to. No WPF, no freezing, one file.
# ==================================================================
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$IsAdmin = $false
try { $IsAdmin = (New-Object Security.Principal.WindowsPrincipal($me)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } catch { }

# started by double-click on the .ps1 without rights: ask for them once
if (-not $IsAdmin -and -not $Dev -and -not $IsExe -and $AppPath) {
    try { Start-Process -FilePath 'powershell.exe' -Verb RunAs -WindowStyle Hidden -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $AppPath + '"'); return } catch { }
}

try { Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop } catch { }

