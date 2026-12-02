# UI 启动 + 应用窗口截图（单一入口，可重复；自带锁释放）
# 链路：可选启动 → 等窗口句柄 → 最大化/置前 → 只截应用窗口**客户区** → 落盘 → **释放 BuildOutput 文件锁**。
# 产物：<repo>\Data\Screenshots\ui\<yyyyMMdd_HHmmss>\app-window.png + meta.json
# 约束：
#   0) 采集设备像素（Per-Monitor V2）、只截客户区；默认 PrintWindow(CLIENTONLY|RENDERFULLCONTENT)，
#      全黑时回退屏幕抓取并在 meta.capture 标注（屏幕抓取会被遮挡窗口污染，不可当唯一证据）。
# 纪律：
#   1) 只截 <ProcessName> 的顶层窗口；不截桌面，不把宿主窗口当应用证据；
#   2) 截图结束默认关闭应用并等到进程退出（否则 DLL 仍被占用，下一轮构建必报 MSB3027）；
#   3) 启动前先清同名的残留实例，避免与旧进程抢文件或截到旧窗口。
param(
    [string]$ProcessName = 'FileDriven.Launcher',
    [int]$TimeoutSec = 600,          # 等窗口上限
    [int]$ReleaseTimeoutSec = 30,    # 关窗后等进程与文件句柄释放的上限
    [switch]$Launch,                 # 先启动 EnableMent\UI启动.bat
    [string[]]$LaunchArgs = @(),
    [string]$OutDir = '',
    [switch]$KeepAlive,              # 截图后保留进程（默认关闭并释放锁）
    [ValidateSet('auto', 'printwindow', 'screen')]
    [string]$CaptureMode = 'auto',   # auto=PrintWindow 优先、全黑回退屏幕；printwindow/screen=强制
    [switch]$LockPreflight           # 只做「有没有进程占 BuildOutput」检查，不启动、不截图
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
while ($repo -and -not ((Test-Path (Join-Path $repo 'Frame')) -and (Test-Path (Join-Path $repo 'Projects')))) {
    $parent = Split-Path -Parent $repo
    if ([string]::IsNullOrWhiteSpace($parent) -or $parent -eq $repo) { $repo = $null; break }
    $repo = $parent
}
if (-not $repo) { throw 'repo-root-not-found' }

if (-not $OutDir) { $OutDir = Join-Path $repo ('Data\Screenshots\ui\' + (Get-Date -Format 'yyyyMMdd_HHmmss')) }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$metaPath = Join-Path $OutDir 'meta.json'

function Write-Meta([hashtable]$body) {
    $body['at'] = (Get-Date).ToString('o')
    $body['outDir'] = $OutDir
    $body | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $metaPath -Encoding utf8
    Write-Output ($body | ConvertTo-Json -Depth 4)
}

# 构建锁占用者：任何仍在 <repo> 下 BuildOutput 里跑着的进程都会让下一轮 dotnet build 卡 MSB3027。
function Get-BuildOutputHolders {
    $holders = @()
    foreach ($p in @(Get-Process -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $p.Path } catch { continue }
        if ($path -and $path.IndexOf($repo, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            $path.IndexOf('\BuildOutput\', [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            $holders += [pscustomobject]@{ pid = $p.Id; name = $p.ProcessName; path = $path }
        }
    }
    return @($holders)
}

# 构建前预检（可选）：有进程仍占 BuildOutput 时直接拒绝，避免白跑一次并撞 MSB3027。
if ($LockPreflight) {
    $holders = @(Get-BuildOutputHolders)
    if ($holders.Count -gt 0) {
        Write-Meta @{ ok = $false; reason = 'buildoutput-locked'; holders = $holders }
        exit 6
    }
    Write-Meta @{ ok = $true; reason = 'buildoutput-free'; holders = @() }
    exit 0
}

# 启动前清残留实例：旧进程占锁会让本轮构建失败，也会截到旧窗口。
# 只在本次负责启动时清理：外部已启动的进程（-Launch 缺省 + -KeepAlive 采集）不得被误杀。
if ($Launch) {
    $stale = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
    foreach ($s in $stale) {
        try { $s.Kill(); [void]$s.WaitForExit(5000) } catch { }
    }
}

if ($Launch) {
    $bat = Join-Path $repo 'EnableMent\UI启动.bat'
    if (-not (Test-Path $bat)) { throw "launch-bat-missing:$bat" }
    Start-Process -FilePath 'cmd.exe' -ArgumentList "/c `"$bat`" $($LaunchArgs -join ' ')" `
        -WorkingDirectory (Join-Path $repo 'EnableMent') | Out-Null
}

$deadline = (Get-Date).AddSeconds($TimeoutSec)
$proc = $null
while ((Get-Date) -lt $deadline) {
    $c = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    if ($c) { $proc = $c; break }
    Start-Sleep -Seconds 2
}

$ok = $false
$png = $null
try {
    if (-not $proc) {
        Write-Meta @{ ok = $false; reason = 'no-window'; process = $ProcessName; holders = @(Get-BuildOutputHolders) }
        exit 2
    }

    if (-not ('UiShot' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class UiShot {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
}
'@
    }
    # 采集必须是设备像素：先声明 Per-Monitor V2（已声明过会失败，忽略即可）。
    try { [void][UiShot]::SetProcessDpiAwarenessContext([IntPtr](-4)) } catch { }

    [void][UiShot]::ShowWindow($proc.MainWindowHandle, 3)   # SW_MAXIMIZE
    [void][UiShot]::SetForegroundWindow($proc.MainWindowHandle)
    Start-Sleep -Seconds 5

    $r = New-Object UiShot+RECT
    [void][UiShot]::GetWindowRect($proc.MainWindowHandle, [ref]$r)
    if (($r.R - $r.L) -le 0 -or ($r.B - $r.T) -le 0) {
        Write-Meta @{ ok = $false; reason = 'window-rect-invalid'; rect = "$($r.R - $r.L)x$($r.B - $r.T)"; pid = $proc.Id }
        exit 4
    }

    # 只截客户区：玻璃区域是按客户区坐标测量的；窗口边框会把所有矩形整体偏移。
    $c = New-Object UiShot+RECT
    if (-not [UiShot]::GetClientRect($proc.MainWindowHandle, [ref]$c)) {
        Write-Meta @{ ok = $false; reason = 'client-rect-invalid'; pid = $proc.Id }
        exit 4
    }
    $cw = $c.R - $c.L; $ch = $c.B - $c.T
    $origin = New-Object UiShot+POINT
    [void][UiShot]::ClientToScreen($proc.MainWindowHandle, [ref]$origin)

    Add-Type -AssemblyName System.Drawing

    # 判空：PrintWindow 对 DirectComposition 表面可能返回全黑，必须显式识别后回退。
    function Test-VisuallyBlank([System.Drawing.Bitmap]$bitmap) {
        $sum = 0.0; $sumSq = 0.0; $n = 0
        $stepX = [Math]::Max(1, [int]($bitmap.Width / 64))
        $stepY = [Math]::Max(1, [int]($bitmap.Height / 64))
        for ($y = 0; $y -lt $bitmap.Height; $y += $stepY) {
            for ($x = 0; $x -lt $bitmap.Width; $x += $stepX) {
                $pixel = $bitmap.GetPixel($x, $y)
                $v = ($pixel.R * 299 + $pixel.G * 587 + $pixel.B * 114) / 1000.0
                $sum += $v; $sumSq += $v * $v; $n++
            }
        }
        if ($n -eq 0) { return $true }
        $mean = $sum / $n
        return (($sumSq / $n) - $mean * $mean) -lt 1.0
    }

    $capture = $CaptureMode
    $bmp = $null
    if ($CaptureMode -ne 'screen') {
        $bmp = New-Object System.Drawing.Bitmap($cw, $ch, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $hdc = $g.GetHdc()
            try { $printed = [UiShot]::PrintWindow($proc.MainWindowHandle, $hdc, 0x3) }  # CLIENTONLY|RENDERFULLCONTENT
            finally { $g.ReleaseHdc($hdc) }
        }
        finally { $g.Dispose() }

        if (-not $printed -or (Test-VisuallyBlank $bmp)) {
            $bmp.Dispose(); $bmp = $null
            if ($CaptureMode -eq 'printwindow') {
                Write-Meta @{ ok = $false; reason = 'printwindow-blank'; pid = $proc.Id; client = "${cw}x${ch}" }
                exit 4
            }
            $capture = 'screen-fallback'
        }
        else { $capture = 'printwindow' }
    }
    else { $capture = 'screen' }

    if ($null -eq $bmp) {
        # 屏幕抓取口径：客户区左上角 → 客户区尺寸；必须先把目标窗口置前，否则会截到遮挡窗口。
        $bmp = New-Object System.Drawing.Bitmap($cw, $ch, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try { $g.CopyFromScreen($origin.X, $origin.Y, 0, 0, (New-Object System.Drawing.Size($cw, $ch))) }
        finally { $g.Dispose() }
    }

    $png = Join-Path $OutDir 'app-window.png'
    try { $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png) }
    finally { $bmp.Dispose() }
    $ok = $true

    Write-Meta @{
        ok = $true; process = $ProcessName; pid = $proc.Id; title = $proc.MainWindowTitle
        windowRect = "$($r.L),$($r.T) $($r.R - $r.L)x$($r.B - $r.T)"
        clientOrigin = "$($origin.X),$($origin.Y)"; client = "${cw}x${ch}"
        capture = $capture; png = $png
    }
}
finally {
    # 释放锁：默认关闭应用并等到进程消失；否则下一轮构建会 MSB3027（文件被占用）。
    if (-not $KeepAlive) {
        $released = $false
        try {
            if ($proc -and -not $proc.HasExited) {
                [void]$proc.CloseMainWindow()
                if (-not $proc.WaitForExit(5000)) { $proc.Kill(); [void]$proc.WaitForExit(5000) }
            }
            $d = (Get-Date).AddSeconds($ReleaseTimeoutSec)
            while ((Get-Date) -lt $d) {
                if (-not (Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)) { $released = $true; break }
                Start-Sleep -Milliseconds 300
            }
        }
        catch { }
        if (-not $released) { $released = -not (Get-Process -Name $ProcessName -ErrorAction SilentlyContinue) }
        $holders = @(Get-BuildOutputHolders)
        Write-Host ("[lock] released={0} remaining-holders={1}" -f $released, $holders.Count)
    }
    else {
        Write-Host '[lock] keep-alive：进程保留，构建前需先关闭以释放 BuildOutput 锁'
    }
}

if (-not $ok) { exit 5 }
