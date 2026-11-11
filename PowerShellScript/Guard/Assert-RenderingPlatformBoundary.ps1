#Requires -Version 5.1
<#
.SYNOPSIS
    Rendering 平台边界声明：`Rendering` 只允许已登记的「平台只读基座」，新增平台依赖即红。

.DESCRIPTION
    M2/A 整改后 `Rendering` 的定位是「与宿主无关的渲染 + 布局几何」。
    平台类型（System.Windows.Forms / System.Drawing / WebView2）只允许出现在下方白名单文件里，
    且用途限于：读取宿主几何（ClientSize/Bounds/父子链）、读取原生 Dock/Anchor 意图、调度用 Timer。
    禁止在 `Rendering` 新增：创建控件、写回 Bounds、绑定 WinForms 事件之外的新平台面。

    两道判据（缺一不可，防「扫描路径写错 → 零命中假绿」）：
      1) 文件数下限：Rendering 下 *.cs 数量必须 >= MinFileCount；
      2) 白名单闭包：命中平台命名空间的文件必须全部在白名单内，白名单内的文件必须仍然存在。

.PARAMETER ModuleRoot
    FrontEndDriven 模块根目录。

.PARAMETER MinFileCount
    Rendering 下 *.cs 文件数下限（防假绿阈值）。当前实测 41，留 3 个余量。

.EXAMPLE
    .\Assert-RenderingPlatformBoundary.ps1
#>
[CmdletBinding()]
param(
    [string]$ModuleRoot = "D:\Project\Main\Frame\CsharpPrj\Operation\FrontEndDriven",

    [int]$MinFileCount = 38
)

$ErrorActionPreference = "Stop"

$rendering = Join-Path $ModuleRoot "Rendering"
if (-not (Test-Path $rendering)) {
    Write-Host "[FAIL] Rendering 目录不存在：$rendering" -ForegroundColor Red
    exit 1
}

$files = @(Get-ChildItem -Path $rendering -Recurse -File -Filter *.cs -ErrorAction SilentlyContinue)
if ($files.Count -lt $MinFileCount) {
    Write-Host "[FAIL] 假绿防护：Rendering 下 *.cs 仅 $($files.Count) 个，低于下限 $MinFileCount（扫描路径可能已失效）" -ForegroundColor Red
    exit 1
}

# 平台只读基座白名单（相对 Rendering 的路径，正斜杠）。
# 每条都必须能解释「为什么这里可以碰平台类型」；新增文件必须走评审而不是直接加进本表。
$allowed = @(
    'Layout/ContainerBasisResolver.cs',   # 读宿主/父容器物理尺寸做基准解析（只读）
    'Layout/EcsParentOrigin.cs',          # 仅用 System.Drawing 的 Point 值类型
    'Layout/LayoutBasisReader.cs',        # 读宿主 ClientSize/Bounds（只读）
    'Layout/LayoutQuery.cs',              # 读 Control 父子链与原生意图（只读）
    'Layout/LayoutSubsystem.cs',          # 读宿主几何 + Resize/Move 订阅 + 兜底扫描 Timer（不写 Bounds）
    'Layout/SplitterLayoutSolver.cs',     # 读 SplitContainer 物理尺寸/方向（只读）
    'Systems/HostBasisSystem.cs',         # 读宿主 ClientSize（只读）
    'Systems/TabContentReflowSystem.cs'   # 读 TabPage 可见性/几何（只读）
)

$platformPattern = 'System\.Windows\.Forms|Microsoft\.Web\.WebView2|System\.Drawing'

$violations = [System.Collections.Generic.List[string]]::new()
$observed = [System.Collections.Generic.List[string]]::new()

foreach ($file in $files) {
    $rel = $file.FullName.Substring($rendering.Length + 1).Replace('\', '/')
    $hit = Select-String -Path $file.FullName -Pattern $platformPattern -Quiet -ErrorAction SilentlyContinue
    if ($hit) {
        $observed.Add($rel)
        if ($allowed -notcontains $rel) {
            $violations.Add("未登记的平台依赖：$rel")
        }
    }
}

foreach ($rel in $allowed) {
    $full = Join-Path $rendering $rel.Replace('/', '\')
    if (-not (Test-Path $full)) {
        $violations.Add("白名单条目已失效（文件不存在或已迁出）：$rel —— 请同步删除本表条目")
    }
}

Write-Host "Rendering 平台边界：扫描 $($files.Count) 个文件，平台依赖命中 $($observed.Count) 个，白名单 $($allowed.Count) 条"

if ($violations.Count -gt 0) {
    Write-Host "[FAIL] Rendering 平台边界被突破（新增即红，不允许静默扩表）：" -ForegroundColor Red
    $violations | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}

Write-Host "[OK] Rendering 平台边界未突破：平台依赖仅出现在已登记的只读基座内" -ForegroundColor Green
exit 0
