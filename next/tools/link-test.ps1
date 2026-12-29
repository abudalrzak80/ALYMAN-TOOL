# «الربط مع Claude» on a real Windows: the published exe beside the clock with the link on, and Claude's side played by
# this script through both helpers, exactly as Claude's apps start them. Checks the answers, who is let in, the click a
# repair needs, that ALYMAN may close and come back under a running helper, and that the open link costs nothing.
param([Parameter(Mandatory)][string]$Exe, [string]$Shot = '')
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8
$station = Join-Path $env:SystemDrive ('alyman-link-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $station | Out-Null
$app = Join-Path $station 'ALYMAN.exe'
Copy-Item $Exe $app
[IO.File]::WriteAllText((Join-Path $station 'settings.json'), '{ "autoHeal": false, "claudeLink": true }', $utf8)
[IO.File]::WriteAllText((Join-Path $station '.mcp.json'), '{ "mcpServers": { "mine": { "command": "x" } } }', $utf8)

Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class Win {
  public delegate bool Each(IntPtr h, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, Each e, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern IntPtr PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [StructLayout(LayoutKind.Sequential)] public struct Label { public IntPtr Sid; public int Attributes; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct Startup { public int cb; public string a, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
  [StructLayout(LayoutKind.Sequential)] public struct Info { public IntPtr process, thread; public int pid, tid; }
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferCreateLevel(int scope, int level, int flags, out IntPtr h, IntPtr r);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferComputeTokenFromLevel(IntPtr level, IntPtr from, out IntPtr token, int flags, IntPtr r);
  [DllImport("kernel32.dll")] static extern int WaitForSingleObject(IntPtr h, int ms);
  [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSidToSid(string s, out IntPtr sid);
  [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr sid);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr t, int cls, ref Label l, int n);
  [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessAsUser(IntPtr t, string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, int flags, IntPtr env, string dir, ref Startup s, out Info i);
  static void Must(bool ok) { if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }
  /// Runs it with what every ordinary program of an administrator gets: administrators for deny only, medium integrity.
  public static int RunPlain(string cmd, int ms) {
    IntPtr level, r, sid; Must(SaferCreateLevel(2, 0x20000, 1, out level, IntPtr.Zero)); Must(SaferComputeTokenFromLevel(level, IntPtr.Zero, out r, 0, IntPtr.Zero));
    Must(ConvertStringSidToSid("S-1-16-8192", out sid)); var l = new Label { Sid = sid, Attributes = 0x20 }; Must(SetTokenInformation(r, 25, ref l, Marshal.SizeOf(l) + GetLengthSid(sid)));
    var s = new Startup(); s.cb = Marshal.SizeOf(s); Info i; Must(CreateProcessAsUser(r, null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, null, ref s, out i));
    int code = -1; if (WaitForSingleObject(i.process, ms) == 0) GetExitCodeProcess(i.process, out code); return code; }
  public static IntPtr Child(IntPtr h, string text) { IntPtr found = IntPtr.Zero;
    EnumChildWindows(h, (c, l) => { var s = new StringBuilder(200); GetWindowText(c, s, 200); if (s.ToString() == text) { found = c; return false; } return true; }, IntPtr.Zero); return found; }
}
'@
$bad = [Collections.Generic.List[string]]::new()
function Check([bool]$ok, [string]$what) { if ($ok) { "  ok   $what" } else { "  BAD  $what"; $bad.Add($what) } }
function WaitFor([scriptblock]$ok, [int]$sec) { for ($i = 0; $i -lt $sec * 5; $i++) { if (& $ok) { return $true }; Start-Sleep -Milliseconds 200 }; $false }
function Helper([string]$file, [string[]]$with) {
  $i = [Diagnostics.ProcessStartInfo]::new($file)
  foreach ($a in $with) { $i.ArgumentList.Add($a) }
  $i.UseShellExecute = $false; $i.CreateNoWindow = $true; $i.WorkingDirectory = $env:TEMP
  $i.RedirectStandardInput = $i.RedirectStandardOutput = $true
  $i.StandardInputEncoding = $i.StandardOutputEncoding = $utf8
  [Diagnostics.Process]::Start($i)
}
$script:n = 0
function Send($p, [string]$method, $params) {
  $script:n++
  $p.StandardInput.WriteLine((@{ jsonrpc = '2.0'; id = $script:n; method = $method; params = $params } | ConvertTo-Json -Depth 8 -Compress))
  $p.StandardInput.Flush()
}
function Take($p, [int]$sec = 60) {
  $t = $p.StandardOutput.ReadLineAsync()
  if (-not $t.Wait($sec * 1000)) { throw "the helper did not answer in $sec s" }
  if ($null -eq $t.Result) { throw 'the helper closed' }
  $t.Result | ConvertFrom-Json
}
function Ask($p, [string]$method, $params) { Send $p $method $params; $r = Take $p; if ($r.id -ne $script:n) { throw "answer $($r.id) to question $($script:n)" }; $r }
function Tool($p, [string]$name, $with = @{}) { (Ask $p 'tools/call' @{ name = $name; arguments = $with }).result }
$hello = @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'link-test'; version = '1' } }
$caption = 'ALYMAN — Claude بده يصلّح'
function Window { [Win]::FindWindow([NullString]::Value, $caption) }

try {
  'start beside the clock, link on'
  $alyman = Start-Process $app '--tray' -PassThru
  $dir = Join-Path $station 'Claude'
  if (-not (WaitFor { Test-Path '\\.\pipe\alyman-mcp' } 40)) { throw 'the link did not open' }
  $json = Get-Content (Join-Path $station '.mcp.json') -Raw -Encoding utf8 | ConvertFrom-Json
  Check ($json.mcpServers.mine.command -eq 'x') 'the folder''s own server stays in .mcp.json'
  Expand-Archive (Join-Path $dir 'ALYMAN.mcpb') (Join-Path $station 'ext') -Force
  $node = Helper (Get-Command node).Source @((Join-Path $station 'ext\server\index.js'))
  $ps = Helper $json.mcpServers.alyman.command $json.mcpServers.alyman.args

  foreach ($h in @(@{ Name = 'extension (node)'; P = $node }, @{ Name = 'Code folder (Windows PowerShell)'; P = $ps })) {
    $h.Name
    $r = (Ask $h.P 'initialize' $hello).result
    Check ($r.protocolVersion -eq '2025-06-18' -and $r.serverInfo.version -ne '1.0.0') "hello from ALYMAN itself, v$($r.serverInfo.version)"
    $h.P.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $tools = (Ask $h.P 'tools/list' @{}).result.tools
    Check ($tools.Count -eq 5) "$($tools.Count) tools: $($tools.name -join ' ')"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $c = Tool $h.P 'alyman_check'
    $text = $c.content[0].text
    Check (-not $c.isError -and $text.Contains('إصلاحات عامة') -and -not $text.Contains('ما انقرأ')) ('the check answers in {0:N1} s, {1} letters' -f $clock.Elapsed.TotalSeconds, $text.Length)
    if ($h.P -eq $node) { $text -split "`n" | ForEach-Object { "    $_" } }
    Check (-not $text.Contains($env:COMPUTERNAME) -and -not $text.Contains($env:USERNAME)) 'no PC or user name in it'
    Check ((Tool $h.P 'alyman_log' @{ lines = 5 }).content[0].text.Contains('Claude')) 'the log says that Claude asked'
  }
  $first = $true
  do { $t = Tool $node 'alyman_selftest'; if (-not $first) { Start-Sleep 1 }; $first = $false } while ($t.content[0].text.Contains('لسا عم يمشي'))
  Check ($t.content[0].text.Contains('نجح ')) ('self-test: ' + ($t.content[0].text -split "`n")[-1])

  $s = Get-Content (Join-Path $station 'settings.json') -Raw -Encoding utf8 | ConvertFrom-Json
  Check ($s.claudeSeen -and $s.claudeLink -and $s.autoHeal -eq $false) 'ALYMAN remembers that Claude came through'

  'who is let in'
  $q = Join-Path $station 'q.txt'
  [IO.File]::WriteAllText($q, '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"alyman_log","arguments":{"lines":2}}}' + "`n", $utf8)
  $run = "@whoami /groups | findstr /i `"S-1-5-32-544 S-1-16-`" > %1`r`n@type `"$q`" | `"$($json.mcpServers.alyman.command)`" $(($json.mcpServers.alyman.args | ForEach-Object { '"' + $_ + '"' }) -join ' ') >> %1`r`n@echo end >> %1`r`n"
  $cmd = Join-Path $station 'ask.cmd'; [IO.File]::WriteAllText($cmd, $run, $utf8)
  $out1 = Join-Path $station 'plain.txt'; $out2 = Join-Path $env:PUBLIC 'alyman-other.txt'
  # as Claude's app: the same user without administrator rights
  $code = [Win]::RunPlain("cmd.exe /c $cmd $out1", 30000)
  $a = if (Test-Path $out1) { Get-Content $out1 -Raw -Encoding utf8 } else { 'wrote nothing, exit code 0x{0:X8}' -f $code }; "    $a"
  Check ($a.Contains('"isError":false')) 'the same user without administrator rights is answered'
  Check (($a -match 'deny only' -or -not $a.Contains('S-1-5-32-544')) -and $a.Contains('S-1-16-8192')) '…and really had none (medium integrity)'
  # another user of this PC
  $pw = 'Aa1!' + [Guid]::NewGuid().ToString('N')
  $null = New-LocalUser 'alymanother' -Password (ConvertTo-SecureString $pw -AsPlainText -Force)
  try {
    Start-Process cmd.exe "/c $cmd $out2" -Credential ([pscredential]::new("$env:COMPUTERNAME\alymanother", (ConvertTo-SecureString $pw -AsPlainText -Force))) -WorkingDirectory $env:PUBLIC -WindowStyle Hidden
    $null = WaitFor { (Test-Path $out2) -and (Get-Content $out2 -Raw -ErrorAction SilentlyContinue) -match '(?m)^end' } 30
    $a = Get-Content $out2 -Raw -Encoding utf8
    Check ($a.Contains('"isError":true') -and $a.Contains('مسكّر')) 'another Windows user is not let in'
  }
  finally { Remove-LocalUser 'alymanother' }

  'a repair needs a click here'
  $r = Tool $node 'alyman_fix' @{ fixes = @('repair:spooler', 'cmd /c calc') }
  Check ($r.isError -and $r.content[0].text.Contains('cmd /c calc') -and (Window) -eq 0) 'an id that is not on the list is refused, nothing is asked'
  Send $node 'tools/call' @{ name = 'alyman_fix'; arguments = @{ fixes = @('repair:spooler', 'repair:wureset') } }
  Check (WaitFor { (Window) -ne 0 -and [Win]::IsWindowVisible((Window)) } 15) 'the question is on the screen'
  $w = Window; $yes = [Win]::Child($w, 'موافق، صلّح'); $no = [Win]::Child($w, 'لا')
  Check ($yes -ne 0 -and $no -ne 0) 'it has both buttons'
  Start-Sleep 2
  Check ([Win]::IsWindowEnabled($yes)) '«موافق» can be pressed after a moment'
  if ($Shot) {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
    [Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save($Shot)
  }
  $r = Tool $ps 'alyman_fix' @{ fixes = @('repair:spooler') }
  Check ($r.isError) 'a second request waits for the first'
  $null = [Win]::PostMessage($w, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)      # the X
  $r = (Take $node).result
  Check ($r.isError -and $r.content[0].text.Contains('انرفض')) 'closing the question means no'
  Send $node 'tools/call' @{ name = 'alyman_fix'; arguments = @{ fixes = @('repair:spooler') } }
  # asked anew each time: the window of the question before may still be going away, and this one's buttons still coming
  $ready = WaitFor { $w = Window; $w -ne 0 -and ($script:yes = [Win]::Child($w, 'موافق، صلّح')) -ne 0 -and [Win]::IsWindowEnabled($script:yes) } 20
  Check $ready 'the next question is on the screen'
  $null = [Win]::PostMessage($script:yes, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)     # a click on the button
  $r = (Take $node).result
  while ($r.content[0].text.Contains('alyman_job')) { $r = Tool $node 'alyman_job' }
  $r.content[0].text -split "`n" | ForEach-Object { "    $_" }
  Check (-not $r.isError -and $r.content[0].text.Contains('خلص: 1 من 1')) 'approved: it ran, and Claude got its lines'

  'at rest with the link open'
  Start-Sleep 5         # the look at the devices after a repair is over
  $me = Get-CimInstance Win32_Process -Filter "ProcessId=$($alyman.Id)"; $t0 = [DateTime]::UtcNow
  Start-Sleep 25
  $you = Get-CimInstance Win32_Process -Filter "ProcessId=$($alyman.Id)"
  $cpu = (($you.KernelModeTime + $you.UserModeTime) - ($me.KernelModeTime + $me.UserModeTime)) / 1e5 / ([DateTime]::UtcNow - $t0).TotalSeconds
  Check ($cpu -le 0.5) ('ALYMAN uses {0:N2}% of one core' -f $cpu)

  'ALYMAN closes and comes back under the same helpers'
  $alyman.Kill(); $alyman.WaitForExit()
  foreach ($p in $node, $ps) {
    $r = Tool $p 'alyman_check'
    Check ($r.isError -and $r.content[0].text.Contains('مسكّر')) 'closed: one clear sentence'
    Check ((Ask $p 'tools/list' @{}).result.tools.Count -eq 5) 'closed: the tools are still known'
  }
  $alyman = Start-Process $app '--tray' -PassThru
  $null = WaitFor { Test-Path '\\.\pipe\alyman-mcp' } 40
  foreach ($p in $node, $ps) { Check (-not (Tool $p 'alyman_log').isError) 'back again: it answers' }
  foreach ($p in $node, $ps) { $p.StandardInput.Close(); Check ($p.WaitForExit(5000)) 'the helper ends with Claude' }
}
catch { $bad.Add("$_"); $_ | Out-String }
finally {
  Get-Process ALYMAN -ErrorAction SilentlyContinue | Where-Object Path -eq $app | Stop-Process -Force
  foreach ($p in $node, $ps) { if ($p -and -not $p.HasExited) { $p.Kill() } }
  $log = Get-ChildItem (Join-Path $station 'logs') -Filter *.log -ErrorAction SilentlyContinue
  if ($log) { '--- log'; Get-Content $log.FullName -Encoding utf8 | Select-String 'Claude|ERR|WRN' | Select-Object -Last 40 | ForEach-Object { $_.Line } }
}
if ($bad.Count) { throw ($bad -join "`n") }
