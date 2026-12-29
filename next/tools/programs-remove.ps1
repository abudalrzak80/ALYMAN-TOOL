<#
  For the tests only: takes programs off a GitHub runner that brings them along, so that ALYMAN really installs them.
  Never part of the program.
#>
param([Parameter(Mandatory)][string]$Ids)
$ErrorActionPreference = 'Stop'
$names = @{
    vc2010 = '^Microsoft Visual C\+\+ 2010 '; vc2012 = '^Microsoft Visual C\+\+ 2012 Redistributable'; vc2013 = '^Microsoft Visual C\+\+ 2013 Redistributable'
    vc2015 = '^Microsoft Visual C\+\+ (v14|20(1[5-9]|2\d)(-20\d\d)?) Redistributable'; '7zip' = '^7-Zip'; chrome = '^Google Chrome$'; firefox = '^Mozilla Firefox'
    net8 = '^Microsoft Windows Desktop Runtime (- )?8\.'; net10 = '^Microsoft Windows Desktop Runtime (- )?10\.'
}
$keys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
foreach ($id in $Ids -split ',') {
    if ($id -eq 'net35') {
        dism.exe /Online /Disable-Feature /FeatureName:NetFx3 /NoRestart /Quiet
        Write-Host "switched .NET Framework 3.5 off: $LASTEXITCODE"
        dism.exe /Online /Get-FeatureInfo /FeatureName:NetFx3 | Select-String 'State'
        # its key only goes with the restart a runner cannot make; without the value it counts as not there
        foreach ($k in 'HKLM:\SOFTWARE\Microsoft', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft') { Set-ItemProperty "$k\NET Framework Setup\NDP\v3.5" Install 0 -Type DWord -ErrorAction SilentlyContinue }
        $global:LASTEXITCODE = 0
        continue
    }
    if (-not $names[$id]) { continue }
    $found = Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -match $names[$id] }
    foreach ($p in $found) {
        $product = $p.PSChildName
        $quiet = if ($p.PSObject.Properties['QuietUninstallString']) { $p.QuietUninstallString } else { $null }
        if ($product -match '^\{[0-9A-F-]{36}\}$' -and -not $quiet) { $exe = 'msiexec.exe'; $with = "/x $product /qn /norestart IGNOREDEPENDENCIES=ALL" }
        elseif ($quiet) { $null = $quiet -match '^"([^"]+)"\s*(.*)$'; $exe = $Matches[1]; $with = $Matches[2] }
        else { $exe = $p.UninstallString.Trim('"'); $with = '/S' }
        Write-Host "removing $($p.DisplayName): $exe $with"
        $r = Start-Process -FilePath $exe -ArgumentList $with -Wait -PassThru
        Write-Host "  ended with $($r.ExitCode)"
    }
}
