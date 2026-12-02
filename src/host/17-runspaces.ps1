# ---------------------------------------------------------------- runspaces: the task engine and the always-on ambient worker
$Sync.Cmd  = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'
$Sync.Bg   = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'
$Sync.Exit = $false   # set only when the app closes; Stop cancels the current task only
# a scriptblock carries runspace affinity, so it is re-created from text inside each runspace
$EngineText = $Engine.ToString()
$EngineLoop = {
    param($Ctx, $Sync, $EngineText)
    $eng = [scriptblock]::Create($EngineText)
    . $eng
    while (-not $Sync.Exit) {
        $item = $null
        if ($Sync.Cmd.TryDequeue([ref]$item) -and $item) {
            $Sync.Stop = $false
            try { Invoke-Task $item.key $item.arg } catch { $Sync.Q.Enqueue(@{ k = 'line'; t = ('  خطأ: ' + $_.Exception.Message); l = 'err' }); $Sync.Q.Enqueue(@{ k = 'busy'; d = $false }); $Sync.Q.Enqueue(@{ k = 'done'; d = $item.key }) }
        } else { Start-Sleep -Milliseconds 100 }
    }
}
$AmbientLoop = {
    param($Ctx, $Sync, $EngineText)
    $eng = [scriptblock]::Create($EngineText)
    . $eng
    $script:Rep = $null
    function Say([string]$t = '', [string]$l = 'i') { }      # the ambient worker never writes to the console
    try { Start-Ambient } catch { }
}
function New-Worker($loop) {
    $rs = [runspacefactory]::CreateRunspace()
    try { $rs.ApartmentState = 'STA' } catch { }
    $rs.ThreadOptions = 'ReuseThread'
    $rs.Open()
    $ps = [powershell]::Create(); $ps.Runspace = $rs
    [void]$ps.AddScript($loop).AddArgument($Ctx).AddArgument($Sync).AddArgument($EngineText)
    return @{ rs = $rs; ps = $ps; h = $ps.BeginInvoke() }
}
$W1 = New-Worker $EngineLoop
$W2 = New-Worker $AmbientLoop

