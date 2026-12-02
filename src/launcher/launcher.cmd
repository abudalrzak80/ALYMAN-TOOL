@echo off
setlocal
title ALYMAN TECH
set "ALY_SELF=%~f0"
set "ALY_ROOT=%~dp0"
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath $env:ALY_SELF -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$m='#==ALYMAN'+'-PS1=='; $r=$env:ALY_ROOT.TrimEnd('\'); if($r.Length -eq 2){$r+='\'}; $t=[IO.File]::ReadAllText($env:ALY_SELF,[Text.Encoding]::UTF8); $i=$t.IndexOf($m); if($i -lt 0){exit 3}; $b=$t.Substring($t.IndexOf([char]10,$i)+1); $d=Join-Path $env:LOCALAPPDATA 'ALYMAN'; [void][IO.Directory]::CreateDirectory($d); $f=Join-Path $d 'ALYMAN.ps1'; $u=New-Object Text.UTF8Encoding $true; $o=''; if(Test-Path -LiteralPath $f){$o=[IO.File]::ReadAllText($f,[Text.Encoding]::UTF8)}; if($o -ne $b){[IO.File]::WriteAllText($f,$b,$u)}; [IO.File]::WriteAllText((Join-Path $d 'ALYMAN-Station.cfg'),('path = '+$r),$u)"
if errorlevel 1 (
  echo.
  echo   [ FAIL ] Could not prepare ALYMAN. Run this file as administrator.
  pause
  exit /b 1
)
start "" powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\ALYMAN\ALYMAN.ps1"
exit /b
#==ALYMAN-PS1==
