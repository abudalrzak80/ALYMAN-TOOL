$ErrorActionPreference = 'Continue'
$ProgressPreference    = 'SilentlyContinue'
$Root    = $Ctx.Root
$LogDir  = $Ctx.LogDir
$ToolDir = $Ctx.ToolDir
$DrvDir  = $Ctx.DrvDir
$BkRoot  = $Ctx.BkRoot
$MainLog   = Join-Path $LogDir 'ALYMAN.log'
$WatchLog  = Join-Path $LogDir 'MTP-Watcher.log'
$WatchTask = 'ALYMAN TECH - MTP AutoFix'
$UpdTask   = 'ALYMAN TECH - weekly software update'

# ------------------------------------------------------------ output
function Write-MainLog([string]$m, [string]$lvl = 'INFO') {
    try {
        $line = "{0}  [{1,-4}]  {2}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $lvl, $m
        [System.IO.File]::AppendAllText($MainLog, $line + "`r`n", [System.Text.Encoding]::UTF8)
    } catch { }
}
$script:Rep  = $null
$script:Todo = 0
function Say([string]$t = '', [string]$l = 'i') {
    if ($null -ne $script:Rep) { [void]$script:Rep.Add($t) }
    if ($Sync) { $Sync.Q.Enqueue(@{ k = 'line'; t = $t; l = $l }) }
}
function Head([string]$t) { Say ''; Say ([string][char]0x25A0 + ' ' + $t) 'h' }
function OK([string]$t)   { Say ('  ' + [char]0x2714 + '  ' + $t) 'ok' }
function WARN([string]$t) { $script:Todo++; Say ('  ' + [char]0x26A0 + '  ' + $t) 'warn' }
function BAD([string]$t)  { $script:Todo++; Say ('  ' + [char]0x2716 + '  ' + $t) 'err' }
function NOTE([string]$t) { Say ('      ' + $t) 'dim' }
function Emit([string]$k, $d) { if ($Sync) { $Sync.Q.Enqueue(@{ k = $k; d = $d }) } }
function Prog([string]$t) { Emit 'prog' $t }
function Stopping { return [bool]($Sync -and $Sync.Stop) }

function Start-Report([string]$title) {
    $script:Rep = New-Object System.Collections.Generic.List[string]
    $script:Todo = 0
    [void]$script:Rep.Add("ALYMAN TECH  -  $title   $(Get-Date -Format 'yyyy-MM-dd HH:mm')   $env:COMPUTERNAME")
    [void]$script:Rep.Add('')
}
function Save-Report([string]$file) {
    if ($null -eq $script:Rep) { return }
    $p = Join-Path $LogDir $file
    $lines = $script:Rep; $script:Rep = $null
    try {
        [System.IO.File]::WriteAllLines($p, $lines, (New-Object System.Text.UTF8Encoding $true))
        Say ''; Say ("  التقرير محفوظ: " + $p) 'ok'
        Emit 'report' $p
    } catch { BAD ("تعذّر حفظ التقرير: " + $_.Exception.Message) }
}
function Summary {
    Say ''
    if ($script:Todo -eq 0) { OK 'النتيجة: كل ما فُحص سليم' }
    else { Say ("  النتيجة: " + $script:Todo + " بند يحتاج انتباه (مُعلَّم بـ ⚠ أو ✖ أعلاه)") 'warn' }
}

function SetReg([string]$P, [string]$N, $V, [string]$T = 'DWord') {
    try {
        if (-not (Test-Path $P)) { New-Item -Path $P -Force | Out-Null }
        New-ItemProperty -Path $P -Name $N -Value $V -PropertyType $T -Force -ErrorAction Stop | Out-Null
        return $true
    } catch { return $false }
}

# ------------------------------------------------------------ run a program hidden, stream its output
function Is-ProgLine([string]$s) {
    if ($s -match '^\s*[-\\|/]\s*$') { return $true }
    if ($s -match '[\u2580-\u259F]') { return $true }
    if ($s -match '^\s*\[[= ]*\d{1,3}(\.\d+)?%[= ]*\]\s*$') { return $true }
    if ($s -match '^\s*(Verification|Beginning verification).*\d+%') { return $true }
    if ($s -match '^\s*\d{1,3}(\.\d+)?\s?%\s*(complete)?\.?\s*$') { return $true }
    if ($s -match '^\s*[\d\.]+\s*(KB|MB|GB)\s*/\s*[\d\.]+\s*(KB|MB|GB)\s*$') { return $true }
    return $false
}
function Run-Exe {
    param([string]$File, [string]$Arguments = '', [int]$TimeoutSec = 0, [switch]$Quiet, [switch]$Unicode)
    $res = [pscustomobject]@{ Code = -1; Lines = (New-Object System.Collections.Generic.List[string]); TimedOut = $false; Stopped = $false }
    if (-not $File) { return $res }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $enc = if ($Unicode) { [System.Text.Encoding]::Unicode } else { [System.Text.Encoding]::UTF8 }
    $psi.StandardOutputEncoding = $enc
    $psi.StandardErrorEncoding  = $enc
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    try { [void]$p.Start() } catch {
        if (-not $Quiet) { BAD ("تعذّر تشغيل " + (Split-Path $File -Leaf) + " : " + $_.Exception.Message) }
        return $res
    }
    if ($Sync) { $Sync.Proc = $p }
    $errTask = $p.StandardError.ReadToEndAsync()
    $t0 = Get-Date
    $pending = $p.StandardOutput.ReadLineAsync()
    while ($true) {
        if ($pending.Wait(300)) {
            $line = $pending.Result
            if ($null -eq $line) { break }
            $line = $line -replace "`0", ''
            if (Is-ProgLine $line) { Prog $line.Trim() }
            elseif ($line.Trim()) {
                $res.Lines.Add($line)
                if (-not $Quiet) { Say ('    ' + $line.TrimEnd()) 'dim' }
            }
            $pending = $p.StandardOutput.ReadLineAsync()
        }
        if (Stopping) { try { $p.Kill() } catch { }; $res.Stopped = $true; Say '  أُوقف بطلب منك' 'warn'; break }
        if ($TimeoutSec -gt 0 -and ((Get-Date) - $t0).TotalSeconds -gt $TimeoutSec) {
            try { $p.Kill() } catch { }
            $res.TimedOut = $true
            WARN ("تجاوز المهلة (" + [math]::Round($TimeoutSec / 60, 1) + " دقيقة) فأُوقف تلقائياً")
            break
        }
    }
    try { [void]$p.WaitForExit(5000) } catch { }
    try { $res.Code = $p.ExitCode } catch { }
    try {
        if ($errTask.Wait(3000)) {
            foreach ($e in ($errTask.Result -split "`r?`n")) {
                $e = $e -replace "`0", ''
                if ($e.Trim() -and -not (Is-ProgLine $e)) { $res.Lines.Add($e); if (-not $Quiet) { Say ('    ' + $e.TrimEnd()) 'dim' } }
            }
        }
    } catch { }
    if ($Sync) { $Sync.Proc = $null }
    Prog ''
    return $res
}

