<#
======================================================================
  ALYMAN TECH  -  محطة فني السوفتوير   v10.10
  اليمان للاتصالات - نزيب

  تطبيق واحد: محرك PowerShell بالخلفية + واجهة حديثة بنافذة مستقلة
    الطبيب الذكي : درجة صحة الجهاز + قائمة مشاكل مرتّبة مع زر إصلاح لكل بند
    الكمبيوتر    : فحص · إصلاح · حلّال التعاريف · الحماية والفيروسات · تحسين · برامج
    الجوال       : بطاقة الجهاز · كاشف وضع الفلاش الدائم · تعاريف · مرجع الأعطال
    المحل        : سجل الزبائن (لوحة · إيصال · واتساب · ضمان)

  تشغيل   : ALYMAN.cmd  (ملف واحد — انسخه لأي كمبيوتر وشغّله)
  داخلي   : -Watch   حارس MTP بالخلفية (تشغّله مهمة مجدولة)
            -Dev -NoWindow -Port N -Key K   للاختبار فقط
======================================================================
#>
param([switch]$Watch, [switch]$NoWindow, [switch]$Dev, [int]$Port = 0, [string]$Key = '')

$ErrorActionPreference = 'SilentlyContinue'
$AppVer = '10.11'

# ---------------------------------------------------------------- where am I
# works the same as ALYMAN.ps1 and as the compiled ALYMAN.exe
$AppPath = $PSCommandPath
$IsExe   = $false
if (-not $AppPath) {
    try { $AppPath = [System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName } catch { $AppPath = '' }
}
if ($AppPath -match '\.exe$' -and $AppPath -notmatch '\\(powershell|powershell_ise|pwsh)\.exe$') { $IsExe = $true }
$AppDir = if ($AppPath) { Split-Path $AppPath -Parent } else { (Get-Location).Path }

# ---------------------------------------------------------------- station root
# 1) "path = ..." in ALYMAN-Station.cfg   2) the folder above Tools   3) here
$Root = ''
$CfgFile = Join-Path $AppDir 'ALYMAN-Station.cfg'
try {
    if (Test-Path $CfgFile) {
        foreach ($ln in (Get-Content $CfgFile -Encoding UTF8)) {
            if ($ln -match '^\s*path\s*=\s*(\S.*?)\s*$' -and (Test-Path $matches[1])) { $Root = $matches[1] }
        }
    }
} catch { }
if (-not $Root -and (Split-Path $AppDir -Leaf) -eq 'Tools') { $Root = Split-Path $AppDir -Parent }
if (-not $Root) { $Root = $AppDir }

$Ctx = @{
    Ver     = $AppVer
    Root    = $Root
    AppPath = $AppPath
    AppDir  = $AppDir
    IsExe   = $IsExe
    LogDir  = (Join-Path $Root 'Logs')
    ToolDir = (Join-Path $Root 'Tools')
    DrvDir  = (Join-Path $Root 'Drivers')
    BkRoot  = (Join-Path $Root 'Backups\Customer')
    DocDir  = (Join-Path $Root 'Docs')
}
foreach ($d in @($Ctx.LogDir, $Ctx.DrvDir, $Ctx.BkRoot)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }

# one queue between the background worker and the window
$Sync = [hashtable]::Synchronized(@{
    Q    = New-Object 'System.Collections.Concurrent.ConcurrentQueue[object]'
    Stop = $false
    Proc = $null
})

# ======================================================================
#  ENGINE  - every action lives here. It runs in a background runspace so
#  the window never freezes; everything it says streams into the console
#  at the bottom of the window.
# ======================================================================
