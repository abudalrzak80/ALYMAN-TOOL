# ---------------------------------------------------------------- opening things on the desktop
function Open-Url([string]$u) {
    # explorer hands the link to the normal (non-elevated) desktop, so the browser never runs as admin
    try { Start-Process -FilePath 'explorer.exe' -ArgumentList ('"' + $u + '"') -ErrorAction Stop } catch { try { Start-Process $u } catch { } }
}
function Open-Path([string]$p, [switch]$Select) {
    if (-not $p -or -not (Test-Path -LiteralPath $p)) { return $false }
    try { if ($Select) { Start-Process explorer.exe ('/select,"' + $p + '"') } else { Start-Process explorer.exe ('"' + $p + '"') } } catch { return $false }
    return $true
}
function Find-Browser {
    $c = New-Object System.Collections.Generic.List[string]
    foreach ($b in 'msedge.exe', 'chrome.exe') {
        try { $ap = (Get-ItemProperty -Path ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + $b) -ErrorAction Stop).'(default)'; if ($ap) { $c.Add($ap) } } catch { }
        if ($b -eq 'msedge.exe') { $c.Add("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"); $c.Add("$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") }
        else { $c.Add("$env:ProgramFiles\Google\Chrome\Application\chrome.exe"); $c.Add("${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe"); $c.Add("$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe") }
    }
    foreach ($p in $c) { if ($p -and (Test-Path -LiteralPath $p)) { return $p } }
    return $null
}
function Open-AppWindow([string]$u) {
    $exe = Find-Browser
    if (-not $exe) { Open-Url $u; return $false }
    $prof = Join-Path $env:LOCALAPPDATA 'ALYMAN\AppWindow'
    try { New-Item -ItemType Directory -Path $prof -Force | Out-Null } catch { }
    $a = @(('--app=' + $u), ('--user-data-dir="' + $prof + '"'), '--no-first-run', '--no-default-browser-check', '--window-size=1380,880', '--disable-features=Translate,msEdgeTranslate', '--autoplay-policy=no-user-gesture-required')
    try { Start-Process -FilePath $exe -ArgumentList $a -ErrorAction Stop; return $true } catch { Open-Url $u; return $false }
}
function Play-Alert([string]$kind) {
    if ($Cfg.sound -eq $false) { return }
    $f = Join-Path $env:windir $(if ($kind -eq 'warn') { 'Media\Windows Critical Stop.wav' } else { 'Media\Windows Hardware Insert.wav' })
    try { if (Test-Path -LiteralPath $f) { (New-Object System.Media.SoundPlayer $f).Play() } elseif ($kind -eq 'warn') { [System.Media.SystemSounds]::Hand.Play() } else { [System.Media.SystemSounds]::Exclamation.Play() } } catch { }
}
function Pick-Path([string]$kind) {
    $owner = $null
    try {
        $owner = New-Object System.Windows.Forms.Form; $owner.TopMost = $true
        if ($kind -eq 'img') {
            $d = New-Object System.Windows.Forms.OpenFileDialog
            $d.Filter = 'Image (*.img)|*.img'; $d.Title = 'اختر ملف img'
            $fw = Join-Path $Ctx.Root 'Firmware'; if (Test-Path -LiteralPath $fw) { $d.InitialDirectory = $fw }
            if ($d.ShowDialog($owner) -eq 'OK') { return $d.FileName }
        } else {
            $d = New-Object System.Windows.Forms.FolderBrowserDialog
            $d.ShowNewFolderButton = $false
            if ($kind -eq 'drvfolder') { $d.Description = 'اختر مجلد نسخة التعاريف'; $bp = Join-Path $Ctx.Root 'Backups\Drivers'; if (Test-Path -LiteralPath $bp) { $d.SelectedPath = $bp } }
            else { $d.Description = 'اختر المجلد المطلوب فحصه' }
            if ($d.ShowDialog($owner) -eq 'OK') { return $d.SelectedPath }
        }
    } catch { } finally { try { if ($owner) { $owner.Dispose() } } catch { } }
    return ''
}
$Tools = @{
    devmgmt = { Start-Process devmgmt.msc };            services = { Start-Process services.msc };       diskmgmt = { Start-Process diskmgmt.msc }
    msinfo32 = { Start-Process msinfo32.exe };          taskmgr = { Start-Process taskmgr.exe };         resmon = { Start-Process resmon.exe }
    defender = { Start-Process 'windowsdefender:' };    powercfg = { Start-Process powercfg.cpl };       ncpa = { Start-Process ncpa.cpl }
    optionalfeatures = { Start-Process optionalfeatures.exe };                                           appwiz = { Start-Process appwiz.cpl }
    hosts = { Start-Process notepad.exe "$env:SystemRoot\System32\drivers\etc\hosts" };                  regedit = { Start-Process regedit.exe }
    proxy = { Start-Process 'ms-settings:network-proxy' };                                               eventvwr = { Start-Process eventvwr.msc }
    cleanmgr = { Start-Process cleanmgr.exe };          restore = { Start-Process rstrui.exe };          reliability = { Start-Process perfmon.exe '/rel' }
    mdsched = { Start-Process mdsched.exe };            advboot = { Start-Process shutdown.exe '/r /o /t 3' }
    ping = { Start-Process cmd.exe '/k title ALYMAN Ping & ping -t 8.8.8.8' }
    router = {
        $gw = $null
        try { $gw = (Get-NetIPConfiguration -ErrorAction Stop | Where-Object { $_.IPv4DefaultGateway } | Select-Object -First 1).IPv4DefaultGateway.NextHop } catch { }
        if ($gw -and "$gw" -match '^\d{1,3}(\.\d{1,3}){3}$') { Open-Url ('http://' + $gw) } else { throw 'no gateway' }
    }
}
$UrlHosts = New-Object System.Collections.Generic.HashSet[string]
foreach ($h0 in 'wa.me', 'www.catalog.update.microsoft.com', 'www.hovatek.com', 'developer.samsung.com', 'developer.android.com', 'consumer.huawei.com', 'www.3u.com', 'www.miui.com', 'learn.microsoft.com', 'support.microsoft.com') { [void]$UrlHosts.Add($h0) }
try { foreach ($d0 in $Fault.drivers) { $u0 = [uri]"$($d0.u)"; if ($u0.Host) { [void]$UrlHosts.Add($u0.Host.ToLower()) } } } catch { }

