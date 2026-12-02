# ==================================================================
#  PC  -  OPTIMISE
# ==================================================================
function T-Flash {
    Head 'إعدادات ويندوز الخاصة بالتفليش'
    [void](SetReg 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' 'SearchOrderConfig' 0)
    [void](SetReg 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' 'ExcludeWUDriversInQualityUpdate' 1)
    OK 'ويندوز أبديت ممنوع من استبدال تعاريف الجوالات'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' 'HiberbootEnabled' 0); OK 'Fast Startup مطفي'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' 'Enabled' 0); OK 'Memory Integrity مطفي'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' 'LongPathsEnabled' 1)
    [void](SetReg 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'HideFileExt' 0)
    [void](SetReg 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'Hidden' 1)
    OK 'المسارات الطويلة + إظهار الامتدادات والملفات المخفية'
    foreach ($a in @('-setactive SCHEME_MIN', '-change -standby-timeout-ac 0', '-change -disk-timeout-ac 0', '/SETACVALUEINDEX SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0', '/SETACTIVE SCHEME_CURRENT')) { [void](Run-Exe 'powercfg.exe' $a -Quiet -TimeoutSec 30) }
    OK 'خطة High performance + USB Selective Suspend مطفي'
    $n = 0; $tot = 0
    Get-CimInstance -ClassName MSPower_DeviceEnable -Namespace root\wmi -ErrorAction SilentlyContinue | ForEach-Object { if ($_.InstanceName -match 'USB') { $tot++; if ($_.Enable -ne $false) { try { Set-CimInstance -InputObject $_ -Property @{ Enable = $false } -ErrorAction Stop; $n++ } catch { } } } }
    OK ("توفير طاقة USB مطفي على " + $n + " من " + $tot + " هاب")
    try {
        $net35 = Get-WindowsOptionalFeature -Online -FeatureName NetFx3 -ErrorAction Stop
        if ($net35.State -ne 'Enabled') { Say '  تفعيل .NET 3.5 (ممكن ياخد دقائق)...' 'dim'; Enable-WindowsOptionalFeature -Online -FeatureName NetFx3 -All -NoRestart -ErrorAction Stop | Out-Null }
        OK '.NET Framework 3.5 مفعّل'
    } catch { WARN '.NET 3.5 — فعّله يدوياً من Windows Features' }
    foreach ($s in 'SCardSvr', 'ScDeviceEnum', 'WpdBusEnum') { if (Get-Service -Name $s -ErrorAction SilentlyContinue) { Set-Service -Name $s -StartupType Automatic -ErrorAction SilentlyContinue; Start-Service -Name $s -ErrorAction SilentlyContinue } }
    OK 'خدمات الدونغلات والجوالات شغّالة'
    $added = 0
    foreach ($p in @($Root, "${env:ProgramFiles}\ChimeraTool", "${env:ProgramFiles(x86)}\ChimeraTool", "${env:ProgramFiles(x86)}\DFT Pro", "${env:ProgramFiles(x86)}\EFT Dongle", "${env:ProgramFiles(x86)}\TR Tools")) {
        if (Test-Path $p) { try { Add-MpPreference -ExclusionPath $p -ErrorAction Stop; $added++ } catch { } }
    }
    OK ("استثناءات Defender لمجلدات الأدوات فقط: " + $added + "  (الحماية نفسها شغّالة)")
    foreach ($f in 'Drivers\Qualcomm', 'Drivers\MediaTek', 'Drivers\Unisoc-SPD', 'Drivers\Samsung', 'Drivers\Xiaomi', 'Drivers\Google-ADB', 'Drivers\Apple', 'Drivers\Dongle', 'Firmware\Samsung', 'Firmware\Xiaomi', 'Firmware\MTK', 'Firmware\Other', 'Backups\IMEI-NVRAM', 'Backups\EFS', 'Backups\Customer', 'Backups\Drivers', 'Logs', 'Portable', 'Docs') {
        New-Item -ItemType Directory -Path (Join-Path $Root $f) -Force | Out-Null
    }
    OK ("شجرة مجلدات المحطة جاهزة: " + $Root)
    NOTE 'بعض الإعدادات تحتاج إعادة تشغيل'
}

function T-Win11 {
    Head 'تحسين ويندوز 11'
    Say '[1/5] VBS / عزل النواة' 'h'
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard' 'EnableVirtualizationBasedSecurity' 0)
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard' 'RequirePlatformSecurityFeatures' 0)
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' 'Enabled' 0)
    [void](SetReg 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\CredentialGuard' 'Enabled' 0)
    [void](Run-Exe 'bcdedit.exe' '/set hypervisorlaunchtype off' -Quiet -TimeoutSec 30)
    OK 'VBS + Memory Integrity + Credential Guard مطفية (تحتاج ريستارت)'
    Say '[2/5] إضافات ويندوز 11' 'h'
    [void](SetReg 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' 'AllowNewsAndInterests' 0)
    [void](SetReg 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' 'TurnOffWindowsCopilot' 1)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' 'EnableTransparency' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'TaskbarDa' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'TaskbarMn' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager' 'SubscribedContent-338388Enabled' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager' 'SilentInstalledAppsEnabled' 0)
    [void](SetReg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' 'VisualFXSetting' 2)
    OK 'Widgets، Copilot، Chat، الشفافية، التطبيقات المقترحة: مطفية'
    Say '[3/5] خدمات التتبع' 'h'
    foreach ($sv in 'DiagTrack', 'dmwappushservice', 'RetailDemo', 'MapsBroker', 'WalletService') {
        if (Get-Service -Name $sv -ErrorAction SilentlyContinue) { Stop-Service $sv -Force -ErrorAction SilentlyContinue; Set-Service $sv -StartupType Disabled -ErrorAction SilentlyContinue }
    }
    OK 'التتبع/العرض/الخرائط مطفية  (Defender، Update، الطباعة، الصوت، USB بدون لمس)'
    Say '[4/5] تنظيف مخزن المكوّنات' 'h'
    [void](Run-Exe 'dism.exe' '/Online /Cleanup-Image /StartComponentCleanup /Quiet' -Quiet -TimeoutSec 1800)
    OK 'انتهى'
    if (Test-Path (Join-Path $env:SystemDrive 'Windows.old')) { NOTE 'يوجد Windows.old — احذفه من «حذف Windows.old» إذا ما بدك ترجع لويندوز القديم' }
    Say '[5/5] إعادة تطبيق إعدادات التفليش' 'h'
    T-Flash
    Say ''; Say '  أعد تشغيل الكمبيوتر الآن' 'warn'
}

function T-WinOld {
    Head 'حذف Windows.old'
    $w = Join-Path $env:SystemDrive 'Windows.old'
    if (-not (Test-Path $w)) { OK 'لا يوجد Windows.old'; return }
    [void](Run-Exe 'takeown.exe' ("/F `"" + $w + "`" /R /A /D Y") -Quiet -TimeoutSec 1200)
    [void](Run-Exe 'icacls.exe' ("`"" + $w + "`" /grant Administrators:F /T /C /Q") -Quiet -TimeoutSec 1200)
    Remove-Item $w -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $w) { WARN 'انحذف جزئياً — كمّله من الإعدادات ← التخزين ← الملفات المؤقتة' } else { OK 'انحذف' }
}

function T-Perf {
    Start-Report 'PERFORMANCE'
    Head 'تنظيف وتحسين الأداء'
    $freed = 0
    foreach ($d in @($env:TEMP, (Join-Path $env:SystemRoot 'Temp'))) {
        if (Test-Path $d) {
            $b = (Get-ChildItem $d -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
            Get-ChildItem $d -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            $a = (Get-ChildItem $d -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
            $freed += [math]::Max([int64]0, [int64]($b - $a))
        }
    }
    try {
        Stop-Service wuauserv -Force -ErrorAction SilentlyContinue
        $wu = Join-Path $env:SystemRoot 'SoftwareDistribution\Download'
        if (Test-Path $wu) { $b = (Get-ChildItem $wu -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum; Get-ChildItem $wu -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue; $freed += $b }
        Start-Service wuauserv -ErrorAction SilentlyContinue
    } catch { }
    NOTE 'سلة المحذوفات ما انلمست — بتفرّغها إنت لما تقرر'
    OK ("تحرّر تقريباً " + [math]::Round($freed / 1MB) + " MB")
    [void](SetReg 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' 'VisualFXSetting' 2); OK 'المؤثرات البصرية على أفضل أداء'
    [void](Run-Exe 'fsutil.exe' 'behavior set DisableDeleteNotify 0' -Quiet -TimeoutSec 30); OK 'TRIM مفعّل للـ SSD'
    foreach ($f in 'Firmware', 'Backups') { $fp = Join-Path $Root $f; if (Test-Path $fp) { [void](Run-Exe 'attrib.exe' ("+I `"" + $fp + "`" /S /D") -Quiet -TimeoutSec 300) } }
    OK 'مجلدات الفيرموير والنسخ مستثناة من فهرسة البحث'
    Head 'أكثر البرامج استهلاكاً للذاكرة'
    Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 8 | ForEach-Object { Say ("  " + ([math]::Round($_.WorkingSet64 / 1MB)).ToString().PadLeft(6) + " MB   " + $_.ProcessName) }
    $os = Get-CimInstance Win32_OperatingSystem
    Say ("  RAM free: " + [math]::Round($os.FreePhysicalMemory / 1MB, 1) + " GB of " + [math]::Round($os.TotalVisibleMemorySize / 1MB, 1) + " GB")
    NOTE 'لا تثبّت برامج "تسريع" أو "تحديث تعاريف" — بتخرب ربط تعاريف الفلاش'
    Save-Report 'Performance-Report.txt'
}


