# ---------------------------------------------------------------- one copy at a time
$script:Mx = $null
if (-not $Dev) {
    $owned = $true
    try { $script:Mx = New-Object System.Threading.Mutex($false, 'Global\ALYMAN_TECH_V10'); $owned = $script:Mx.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $owned = $true } catch { $owned = $true }
    if (-not $owned) {
        # already running: just bring its window back
        try { $i0 = Get-Content -LiteralPath $InstFile -Raw -Encoding UTF8 | ConvertFrom-Json; if ($i0.url) { [void](Open-AppWindow "$($i0.url)") } } catch { }
        return
    }
}

