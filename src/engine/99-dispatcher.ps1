# ------------------------------------------------------------ the dispatcher
$AllTasks = @{
    'full'         = { T-FullCheck };      'hardware'  = { T-Hardware };     'yellow'   = { T-Yellow }
    'usb'          = { T-Usb };            'ports'     = { T-Ports };        'security' = { T-Security }
    'disk'         = { T-Disk };           'battery'   = { T-Battery };      'net'      = { T-Net }
    'fixnow'       = { T-FixNow };         'repair'    = { T-Repair };       'wureset'  = { T-WUReset }
    'netreset'     = { T-NetReset };       'timesync'  = { T-TimeSync };     'spooler'  = { T-Spooler }
    'iconcache'    = { T-IconCache };      'flash'     = { T-Flash };        'win11'    = { T-Win11 }
    'winold'       = { T-WinOld };         'perf'      = { T-Perf };         'startup'  = { T-StartupClean }
    'install'      = { T-Install };        'upgrade'   = { T-Upgrade };      'pins'     = { T-Pins }
    'autoupd'      = { T-AutoUpd };        'drivers'   = { T-Drivers };      'drvbackup'= { T-DrvBackup }
    'drvrestore'   = { T-DrvRestore };     'drvpacks'  = { T-DrvPacks };     'cleanold' = { T-CleanOld }
    'readdev'      = { T-ReadDevice };     'fbinfo'    = { T-FbInfo };       'adb'      = { T-AdbCmd }
    'screenshot'   = { T-Screenshot };     'scrcpy'    = { T-Scrcpy };       'drvpage'  = { T-DrvOpenPage }
    'fixmtp'       = { T-FixMtp };         'watcher'   = { T-InstallWatcher };'unwatch' = { T-Unwatch }
    'fbflash'      = { T-FbFlash };
    'samfix'       = { T-SamsungFix };
    'modewatch'    = { T-ModeWatch };
    'drvhealth'    = { T-DriverHealth };
    'drvfix'       = { T-DriverFix };
    'usbdk'        = { T-UsbDk };          'backup'    = { T-Backup };       'buildexe' = { T-BuildExe }
    'setup'        = { T-Flash; $script:TaskArg='all'; T-Install; T-FixMtp }
    'doctor'       = { T-Doctor };         'devdoctor' = { T-DevDoctor };    'devfix'   = { T-DevFix }
    'filterfix'    = { T-FilterFix };      'av'        = { T-Av };           'restorepoint' = { T-RestorePoint }
    'threats'      = { T-Threats };         'threatlist' = { T-Threats };     'threatclean' = { T-Threats };   'drvclean'  = { T-DrvClean }
    'preformat'    = { T-PreFormat };      'provision' = { T-Provision };    'debloat'  = { T-Debloat }
    'winupdate'    = { T-WinUpdate };      'devheal'   = { T-DevHeal };       'drvweb'   = { T-DrvWeb }
    'drvmodes'     = { T-DrvModes };      'drvbind'   = { T-DrvBind }
    'usbmtp'       = { T-UsbMtp };        'export'    = { T-Export };        'pcseen'   = { T-PcSeen }
}
function Invoke-Task([string]$key, [string]$arg) {
    $script:TaskArg = $arg
    Emit 'busy' $true
    Write-MainLog "task: $key $arg" 'STEP'
    if ($AllTasks.ContainsKey($key)) {
        try { & $AllTasks[$key] }
        catch { BAD ('خطأ غير متوقّع: ' + $_.Exception.Message + '   [سطر ' + $_.InvocationInfo.ScriptLineNumber + ']'); Write-MainLog "error in $key : $($_.Exception.Message)" 'ERR' }
    } else { BAD ("إجراء غير معروف: " + $key) }
    Write-MainLog "done: $key" 'OK'
    Emit 'busy' $false
    Emit 'done' $key
}
