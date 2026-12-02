
# ------------------------------------------------------------------
#  PHONE NAME - every phone reports its model in its USB descriptor
#  (iProduct, e.g. "RMX3941"), in every mode and even when the screen is
#  locked. Windows hides it behind the driver's generic name ("MTP USB
#  Device", "Android", "USB Composite Device"). Put the real name back.
# ------------------------------------------------------------------
$GenericNames = '^(MTP USB Device|MTP Device|MTP|Android|Android Composite ADB Interface|Android ADB Interface|Android Bootloader Interface|ADB Interface|USB Composite Device|USB Serial Device.*|USB Mass Storage Device|Portable Device|Unknown Device.*|USB Input Device)$'
function Phone-Name([string]$id) {
    if (-not ('AlymanBind' -as [type])) { return '' }
    $bus = ''; $fr = ''
    try { $bus = "$((Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_BusReportedDeviceDesc' -ErrorAction Stop).Data)".Trim() } catch { }
    try { $fr = "$((Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_FriendlyName' -ErrorAction SilentlyContinue).Data)".Trim() } catch { }
    if (-not $fr) { try { $fr = "$((Get-PnpDevice -InstanceId $id -ErrorAction Stop).FriendlyName)".Trim() } catch { } }
    if (-not $bus -or $bus -match $GenericNames -or $bus -eq $fr) { return '' }
    if ($fr -and $fr -notmatch $GenericNames) { return '' }          # a real name is already there
    $kind = $(if ($fr -match 'MTP') { ' (نقل الملفات)' } elseif ($fr -match 'Bootloader') { ' (Fastboot)' } elseif ($fr -match 'ADB') { ' (ADB)' } elseif ($fr -match 'Serial|COM') { ' (COM)' } else { '' })
    $name = $bus + $kind
    if ([AlymanBind]::SetFriendly($id, $name) -eq '') { return $name }
    return ''
}
# every phone interface that is present now
function Phone-NameAll {
    $n = 0
    foreach ($d in @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match "^USB\\VID_($DrvPhoneVid)" -and "$($_.FriendlyName)" -match $GenericNames })) {
        if (Phone-Name "$($d.InstanceId)") { $n++ }
    }
    return $n
}

# ADB authorised + phone in "charging only": switch it to file transfer from the PC (works on a locked screen)
function T-UsbMtp {
    Head 'تشغيل نقل الملفات من الكمبيوتر (عن طريق ADB)'
    $st = Adb-State
    if ($st -notin @('ok', 'recovery')) { WARN 'ADB مش متصل أو مش مسموح — فعّل «تصحيح USB» ووافق على الكمبيوتر مرة وحدة'; return }
    $r = Adb-Run 'shell svc usb setFunctions mtp,adb' -Quiet -TimeoutSec 20
    Start-Sleep -Seconds 3
    $r2 = Adb-Run 'shell getprop sys.usb.config' -Quiet -TimeoutSec 10
    $cfg = "$(@($r2.Lines) -join ' ')".Trim()
    if ($cfg -match 'mtp') { OK ('الجوال صار بوضع نقل الملفات (' + $cfg + ')'); Start-Sleep -Seconds 2; $n = Phone-NameAll; if ($n) { OK ('اسم الجوال ظهر على ' + $n + ' واجهة') } }
    else { WARN ('الجوال رفض التبديل (' + $cfg + ') — بعض الأجهزة بتطلب فتح القفل مرة') }
}

