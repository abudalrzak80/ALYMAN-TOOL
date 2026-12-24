# Carries one JSON line at a time between Claude Code (stdin/stdout) and the ALYMAN that runs on this PC (a named pipe).
# It decides nothing and keeps nothing. While ALYMAN is closed it answers from offline.json. Written by ALYMAN.
param([string]$Pipe = 'alyman-mcp')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$utf8 = New-Object System.Text.UTF8Encoding $false
$stdin = New-Object System.IO.StreamReader ([Console]::OpenStandardInput()), $utf8
$stdout = New-Object System.IO.StreamWriter ([Console]::OpenStandardOutput()), $utf8
$stdout.NewLine = "`n"
$stdout.AutoFlush = $true
$offline = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'offline.json'), $utf8) | ConvertFrom-Json

function Ask([string]$line, [int]$waitMs) {
  # one connection for one question; $null in Text: ALYMAN closed before it answered
  $c = New-Object System.IO.Pipes.NamedPipeClientStream '.', $Pipe, ([System.IO.Pipes.PipeDirection]::InOut)
  try {
    try { $c.Connect($waitMs) } catch { return @{ Why = 'closed'; Text = $null } }
    try {
      $b = $utf8.GetBytes($line + "`n")
      $c.Write($b, 0, $b.Length)
      $c.Flush()
      $r = New-Object System.IO.StreamReader $c, $utf8
      return @{ Why = 'cut'; Text = $r.ReadLine() }
    } catch { return @{ Why = 'cut'; Text = $null } }
  } finally { $c.Dispose() }
}

while ($null -ne ($line = $stdin.ReadLine())) {
  $line = $line.Trim()
  if (-not $line) { continue }
  try { $m = $line | ConvertFrom-Json } catch { continue }
  if ($m -isnot [System.Management.Automation.PSCustomObject]) { continue }
  # notifications ask for nothing
  if ($null -eq $m.id -or -not $m.method) { continue }
  $wait = 500
  if ($m.method -eq 'tools/call') { $wait = 3000 }
  $a = Ask $line $wait
  if ($a.Text) { $stdout.WriteLine($a.Text); continue }

  $id = ConvertTo-Json $m.id -Compress
  $raw = $null
  switch ($m.method) {
    'initialize' {
      $v = [string]$offline.versions[0]
      if ($offline.versions -contains $m.params.protocolVersion) { $v = [string]$m.params.protocolVersion }
      $raw = $offline.initialize.Replace('%V%', $v)
    }
    'tools/list' { $raw = $offline.tools }
    'tools/call' { $raw = $offline.($a.Why) }
    'ping' { $raw = '{}' }
  }
  # the newest revision names itself on every request and wants a few fields more
  if ($raw -and $m.method -like 'tools/*' -and $m.params._meta.'io.modelcontextprotocol/protocolVersion') { $raw = $offline.modern + $raw.Substring(1) }
  if ($raw) { $stdout.WriteLine('{"jsonrpc":"2.0","id":' + $id + ',"result":' + $raw + '}') }
  else { $stdout.WriteLine('{"jsonrpc":"2.0","id":' + $id + ',"error":{"code":-32601,"message":"Method not found"}}') }
}
