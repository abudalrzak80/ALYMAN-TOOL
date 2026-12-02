# ---------------------------------------------------------------- clean shutdown
try { $Sync.Exit = $true; $Sync.Stop = $true } catch { }
try { if ($Sync.Proc -and -not $Sync.Proc.HasExited) { $Sync.Proc.Kill() } } catch { }
try { foreach ($p in @($Parked)) { try { $p.ctx.Response.Abort() } catch { } } } catch { }
try { $Listener.Stop(); $Listener.Close() } catch { }
try { Remove-Item -LiteralPath $InstFile -Force -ErrorAction SilentlyContinue } catch { }
foreach ($w in @($W1, $W2)) { try { [void]$w.h.AsyncWaitHandle.WaitOne(1200); $w.ps.Stop(); $w.ps.Dispose(); $w.rs.Close() } catch { } }
try { if ($script:Mx) { $script:Mx.ReleaseMutex(); $script:Mx.Dispose() } } catch { }
