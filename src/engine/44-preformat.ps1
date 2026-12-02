# ==================================================================
#  v10.2  -  PRE-FORMAT KIT
#  One click before reinstalling Windows: collects everything that is
#  painful to lose (BitLocker keys, activation, program list, shop data)
#  and names every executable that must NOT be carried over.
# ==================================================================
function Fmt-GB([double]$b) { return ([math]::Round($b / 1GB, 1)).ToString() + ' GB' }
function T-PreFormat {
    Start-Report 'PRE-FORMAT KIT'
    Head 'تجهيز ما قبل الفورمات'
    $stamp = Get-Date -Format 'yyyy-MM-dd_HHmm'
    $dst = Join-Path $Root ('Backups\PreFormat_' + $stamp)
    New-Item -ItemType Directory -Path $dst -Force | Out-Null

    Say ''; Say '[1] ويندوز والتفعيل' 'h'
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        Say ('  النسخة   : ' + $os.Caption)
        Say ('  الإصدار  : ' + $os.Version + '   build ' + $os.BuildNumber + '   ' + $(if ($os.OSArchitecture) { $os.OSArchitecture } else { '' }))
        try { Say ('  مثبّت من : ' + $os.InstallDate.ToString('yyyy-MM-dd')) } catch { }
    } catch { }
    try {
        $lic = @(Get-CimInstance SoftwareLicensingProduct -Filter "PartialProductKey IS NOT NULL AND Name LIKE 'Windows%'" -ErrorAction Stop)
        foreach ($l in $lic) {
            $ch = "$($l.ProductKeyChannel)"
            if ([int]$l.LicenseStatus -eq 1) { OK ('التفعيل مفعّل — ' + $l.Name + '   (' + $ch + ')') } else { WARN ('حالة الترخيص: ' + $l.LicenseStatus + ' — ' + $l.Name) }
            if ("$ch" -match '(?i)OEM') { NOTE 'ترخيص OEM مربوط باللوحة الأم — بيرجع يتفعّل لحاله بعد الفورمات على نفس الجهاز' }
            elseif ("$ch" -match '(?i)Retail') { NOTE 'ترخيص Retail — بيرجع يتفعّل لحاله، وإذا ما رجع: إعدادات ← التفعيل ← «استكشاف الأخطاء»' }
            NOTE ('آخر 5 خانات من المفتاح: ' + $l.PartialProductKey + '   (للتأكيد فقط — ما بتلزمك للتفعيل)')
        }
        if ($lic.Count -eq 0) { WARN 'ما قدرت أقرأ حالة الترخيص' }
    } catch { WARN 'ما قدرت أقرأ حالة الترخيص' }
    NOTE 'اربط ويندوز بحساب مايكروسوفت قبل الفورمات (إعدادات ← الحسابات) — بيصير الترخيص الرقمي محفوظ بحسابك كضمان إضافي'

    Say ''; Say '[2] جاهزية ويندوز 11 (TPM · Secure Boot · GPT)' 'h'
    try {
        $tpm = Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftTpm' -ClassName Win32_Tpm -ErrorAction Stop | Select-Object -First 1
        if ($tpm -and $tpm.IsEnabled_InitialValue) { OK ('TPM مفعّل — إصدار ' + "$($tpm.SpecVersion)".Split(',')[0]) } else { WARN 'TPM غير مفعّل — فعّل AMD fTPM من البيوس' }
    } catch { WARN 'TPM غير ظاهر — فعّل AMD fTPM / PSP fTPM من البيوس' }
    try { if (Confirm-SecureBootUEFI) { OK 'Secure Boot مفعّل' } else { WARN 'Secure Boot مطفي — فعّله من البيوس قبل تثبيت ويندوز 11' } } catch { NOTE 'Secure Boot غير مقروء (جهاز Legacy/BIOS أو صلاحيات)' }
    try {
        $sysDisk = Get-Disk | Where-Object { $_.IsSystem -or $_.IsBoot } | Select-Object -First 1
        if ($sysDisk) {
            if ("$($sysDisk.PartitionStyle)" -eq 'GPT') { OK ('قرص النظام GPT — جاهز لـ UEFI/ويندوز 11   (' + $sysDisk.FriendlyName + ')') }
            else { WARN ('قرص النظام ' + $sysDisk.PartitionStyle + ' — ويندوز 11 بده GPT. الفورمات النظيف بيحوّله تلقائياً إذا حذفت كل أقسام القرص') }
        }
    } catch { }

    Say ''; Say '[3] BitLocker — مفاتيح الاسترجاع' 'h'
    $bl = 0
    try {
        foreach ($v in @(Get-BitLockerVolume -ErrorAction Stop)) {
            $prot = "$($v.ProtectionStatus)"
            if ($prot -eq 'Off' -and "$($v.VolumeStatus)" -match 'FullyDecrypted') { continue }
            $bl++
            WARN ($v.MountPoint + '  مشفَّر بـ BitLocker  (' + $v.VolumeStatus + ')')
            foreach ($p in @($v.KeyProtector | Where-Object { "$($_.KeyProtectorType)" -match 'RecoveryPassword' })) {
                Say ('      مفتاح الاسترجاع: ' + $p.RecoveryPassword) 'warn'
            }
        }
    } catch { }
    if ($bl -eq 0) { OK 'ما في أقراص مشفّرة — ما في مفاتيح ممكن تضيع' }
    else { NOTE 'مفاتيح الاسترجاع انحفظت بهذا التقرير — اطبعه أو صوّره قبل الفورمات، بدونه ما بتفتح القرص المشفّر' }

    Say ''; Say '[4] قائمة البرامج المثبّتة (لتعرف شو ترجّع)' 'h'
    $apps = New-Object System.Collections.Generic.List[string]
    foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*') {
        foreach ($a in @(Get-ItemProperty -Path $k -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -and -not $_.SystemComponent })) {
            $apps.Add(("$($a.DisplayName)").PadRight(58) + " $($a.DisplayVersion)")
        }
    }
    $apps = @($apps | Sort-Object -Unique)
    try { [System.IO.File]::WriteAllLines((Join-Path $dst 'Installed-Programs.txt'), $apps, (New-Object System.Text.UTF8Encoding $true)); OK ($apps.Count.ToString() + ' برنامج — انحفظت القائمة بـ Installed-Programs.txt') } catch { }
    $wg = Get-Winget
    if ($wg) { try { [void](Run-Exe $wg ('export -o "' + (Join-Path $dst 'winget-apps.json') + '" --accept-source-agreements') -Quiet -TimeoutSec 180); OK 'winget-apps.json — بترجّع فيه برامجك بأمر واحد بعد الفورمات' } catch { } }

    Say ''; Say '[5] نسخ بيانات المحل (بدون أي ملف تنفيذي)' 'h'
    $copied = 0; $bytes = 0L
    $sets = @(
        @{ src = $LogDir; name = 'Logs'; filt = '*.txt', '*.json', '*.csv', '*.log', '*.reg' },
        @{ src = (Join-Path $Root 'Docs'); name = 'Docs'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\Customer'); name = 'Backups-Customer'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\Database'); name = 'Backups-Database'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\IMEI-NVRAM'); name = 'Backups-IMEI-NVRAM'; filt = '*.*' },
        @{ src = (Join-Path $Root 'Backups\EFS'); name = 'Backups-EFS'; filt = '*.*' })
    $skipExt = '.exe', '.dll', '.sys', '.scr', '.ocx', '.cpl', '.msi', '.com'
    foreach ($s in $sets) {
        if (-not (Test-Path -LiteralPath $s.src)) { continue }
        $out = Join-Path $dst $s.name
        foreach ($f in @(Get-ChildItem -LiteralPath $s.src -Recurse -File -ErrorAction SilentlyContinue)) {
            if (Stopping) { break }
            if ($skipExt -contains $f.Extension.ToLower()) { continue }
            $rel = $f.FullName.Substring($s.src.Length).TrimStart('\')
            $to = Join-Path $out $rel
            try {
                New-Item -ItemType Directory -Path (Split-Path $to -Parent) -Force | Out-Null
                Copy-Item -LiteralPath $f.FullName -Destination $to -Force -ErrorAction Stop
                $copied++; $bytes += $f.Length
            } catch { }
        }
    }
    OK ("انتسخ " + $copied + " ملف  (" + (Fmt-GB $bytes) + ")  إلى: " + $dst)
    NOTE 'كل هالملفات بيانات (نصوص وصور وصور أقسام) — فيروس Floxif ما بيصيب هالأنواع'

    Say ''; Say '[6] ملفات تنفيذية بمجلد المحطة — لا تنسخها، نزّلها من جديد' 'h'
    $exe = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Include '*.exe', '*.dll', '*.sys', '*.msi' -ErrorAction SilentlyContinue)
    if ($exe.Count) {
        WARN ($exe.Count.ToString() + ' ملف تنفيذي داخل ' + $Root)
        foreach ($g in @($exe | Group-Object { $_.DirectoryName } | Sort-Object Count -Descending | Select-Object -First 12)) { Say ('      ' + $g.Count.ToString().PadLeft(4) + '   ' + $g.Name) 'dim' }
        try { [System.IO.File]::WriteAllLines((Join-Path $dst 'Executables-DO-NOT-COPY.txt'), @($exe | ForEach-Object { $_.FullName }), (New-Object System.Text.UTF8Encoding $true)) } catch { }
        NOTE 'القائمة الكاملة: Executables-DO-NOT-COPY.txt — هدول بيتنزّلوا من مواقعهم الرسمية بعد الفورمات'
    } else { OK 'ما في ملفات تنفيذية بمجلد المحطة' }

    Say ''; Say '[7] الاشتراكات والدونغلات' 'h'
    NOTE 'TR Tools PRO: الترخيص مربوط ببصمة الجهاز (HWID) — راسل الدعم قبل الفورمات واطلب إعادة ربط، ولا تكرّر محاولات التفعيل بعدها'
    NOTE 'Chimera / DFT / EFT: مربوطة بالدونغل والحساب — بس أعد تثبيت البرنامج وسجّل دخول'
    try {   # the config lives with the host, so read it from disk
        $cfgF = Join-Path $LogDir 'ALYMAN-Config.json'
        if (Test-Path -LiteralPath $cfgF) {
            $cj = Get-Content -LiteralPath $cfgF -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($sp in @($cj.subs.PSObject.Properties)) { if ("$($sp.Value)") { Say ('      ' + $sp.Name + ' : ينتهي ' + $sp.Value) 'dim' } }
        }
    } catch { }

    Prog ''
    Say ''
    OK ('كل شي جاهز بمجلد واحد: ' + $dst)
    NOTE 'انسخ هذا المجلد على فلاشة أو قرص خارجي قبل ما تبلّش الفورمات'
    Summary
    Save-Report 'PRE-FORMAT-REPORT.txt'
    try { Copy-Item -LiteralPath (Join-Path $LogDir 'PRE-FORMAT-REPORT.txt') -Destination $dst -Force -ErrorAction SilentlyContinue } catch { }
    Emit 'open' (Join-Path $dst 'Installed-Programs.txt')
}

