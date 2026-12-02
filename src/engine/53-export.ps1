
# ------------------------------------------------------------------
#  EXPORT - a ready copy for any (freshly formatted) PC:
#    ALYMAN.cmd + the shop's driver vault + icon/guides + shop settings.
#  Never: customer logs, backups, job records, firmware.
# ------------------------------------------------------------------
function T-Export {
    Head 'تصدير نسخة جاهزة لأي كمبيوتر'
    $cmd = Join-Path $Root 'ALYMAN.cmd'
    if (-not (Test-Path -LiteralPath $cmd)) { BAD ('ما لقيت ALYMAN.cmd بـ ' + $Root); return }
    $stamp = Get-Date -Format 'yyyy-MM-dd'
    $parent = Split-Path $Root -Parent; if (-not $parent) { $parent = $Root }
    $out = Join-Path $parent ('ALYMAN-Portable_' + $stamp)
    $zip = $out + '.zip'
    try { if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force -ErrorAction Stop } } catch { }
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    Copy-Item -LiteralPath $cmd -Destination $out -Force
    Prog 'نسخ خزنة التعاريف…'
    if (Test-Path -LiteralPath $DrvDir) { Copy-Item -LiteralPath $DrvDir -Destination (Join-Path $out 'Drivers') -Recurse -Force }
    $docs = Join-Path $Root 'Docs'
    if (Test-Path -LiteralPath $docs) { New-Item -ItemType Directory -Path (Join-Path $out 'Docs') -Force | Out-Null; Get-ChildItem -LiteralPath $docs -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in '.ico', '.html', '.txt' } | Copy-Item -Destination (Join-Path $out 'Docs') -Force }
    $cfg = Join-Path $LogDir 'ALYMAN-Config.json'
    if (Test-Path -LiteralPath $cfg) { New-Item -ItemType Directory -Path (Join-Path $out 'Logs') -Force | Out-Null; Copy-Item -LiteralPath $cfg -Destination (Join-Path $out 'Logs') -Force }
    $readme = @(
        'ALYMAN TECH — نسخة جاهزة لأي كمبيوتر   (' + $stamp + ')',
        '',
        '١. انسخ هالمجلد كامل لأي قرص بالكمبيوتر الجديد (مثلاً D:\ALYMAN TOOL\).',
        '٢. دبل كليك على ALYMAN.cmd ← وافق على صلاحيات المسؤول.',
        '   بتنعمل أيقونة «Alyman tech» على سطح المكتب لحالها.',
        '٣. أول تشغيل على كمبيوتر جديد بيطلعلك «جهّز هالكمبيوتر» ← اضغطه:',
        '   تعاريف الكمبيوتر من Windows Update + تعاريف الورشة (بدون نت) + الناقص من مكتبة مايكروسوفت',
        '   + تعاريف كل أوضاع الجوال + برامج الفني + إعدادات التفليش + فحص الفيروسات.',
        '',
        'إذا الكمبيوتر ما فيه إنترنت (كرت الشبكة بلا تعريف):',
        '   وصّل جوال أندرويد بالـ USB ← الإعدادات ← نقطة الاتصال ← «ربط USB» (USB tethering).',
        '   ويندوز بيعرّفه لحاله وبيصير عندك نت، وبعدها الأداة بتجيب باقي التعاريف.',
        '',
        'ما بالنسخة (عن قصد): سجل الزبائن · النسخ الاحتياطية · الفيرموير · السجلات.'
    )
    [System.IO.File]::WriteAllLines((Join-Path $out 'ابدأ-هنا.txt'), $readme, (New-Object System.Text.UTF8Encoding $true))
    Prog 'ضغط النسخة…'
    try { if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }; Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal -ErrorAction Stop } catch { WARN ('الضغط ما زبط: ' + $_.Exception.Message + ' — المجلد جاهز وبتقدر تنسخه متل ما هو') }
    Prog ''
    $sz = [math]::Round(((Get-ChildItem -LiteralPath $out -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
    $n = @(Get-ChildItem -LiteralPath (Join-Path $out 'Drivers') -Filter *.inf -Recurse -File -ErrorAction SilentlyContinue).Count
    OK ('النسخة جاهزة: ' + $out + '   (' + $sz + ' MB · ' + $n + ' ملف تعريف)')
    if (Test-Path -LiteralPath $zip) { OK ('ونسخة مضغوطة: ' + $zip + '   (' + [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1) + ' MB)') }
    NOTE 'انسخها على فلاشة، وعلى الكمبيوتر التاني افتح ALYMAN.cmd'
    Emit 'open' $(if (Test-Path -LiteralPath $zip) { $zip } else { $out })
}


# the "new PC" banner: remembered per computer once the setup starts (or "later")
function T-PcSeen {
    $f = Join-Path $LogDir ('PC-' + $env:COMPUTERNAME + '.seen')
    try { [System.IO.File]::WriteAllText($f, (Get-Date).ToString('s')) } catch { }
    if ("$TaskArg" -eq 'setup') { try { [System.IO.File]::WriteAllText($f + '.setup', (Get-Date).ToString('s')) } catch { }; OK ('تجهيز ' + $env:COMPUTERNAME + ' بلّش — 6 مراحل بالدور') }
    else { NOTE 'تمام — الزر موجود دايماً بالإعدادات: «تجهيز نسخة الفني (بعد الفورمات)»' }
}

