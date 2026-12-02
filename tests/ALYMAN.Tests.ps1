# Pester 5 tests. Run on Windows (CI does this on every push):
#     Invoke-Pester -Path tests -Output Detailed
# Works on Windows PowerShell 5.1 (what the shop PC runs) and PowerShell 7.

BeforeDiscovery {
    $script:Root = Split-Path -Parent $PSScriptRoot
    $script:PsFiles = @(Get-ChildItem -Path (Join-Path $script:Root 'src') -Filter *.ps1 -Recurse | ForEach-Object { @{ Path = $_.FullName; Name = $_.Name } })
}

BeforeAll {
    $script:Root = Split-Path -Parent $PSScriptRoot
    $script:Engine = Join-Path $script:Root 'src\engine'
    # Always read sources as UTF-8: Windows PowerShell 5.1 reads a BOM-less file as ANSI,
    # which garbles Arabic text and can even turn bytes into curly quotes that end a string.
    function Get-Utf8([string]$path) { return [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
    function Get-ParseErrors([string]$path) {
        $tokens = $null; $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseInput((Get-Utf8 $path), [ref]$tokens, [ref]$errors)
        return @($errors)
    }
    function Get-Src([string]$name) { return [scriptblock]::Create((Get-Utf8 (Join-Path $script:Engine $name))) }
}

Describe 'PowerShell syntax' {
    It 'parses <Name> with no errors' -TestCases $script:PsFiles {
        param($Path, $Name)
        $e = Get-ParseErrors $Path
        ($e | ForEach-Object { "line $($_.Extent.StartLineNumber): $($_.Message)" }) -join "`n" | Should -BeNullOrEmpty
    }
    It 'parses the built dist\ALYMAN.ps1 with no errors' {
        $p = Join-Path $script:Root 'dist\ALYMAN.ps1'
        Test-Path $p | Should -BeTrue
        $e = Get-ParseErrors $p
        ($e | Select-Object -First 5 | ForEach-Object { "line $($_.Extent.StartLineNumber): $($_.Message)" }) -join "`n" | Should -BeNullOrEmpty
    }
    It 'builds the engine scriptblock in one piece' {
        $p = Join-Path $script:Root 'dist\ALYMAN.ps1'
        $ast = [System.Management.Automation.Language.Parser]::ParseInput((Get-Utf8 $p), [ref]$null, [ref]$null)
        $eng = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($n.Left)" -eq '$Engine' }, $false)
        $eng | Should -Not -BeNullOrEmpty
        $inner = @($eng.Right.Expression.ScriptBlock.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] })
        $inner.Count | Should -BeGreaterThan 150
    }
}

Describe 'Phone identification by USB ID' {
    BeforeAll { . (Get-Src '04-phone-helpers.ps1') }

    It '<Id> is <Want>' -TestCases @(
        @{ Id = 'USB\VID_0E8D&PID_0003\5&1A2B';          Want = 'MediaTek BROM' }
        @{ Id = 'USB\VID_0E8D&PID_2000\5&1A2B';          Want = 'MediaTek Preloader' }
        @{ Id = 'USB\VID_0E8D&PID_2001\5&1A2B';          Want = 'MediaTek DA' }
        @{ Id = 'USB\VID_0E8D&PID_2007\5&1A2B';          Want = 'MediaTek META' }
        @{ Id = 'USB\VID_05C6&PID_9008\5&1A2B';          Want = 'Qualcomm EDL 9008' }
        @{ Id = 'USB\VID_05C6&PID_900E\5&1A2B';          Want = 'Qualcomm Dump 900E' }
        @{ Id = 'USB\VID_04E8&PID_685D\R58M12345';       Want = 'Samsung Download Mode' }
        @{ Id = 'USB\VID_04E8&PID_6860&MI_00\6&2';       Want = 'Samsung  (MTP' }
        @{ Id = 'USB\VID_1782&PID_4D00\5&1';             Want = 'Unisoc/SPD Download' }
        @{ Id = 'USB\VID_18D1&PID_D00D\abc123';          Want = 'Fastboot' }
        @{ Id = 'USB\VID_18D1&PID_4EE0\abc123';          Want = 'Fastboot' }
        @{ Id = 'USB\VID_18D1&PID_D001\abc123';          Want = 'Google ADB Sideload' }
        @{ Id = 'USB\VID_05AC&PID_1227\000';             Want = 'Apple DFU' }
        @{ Id = 'USB\VID_05AC&PID_1281\000';             Want = 'Apple Recovery' }
        @{ Id = 'USB\VID_05AC&PID_12A8\000';             Want = 'Apple iPhone' }
        @{ Id = 'USB\VID_2717&PID_FF48\abc';             Want = 'Xiaomi' }
        @{ Id = 'USB\VID_339B&PID_107E\abc';             Want = 'Honor' }
        @{ Id = 'USB\VID_22B8&PID_2E81\abc';             Want = 'Motorola' }
        @{ Id = 'USB\VID_2207&PID_350A\abc';             Want = 'Rockchip' }
        @{ Id = 'usb\vid_0e8d&pid_2000\lowercase';       Want = 'MediaTek Preloader' }
    ) {
        param($Id, $Want)
        Phone-Mode $Id | Should -BeLike ($Want + '*')
    }
    It 'returns nothing for a mouse or a keyboard' {
        Phone-Mode 'USB\VID_046D&PID_C52B\5&1' | Should -BeNullOrEmpty
        Phone-Mode '' | Should -BeNullOrEmpty
    }
    It 'keeps every exact PID above the bare VID of the same vendor' {
        for ($i = 0; $i -lt $PhoneModes.Count; $i++) {
            $vid = [regex]::Match($PhoneModes[$i][0], 'VID_[0-9A-F]{4}').Value
            if ($PhoneModes[$i][0] -ne $vid) { continue }            # a bare-VID line
            for ($j = $i + 1; $j -lt $PhoneModes.Count; $j++) {
                $PhoneModes[$j][0] | Should -Not -BeLike ($vid + '&PID*') -Because "line $j would never be reached"
            }
        }
    }
}

Describe 'Chip platform from getprop' {
    BeforeAll { . (Get-Src '20-phone.ps1') }
    It '<Plat> / <Chip> is <Want>' -TestCases @(
        @{ Plat = 'mt6789';     Chip = '';         Want = 'mtk' }
        @{ Plat = 'kalama';     Chip = 'SM8550';   Want = 'qc' }
        @{ Plat = 'ums9230';    Chip = '';         Want = 'spd' }
        @{ Plat = 'exynos9820'; Chip = '';         Want = 'exynos' }
        @{ Plat = 'zuma';       Chip = '';         Want = 'tensor' }
        @{ Plat = 'gs201';      Chip = '';         Want = 'tensor' }
        @{ Plat = 'kirin990';   Chip = '';         Want = 'kirin' }
        @{ Plat = '';           Chip = '';         Want = 'other' }
    ) {
        param($Plat, $Chip, $Want)
        Detect-Plat $Plat $Chip | Should -Be $Want
    }
}

Describe 'Driver hints and families for each mode' {
    BeforeAll {
        . (Get-Src '22-flash-mode-watcher.ps1')
        . (Get-Src '40-device-doctor.ps1')
    }
    It '<Mode> -> family <Fam>' -TestCases @(
        @{ Mode = 'MediaTek Preloader';     Fam = 'mtk' }
        @{ Mode = 'Qualcomm EDL 9008';      Fam = 'qc' }
        @{ Mode = 'Samsung Download Mode';  Fam = 'samsung' }
        @{ Mode = 'Unisoc/SPD Download';    Fam = 'spd' }
        @{ Mode = 'Fastboot';               Fam = 'adb' }
        @{ Mode = 'Honor  (HDB / MTP)';     Fam = 'huawei' }
        @{ Mode = 'Apple DFU';              Fam = 'apple' }
        @{ Mode = 'Motorola';               Fam = 'adb' }
    ) {
        param($Mode, $Fam)
        Mode-Family $Mode | Should -Be $Fam
        Mode-DriverHint $Mode | Should -Not -BeNullOrEmpty
    }
}

Describe 'Driver store list (pnputil) on any Windows language' {
    BeforeAll {
        . (Get-Src '23-driver-health.ps1')
        $script:Sample = @()
        function Run-Exe { param($File, $Arguments, $TimeoutSec, [switch]$Quiet) return [pscustomobject]@{ Code = 0; Lines = $script:Sample } }
    }
    It 'reads English output' {
        $script:Sample = @(
            'Microsoft PnP Utility', '',
            'Published Name:     oem0.inf', 'Original Name:      prnms009.inf', 'Provider Name:      Microsoft', 'Class Name:         Printers',
            'Class GUID:         {4d36e979-e325-11ce-bfc1-08002be10318}', 'Driver Version:     06/21/2006 10.0.19041.1', 'Signer Name:        Microsoft Windows', '',
            'Published Name:     oem5.inf', 'Original Name:      ssudmdm.inf', 'Provider Name:      SAMSUNG Electronics Co., Ltd.', 'Class Name:         Modems',
            'Class GUID:         {4d36e96d-e325-11ce-bfc1-08002be10318}', 'Driver Version:     09/21/2022 2.17.16.0', 'Signer Name:        Microsoft Windows Hardware Compatibility Publisher')
        $l = @(Get-DriverPackages)
        $l.Count | Should -Be 2
        $l[1].Published | Should -Be 'oem5.inf'
        $l[1].Original | Should -Be 'ssudmdm.inf'
        $l[1].Provider | Should -Be 'SAMSUNG Electronics Co., Ltd.'
        $l[1].Version | Should -Be '2.17.16.0'
    }
    It 'reads Turkish output (labels translated, date day-first)' {
        $script:Sample = @(
            'Microsoft PnP Yardımcı Programı', '',
            'Yayımlanan Ad:      oem12.inf', 'Özgün Ad:           android_winusb.inf', 'Sağlayıcı Adı:      Google, Inc.', 'Sınıf Adı:          AndroidUsbDeviceClass',
            "Sınıf GUID'si:      {3f966bd9-fa04-4ec5-991c-d326973b5128}", 'Sürücü Sürümü:      28.08.2014 11.0.0.0', 'İmzalayan Adı:      Microsoft Windows Hardware Compatibility Publisher')
        $l = @(Get-DriverPackages)
        $l.Count | Should -Be 1
        $l[0].Provider | Should -Be 'Google, Inc.'
        $l[0].Original | Should -Be 'android_winusb.inf'
        $l[0].Version | Should -Be '11.0.0.0'
    }
    It 'reads Arabic output' {
        $script:Sample = @(
            'الاسم المنشور:      oem7.inf', 'الاسم الأصلي:       cdc-acm.inf', 'اسم الموفر:         MediaTek Inc.', 'اسم الفئة:          Ports',
            'معرّف GUID للفئة:   {4d36e978-e325-11ce-bfc1-08002be10318}', 'إصدار برنامج التشغيل: 2015/01/22 3.0.1504.0', 'اسم الموقّع:        Microsoft Windows Hardware Compatibility Publisher')
        $l = @(Get-DriverPackages)
        $l.Count | Should -Be 1
        $l[0].Provider | Should -Be 'MediaTek Inc.'
        $l[0].Version | Should -Be '3.0.1504.0'
    }
    It 'returns an empty list when pnputil prints nothing' {
        $script:Sample = @()
        @(Get-DriverPackages).Count | Should -Be 0
    }
}
