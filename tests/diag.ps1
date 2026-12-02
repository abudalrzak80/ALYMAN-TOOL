# temporary: run one engine task in-process on Windows PowerShell 5.1 and print the full exception
$root = Split-Path -Parent $PSScriptRoot
$text = [IO.File]::ReadAllText((Join-Path $root 'dist\ALYMAN.ps1'), [Text.Encoding]::UTF8)
$ast = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$null, [ref]$null)
$eng = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($n.Left)" -eq '$Engine' }, $false)
$work = Join-Path $env:TEMP 'alyman-diag'; New-Item -ItemType Directory -Force -Path $work | Out-Null
$Ctx = @{ Ver = 'diag'; Root = $work; AppPath = ''; AppDir = $work; IsExe = $false; LogDir = (Join-Path $work 'Logs'); ToolDir = (Join-Path $work 'Tools'); DrvDir = (Join-Path $work 'Drivers'); BkRoot = (Join-Path $work 'B'); DocDir = $work }
New-Item -ItemType Directory -Force -Path $Ctx.LogDir | Out-Null
$Sync = [hashtable]::Synchronized(@{ Q = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'; Stop = $false; Proc = $null })
$sb = [scriptblock]::Create($eng.Right.Expression.ScriptBlock.Extent.Text.Trim().TrimStart('{').TrimEnd('}'))
. $sb
foreach ($t in 'T-DriverHealth') {
    Write-Host "==== $t"
    try { & $t; Write-Host 'OK' }
    catch {
        Write-Host ('MESSAGE: ' + $_.Exception.Message)
        Write-Host ('SCRIPT STACK:'); Write-Host $_.ScriptStackTrace
        Write-Host ('POSITION:'); Write-Host $_.InvocationInfo.PositionMessage
        Write-Host ('EXCEPTION:'); Write-Host ($_.Exception.ToString())
    }
}
$it = $null; while ($Sync.Q.TryDequeue([ref]$it)) { if ($it.k -ne 'line' -and $it.k -ne 'prog') { Write-Host ("event " + $it.k + " : " + (@($it.d).Count)) } }
