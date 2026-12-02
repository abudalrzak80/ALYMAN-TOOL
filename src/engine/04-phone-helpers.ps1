# ------------------------------------------------------------ phone helpers
function Adb-Path {
    $a = Find-Cli 'adb'
    if (-not $a) { BAD 'adb غير موجود — ثبّته من: الكمبيوتر ← البرامج والتعاريف ← «برامج الجوال»' }
    return $a
}
function Adb-Run([string]$a, [switch]$Quiet, [int]$TimeoutSec = 120) {
    $x = Adb-Path; if (-not $x) { return $null }
    if ($script:AdbSerial -and $a -notmatch '^\s*(devices|kill-server|start-server|version|-s\s)') { $a = '-s ' + $script:AdbSerial + ' ' + $a }
    return (Run-Exe $x $a -Quiet:$Quiet -TimeoutSec $TimeoutSec)
}
function Fb-Run([string]$a, [switch]$Quiet, [int]$TimeoutSec = 60) {
    $x = Find-Cli 'fastboot'
    if (-not $x) { BAD 'fastboot غير موجود — يأتي مع Platform Tools'; return $null }
    return (Run-Exe $x $a -Quiet:$Quiet -TimeoutSec $TimeoutSec)
}
function Adb-State {
    $r = Adb-Run 'devices' -Quiet -TimeoutSec 30
    if (-not $r) { return 'noadb' }
    $l = @($r.Lines | Where-Object { $_ -match '^\S+\s+(device|unauthorized|offline|recovery|sideload)\s*$' })
    if ($l.Count -eq 0) { $script:AdbSerial = ''; return 'none' }
    # several phones on one PC: work on the first ready one, and say which
    $first = @($l | Where-Object { $_ -match '\sdevice\s*$' } | Select-Object -First 1)
    $one = if ($first.Count) { $first[0] } else { $l[0] }
    if ($l.Count -gt 1) {
        $ser = ($one -split '\s+')[0]
        if ($script:AdbSerial -ne $ser) { NOTE ('موصول ' + $l.Count + ' أجهزة ADB — عم اشتغل على: ' + $ser + '  (افصل الباقي لتختار غيره)') }
        $script:AdbSerial = $ser
    } else { $script:AdbSerial = '' }
    if ($one -match 'unauthorized') { return 'unauthorized' }
    if ($one -match 'offline') { return 'offline' }
    if ($one -match 'recovery') { return 'recovery' }
    if ($one -match 'sideload') { return 'sideload' }
    return 'ok'
}
function Need-Adb {
    $s = Adb-State
    switch ($s) {
        'ok'           { return $true }
        'recovery'     { NOTE 'الجهاز بوضع Recovery'; return $true }
        'noadb'        { return $false }
        'none'         { WARN 'لا يوجد جوال متصل عبر ADB — وصّله وفعّل «تصحيح USB» من خيارات المطوّر' }
        'unauthorized' { WARN 'الجوال غير مُصرَّح — وافق على رسالة «السماح بتصحيح USB» على شاشة الجوال' }
        'offline'      { WARN 'الجوال offline — بدّل الكابل أو اضغط «إعادة تشغيل ADB»' }
        default        { NOTE ("وضع الجهاز: " + $s); return $true }
    }
    return $false
}
# USB ID -> brand / mode. The most specific line wins, so keep exact PIDs above the bare VID.
$PhoneModes = @(
    @('VID_0E8D&PID_0003', 'MediaTek BROM  (وضع الإقلاع الخام)'),
    @('VID_0E8D&PID_2000', 'MediaTek Preloader'),
    @('VID_0E8D&PID_2001', 'MediaTek DA  (أثناء الفلاش)'),
    @('VID_0E8D&PID_200[67]', 'MediaTek META'),
    @('VID_0E8D',          'MediaTek  (VCOM / ADB)'),
    @('VID_05C6&PID_9008', 'Qualcomm EDL 9008'),
    @('VID_05C6&PID_900E', 'Qualcomm Dump 900E'),
    @('VID_05C6&PID_(9091|901D)', 'Qualcomm Diag'),
    @('VID_05C6',          'Qualcomm  (Diag / ADB)'),
    @('VID_04E8&PID_685D', 'Samsung Download Mode  (Odin)'),
    @('VID_04E8',          'Samsung  (MTP / ADB / Modem)'),
    @('VID_1782&PID_4D00', 'Unisoc/SPD Download'),
    @('VID_1782',          'Unisoc/SPD'),
    @('VID_18D1&PID_(D00D|4EE0)', 'Fastboot'),
    @('VID_18D1&PID_D001', 'Google ADB Sideload / Recovery'),
    @('VID_18D1',          'Google / ADB عام'),
    @('VID_05AC&PID_1227', 'Apple DFU'),
    @('VID_05AC&PID_1281', 'Apple Recovery'),
    @('VID_05AC',          'Apple iPhone / iPad'),
    @('VID_2717',          'Xiaomi  (MTP / ADB)'),
    @('VID_12D1',          'Huawei  (HDB / MTP)'),
    @('VID_339B',          'Honor  (HDB / MTP)'),
    @('VID_22D9',          'Oppo / Realme'),
    @('VID_2A70',          'OnePlus'),
    @('VID_2D95',          'Vivo'),
    @('VID_22B8',          'Motorola'),
    @('VID_1004',          'LG'),
    @('VID_0FCE',          'Sony'),
    @('VID_19D2',          'ZTE'),
    @('VID_17EF',          'Lenovo'),
    @('VID_0BB4',          'HTC'),
    @('VID_0B05',          'Asus'),
    @('VID_2E04',          'Nokia (HMD)'),
    @('VID_2207',          'Rockchip  (Loader / MaskROM)'),
    @('VID_1F3A',          'Allwinner FEL'),
    @('VID_2B23|USBDK',    'UsbDk (Chimera)')
)
function Phone-Mode([string]$id) {
    $u = "$id".ToUpper()
    foreach ($m in $PhoneModes) { if ($u -match $m[0]) { return $m[1] } }
    return $null
}

