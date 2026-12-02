# ------------------------------------------------------------ FLASH-MODE WATCHER  (v9.4)
# Beeps and names the mode the moment a phone enters BROM / Preloader / EDL /
# Download / Fastboot, shows its COM port and whether its driver loaded.
function Snap-Usb {
    $h = @{}
    Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue | Where-Object { $_.DeviceID -match '^USB\\' } |
        ForEach-Object { $h[$_.DeviceID] = @{ Name = "$($_.Name)"; Err = [int]$_.ConfigManagerErrorCode } }
    return $h
}
function Mode-DriverHint([string]$mode) {
    if ($mode -match 'MediaTek') { return 'MediaTek VCOM' }
    if ($mode -match 'Qualcomm') { return 'Qualcomm 9008 / Diag' }
    if ($mode -match 'Samsung') { return 'Samsung USB' }
    if ($mode -match 'Unisoc|SPD') { return 'Unisoc / SPD' }
    if ($mode -match 'Fastboot|Google') { return 'ADB العام (Google/Universal)' }
    if ($mode -match 'Huawei|Honor') { return 'Huawei / Honor HDB' }
    if ($mode -match 'Apple') { return 'Apple Mobile Device' }
    if ($mode -match 'Xiaomi|Oppo|Realme|OnePlus|Vivo|Motorola|LG|Sony|ZTE|Lenovo|HTC|Asus|Nokia') { return 'ADB العام (Google/Universal)' }
    return ''
}
function T-ModeWatch {
    $mins = 15
    Head ('كاشف وضع الفلاش — شغّال ' + $mins + ' دقيقة (زر «إيقاف» لإنهائه)')
    Say '  وصّل الجوال بالوضع المطلوب (BROM / Preloader / EDL / Download / Fastboot) — بتسمع صوت وبيطلع اسم الوضع والمنفذ' 'dim'
    $prev = Snap-Usb
    $seen = @{}
    $end = (Get-Date).AddMinutes($mins)
    while ((Get-Date) -lt $end -and -not (Stopping)) {
        Start-Sleep -Milliseconds 700
        $now = Snap-Usb
        foreach ($k in $now.Keys) {
            if ($prev.ContainsKey($k)) { continue }
            $mode = Phone-Mode $k
            if (-not $mode) { continue }
            Start-Sleep -Milliseconds 1300
            $err = 0; try { $err = [int](Get-CimInstance Win32_PnPEntity -Filter ("DeviceID='" + $k.Replace('\', '\\').Replace("'", "\'") + "'") -ErrorAction Stop).ConfigManagerErrorCode } catch { $err = $now[$k].Err }
            $com = if ($now[$k].Name -match '\((COM\d+)\)') { $matches[1] } else { '' }
            $seen[$k] = Get-Date
            $line = (Get-Date -Format 'HH:mm:ss') + '  ▲ ' + $mode + $(if ($com) { '   ·   ' + $com } else { '' })
            if ($err -eq 0) { OK ($line + '   ·   التعريف ✔'); Emit 'beep' 'ok' }
            else {
                BAD ($line + '   ·   التعريف ناقص (code ' + $err + ')')
                $hint = Mode-DriverHint $mode
                if ($hint) { NOTE ('ثبّت تعريف ' + $hint + ' من: الجوال ← صحة التعاريف') }
                Emit 'beep' 'warn'
            }
            NOTE $now[$k].Name
        }
        foreach ($k in $prev.Keys) {
            if ($now.ContainsKey($k) -or -not $seen.ContainsKey($k)) { continue }
            $sec = [math]::Round(((Get-Date) - $seen[$k]).TotalSeconds, 1)
            Say ('  ' + (Get-Date -Format 'HH:mm:ss') + '  ▼ انفصل بعد ' + $sec + ' ثانية   ' + $prev[$k].Name) 'warn'
            if ($sec -lt 5 -and (Phone-Mode $k) -match 'Preloader') { NOTE 'Preloader بيضل ثواني قليلة — خلّي أداتك جاهزة (Start) قبل ما توصل الجوال' }
            $seen.Remove($k)
        }
        $prev = $now
        Prog ('الكاشف شغّال — باقي ' + [math]::Max(0, [math]::Round(($end - (Get-Date)).TotalMinutes, 1)) + ' دقيقة')
    }
    Prog ''
    Say '  انتهى الكاشف' 'dim'
}

