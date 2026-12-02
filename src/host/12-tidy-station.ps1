# ---------------------------------------------------------------- one-file install: tidy the station folder
# The tool now lives in ONE file (ALYMAN.cmd). Older builds and their side files go to the
# Recycle Bin (recoverable). Customer data, backups, drivers, reports and docs are never touched.
$script:TidyNotes = New-Object System.Collections.Generic.List[string]
function Tidy-Station {
    $root = $Ctx.Root
    if (-not (Test-Path -LiteralPath (Join-Path $root 'ALYMAN.cmd'))) { return }
    if ($Ctx.AppDir -and $Ctx.AppDir.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) { return }   # only when running from the installed copy
    try { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction Stop } catch { return }
    # v10.6: report only — the technician decides what is deleted
    $left = New-Object System.Collections.Generic.List[string]
    foreach ($rel in 'ALYMAN.bat', 'ALYMAN.ps1', 'Tools\ALYMAN.exe', 'Tools\ALYMAN.ps1', 'Tools\ALYMAN-Station.cfg', 'Tools\_OLD', 'Logs\ALYMAN-Toolbox.log') {
        if (Test-Path -LiteralPath (Join-Path $root $rel)) { $left.Add($rel) }
    }
    if ($left.Count) { $script:TidyNotes.Add('ملفات من النسخة القديمة لسا موجودة (ما انحذفت — احذفها إنت إذا بدك): ' + ($left -join ' · ')) }
    # desktop shortcut to the one file
    try {
        $target = Join-Path $root 'ALYMAN.cmd'
        $ico = Join-Path $root 'Docs\alyman.ico'
        $ws = New-Object -ComObject WScript.Shell
        foreach ($dt in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('CommonDesktopDirectory')) | Where-Object { $_ } | Select-Object -Unique) {
            # the old one (same target, old name) goes; the name is exactly "Alyman tech"
            foreach ($old in @(Get-ChildItem -LiteralPath $dt -Filter '*.lnk' -File -ErrorAction SilentlyContinue | Where-Object { $_.BaseName -match '^(?i)alyman' -and $_.Name -cne 'Alyman tech.lnk' })) {
                try { if ("$($ws.CreateShortcut($old.FullName).TargetPath)" -eq $target) { Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue } } catch { }
            }
        }
        $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Alyman tech.lnk'
        $sc = $ws.CreateShortcut($lnk)
        $wantIco = $(if (Test-Path -LiteralPath $ico) { $ico + ',0' } else { "$env:SystemRoot\System32\shell32.dll,22" })
        if ("$($sc.TargetPath)" -ne $target -or "$($sc.IconLocation)" -ne $wantIco) { $sc.TargetPath = $target; $sc.WorkingDirectory = $root; $sc.WindowStyle = 7; $sc.Description = 'Alyman tech'; $sc.IconLocation = $wantIco; $sc.Save(); $script:TidyNotes.Add('أيقونة «Alyman tech» على سطح المكتب') }
    } catch { }
}
if (-not $Dev) { try { Tidy-Station } catch { } }

