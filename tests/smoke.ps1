# End-to-end smoke test on a real Windows machine (CI runs it; you can too, as administrator):
#     pwsh -File tests\smoke.ps1
# Starts the BUILT tool exactly the way the launcher does (UTF-8 with BOM, Windows PowerShell 5.1),
# then talks to it over its local API and checks: page, key protection, host check, a real task.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fail = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) { if ($ok) { Write-Host "  PASS  $what" } else { Write-Host "  FAIL  $what"; $fail.Add($what) } }

# --- copy the build like the launcher does
$work = Join-Path ([IO.Path]::GetTempPath()) ('alyman-smoke-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
$ps1 = Join-Path $work 'ALYMAN.ps1'
$text = [IO.File]::ReadAllText((Join-Path $root 'dist\ALYMAN.ps1'), [Text.Encoding]::UTF8)
[IO.File]::WriteAllText($ps1, $text, (New-Object Text.UTF8Encoding $true))
$want = [regex]::Match($text, "\`$AppVer = '([\d.]+)'").Groups[1].Value

# --- start it (Windows PowerShell 5.1 = what the shop PC runs)
$port = Get-Random -Minimum 47000 -Maximum 47999
$key = [guid]::NewGuid().ToString('N')
$proc = Start-Process -FilePath 'powershell.exe' -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $work 'out.txt') -RedirectStandardError (Join-Path $work 'err.txt') `
    -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$ps1`"", '-Dev', '-NoWindow', '-Port', $port, '-Key', $key)
$base = "http://127.0.0.1:$port"
$H = @{ 'X-Alyman' = $key }
function Call([string]$path, $body = $null, [hashtable]$headers = $H) {
    $a = @{ Uri = $base + $path; Headers = $headers; SkipHttpErrorCheck = $true; TimeoutSec = 30 }
    if ($null -ne $body) { $a.Method = 'POST'; $a.Body = ($body | ConvertTo-Json -Compress); $a.ContentType = 'application/json' }
    return Invoke-WebRequest @a
}
try {
    $up = $false
    for ($i = 0; $i -lt 90 -and -not $up; $i++) {
        Start-Sleep -Seconds 1
        if ($proc.HasExited) { break }
        try { $r = Call '/'; $up = ($r.StatusCode -eq 200) } catch { }
    }
    Check $up 'the tool starts and serves its window'
    if (-not $up) { throw 'not started' }

    $r = Call '/'
    Check ($r.Content -match 'ALYMAN TECH' -and $r.Content -match 'data-theme="civic"') 'the window is the new design'

    $r = Call '/api/boot' $null @{}
    Check ($r.StatusCode -eq 403) 'API without the key is refused (403)'
    $r = Call '/api/boot' $null @{ 'X-Alyman' = 'wrong' }
    Check ($r.StatusCode -eq 403) 'API with a wrong key is refused (403)'
    # HttpListener itself answers 400 for a host it does not serve; the tool's own check answers 403
    $code = 0; try { $code = (Call '/api/boot' $null @{ 'X-Alyman' = $key; 'Host' = "evil.example:$port" }).StatusCode } catch { $code = -1 }
    Check ($code -in 400, 403) "a foreign Host header is refused (DNS rebinding guard, got $code)"

    $r = Call '/api/boot'
    $boot = $r.Content | ConvertFrom-Json
    Check ($r.StatusCode -eq 200 -and $boot.ver -eq $want) "boot answers with version $want"
    Check ($boot.cfg.theme -eq 'civic') 'a fresh install starts on the new design'

    $r = Call '/api/run' @{ k = '../x'; a = ''; t = '' }
    Check ($r.StatusCode -eq 400) 'a malformed task name is refused'

    # a real, read-only task through the background engine
    $seq = [int]$boot.seq
    $r = Call '/api/run' @{ k = 'drvhealth'; a = ''; t = 'smoke' }
    Check ($r.StatusCode -eq 200) 'driver health task accepted'
    $done = $false; $rows = $null; $lines = New-Object System.Collections.Generic.List[string]
    $until = (Get-Date).AddMinutes(4)
    while (-not $done -and (Get-Date) -lt $until) {
        $ev = (Call "/api/ev?since=$seq").Content | ConvertFrom-Json
        foreach ($it in $ev.items) {
            $seq = [int]$it.s
            if ($it.k -eq 'line') { $lines.Add("$($it.t)") }
            if ($it.k -eq 'drvhealth') { $rows = @($it.d) }
            if ($it.k -eq 'done' -and "$($it.d)" -eq 'drvhealth') { $done = $true }
        }
    }
    Check $done 'driver health task finished'
    Check ($null -ne $rows -and $rows.Count -eq 10) 'driver health reported all 10 phone driver families'
    $unexpected = @($lines | Where-Object { $_ -match 'خطأ غير متوقّع|خطأ:' })
    Check ($unexpected.Count -eq 0) ('no unexpected errors in the task output' + $(if ($unexpected.Count) { ': ' + ($unexpected -join ' | ') } else { '' }))
    $lines | Select-Object -First 40 | ForEach-Object { Write-Host "        $_" }
}
catch { $fail.Add("smoke aborted: $($_.Exception.Message)") }
finally {
    try { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } } catch { }
    foreach ($f in 'out.txt', 'err.txt') { $p = Join-Path $work $f; if ((Test-Path $p) -and (Get-Item $p).Length) { Write-Host "---- $f"; Get-Content $p -Tail 30 | ForEach-Object { Write-Host "    $_" } } }
}
if ($fail.Count) { Write-Host "`nSMOKE FAILED ($($fail.Count)):"; $fail | ForEach-Object { Write-Host "  - $_" }; exit 1 }
Write-Host "`nSMOKE PASSED"
