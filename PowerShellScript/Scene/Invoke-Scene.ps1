#requires -Version 7.0
<#
.SYNOPSIS
    场景素材动作面（Invoke-Scene）—— Agent 用 PowerShell 调用程序化建模管线的唯一入口。

.DESCRIPTION
    把 SceneBake（Frame\TypeScriptPrj\TsWorkspace\Scene\SceneBake）的 8 个动作暴露成 PowerShell 命名参数，
    使 Agent 无需自己拼 node 命令行、无需自己写临时 JSON。

      动作（-Action）：
        plan      配方 → plan.json + diagnostics.json（校验落点/声明，不产出模型）
        bake      配方（+可选 plan） → 单文件 <name>.glb + build.json
        preview   .glb → 低分辨率三视图 PNG（从文件读回再渲染，不读内存态）
        check     .glb + plan → 门禁（预算/自包含/一致性/互穿/可达/预览/基线差异）
        catalog   扫描工作区 → 资产目录（Agent 浏览用）
        batch     清单 → 批量构建（子进程隔离 + 内容摘要缓存，未变的件不重跑）
        kinds     能力发现：可用 kind / 材质预设 / loc 规则类型 / 默认预算
        item      单件完整闭环：plan → bake → preview → check，写 _manifest.json

    纪律（与 Frame\Invoke 的分工）：
      - 本脚本是「动作面」：解析参数 → 组装参数文件 → 调 node → 归一结果与退出码。不含业务判断。
      - 文件落位一律由调用方给的 OutDir 决定；脚本不猜默认目录（缺省值只是「同 OutDir」的从简约定）。
      - 退出码：0 = 成功；1 = 业务失败（门禁不过/校验失败）；2 = 用法/装配/异常。
      - 不吞错：node 的 stderr 与 ActionResult 信封都会出现在输出里。

.PARAMETER Action
    动作名（见上）。
.PARAMETER Recipe
    配方 JSON 路径（plan / bake / check / item 用）。
.PARAMETER OutDir
    产物落位目录（plan.json / build.json / preview.png / check.json 都在这里）。
.PARAMETER Model
    bake 的模型输出路径覆盖（缺省 = <OutDir>\<name>.glb）。
.PARAMETER Plan
    bake / check 使用的 plan.json 路径（bake 缺省 = 现场重算；check 必填）。
.PARAMETER Glb
    preview / check 的模型文件路径。
.PARAMETER Manifest
    batch 的清单 JSON 路径。
.PARAMETER Baseline
    基线目录（含 preview.png + preview.json），用于 check 的漂移判定。
.PARAMETER Root
    catalog 的扫描根目录（通常 = 批量产物根）。
.PARAMETER Catalog
    catalog 的输出路径（缺省 = <OutDir>\catalog.json）。
.PARAMETER WorkDir
    item 的工作目录（缺省 = <OutDir>）。
.PARAMETER Jobs
    batch 的并行度（缺省由 TS 侧按 CPU 与 item 数收敛）。
.PARAMETER Rebuild
    调用前强制重建工具链（改过 TS 源码后必须带）。
.PARAMETER Json
    以 JSON 打印完整 ActionResult（供上层装配）。
.EXAMPLE
    .\Invoke-Frame.ps1 -Action scene-plan -Recipe .\recipes\crate.json -OutDir .\out\crate
.EXAMPLE
    .\Invoke-Frame.ps1 -Action scene-item -Recipe .\recipes\crate.json -OutDir .\out\crate
.EXAMPLE
    .\Invoke-Frame.ps1 -Action scene-batch -Manifest .\recipes\batch.json -OutDir .\out -Jobs 8
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('plan', 'bake', 'preview', 'check', 'catalog', 'batch', 'kinds', 'item')]
    [string]$Action,

    [string]$Recipe = '',
    [string]$OutDir = '',
    [string]$ModelPath = '',
    [string]$Plan = '',
    [string]$GlbPath = '',
    [string]$Manifest = '',
    [string]$Baseline = '',
    [string]$Root = '',
    [string]$Catalog = '',
    [string]$WorkDir = '',
    [int]$Jobs = 0,
    [switch]$Rebuild,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

function Find-RepoRoot {
    $dir = $PSScriptRoot
    while ($dir -and $dir -ne (Split-Path $dir -Parent)) {
        if ((Test-Path (Join-Path $dir 'Frame')) -and (Test-Path (Join-Path $dir 'Projects'))) { return $dir }
        $dir = Split-Path $dir -Parent
    }
    throw '[Invoke-Scene] 无法定位仓库根（需要同时存在 Frame 与 Projects）'
}

function Require-Value([string]$name, [string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "[Invoke-Scene] -Action $Action 需要 -$name"
    }
}

# 归一退出码：node 侧 0/1 原样保留，其它（崩溃/被杀）一律记 2，避免上层把 infra 失败当业务失败。
function Get-NormalizedExitCode([int]$code) {
    if ($code -eq 0) { return 0 }
    if ($code -eq 1) { return 1 }
    return 2
}

$repoRoot = Find-RepoRoot
$sceneBake = Join-Path $repoRoot 'Frame\TypeScriptPrj\TsWorkspace\Scene\SceneBake'
$cliPath = Join-Path $sceneBake 'build\cli.js'
$buildScript = Join-Path $PSScriptRoot 'Build-SceneToolchain.ps1'

if (-not (Test-Path -LiteralPath $cliPath -PathType Leaf) -or $Rebuild) {
    $buildArgs = @{ Force = $true; Quiet = $true }
    try {
        & $buildScript @buildArgs | Out-Host
    }
    catch {
        Write-Host ("[Invoke-Scene] 工具链装配失败：{0}" -f $_.Exception.Message) -ForegroundColor Red
        exit 2
    }
    if (-not (Test-Path -LiteralPath $cliPath -PathType Leaf)) {
        Write-Host '[Invoke-Scene] 工具链装配后仍无 cli.js' -ForegroundColor Red
        exit 2
    }
}

# ── 参数装配（单一映射表：动作 → 参数对象；不在此做业务判断）────────────
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    if (-not [string]::IsNullOrWhiteSpace($Recipe)) {
        $OutDir = Join-Path ([IO.Path]::GetDirectoryName((Resolve-Path -LiteralPath $Recipe).Path)) 'scene-out'
    }
}

$payload = @{}
switch ($Action) {
    'plan' {
        Require-Value 'Recipe' $Recipe
        Require-Value 'OutDir' $OutDir
        $payload['recipePath'] = (Resolve-Path -LiteralPath $Recipe).Path
        $payload['outDir'] = [IO.Path]::GetFullPath($OutDir)
    }
    'bake' {
        Require-Value 'Recipe' $Recipe
        Require-Value 'OutDir' $OutDir
        $payload['recipePath'] = (Resolve-Path -LiteralPath $Recipe).Path
        $payload['outDir'] = [IO.Path]::GetFullPath($OutDir)
        if ($Plan) { $payload['planPath'] = (Resolve-Path -LiteralPath $Plan).Path }
        if ($ModelPath) { $payload['modelPath'] = [IO.Path]::GetFullPath($ModelPath) }
    }
    'preview' {
        Require-Value 'GlbPath' $GlbPath
        Require-Value 'OutDir' $OutDir
        $payload['glbPath'] = (Resolve-Path -LiteralPath $GlbPath).Path
        $payload['outDir'] = [IO.Path]::GetFullPath($OutDir)
    }
    'check' {
        Require-Value 'GlbPath' $GlbPath
        Require-Value 'Plan' $Plan
        Require-Value 'OutDir' $OutDir
        $payload['planPath'] = (Resolve-Path -LiteralPath $Plan).Path
        $payload['glbPath'] = (Resolve-Path -LiteralPath $GlbPath).Path
        $payload['outDir'] = [IO.Path]::GetFullPath($OutDir)
        if ($Recipe) { $payload['recipePath'] = (Resolve-Path -LiteralPath $Recipe).Path }
        # 预览目录：OutDir 里有 preview.png 就直接用，避免重复渲染（判据仍基于同一张图）。
        $previewProbe = Join-Path ([IO.Path]::GetFullPath($OutDir)) 'preview.png'
        if (Test-Path -LiteralPath $previewProbe -PathType Leaf) { $payload['previewDir'] = [IO.Path]::GetFullPath($OutDir) }
        if ($Baseline) { $payload['baselineDir'] = (Resolve-Path -LiteralPath $Baseline).Path }
    }
    'catalog' {
        Require-Value 'Root' $Root
        $payload['rootDir'] = (Resolve-Path -LiteralPath $Root).Path
        if ($Catalog) { $payload['outPath'] = [IO.Path]::GetFullPath($Catalog) }
        else {
            Require-Value 'OutDir' $OutDir
            $payload['outPath'] = Join-Path ([IO.Path]::GetFullPath($OutDir)) 'catalog.json'
        }
    }
    'batch' {
        Require-Value 'Manifest' $Manifest
        Require-Value 'OutDir' $OutDir
        $payload['manifestPath'] = (Resolve-Path -LiteralPath $Manifest).Path
        $payload['outDir'] = [IO.Path]::GetFullPath($OutDir)
        if ($Jobs -gt 0) { $payload['jobs'] = $Jobs }
    }
    'kinds' {
        if ($OutDir) { $payload['outPath'] = Join-Path ([IO.Path]::GetFullPath($OutDir)) 'kinds.json' }
    }
    'item' {
        Require-Value 'Recipe' $Recipe
        Require-Value 'OutDir' $OutDir
        $resolvedRecipe = (Resolve-Path -LiteralPath $Recipe).Path
        $payload['recipePath'] = $resolvedRecipe
        if ($WorkDir) { $payload['workDir'] = [IO.Path]::GetFullPath($WorkDir) }
        else { $payload['workDir'] = [IO.Path]::GetFullPath($OutDir) }
        if ($ModelPath) { $payload['modelPath'] = [IO.Path]::GetFullPath($ModelPath) }
        if ($Baseline) { $payload['baselineDir'] = (Resolve-Path -LiteralPath $Baseline).Path }
    }
}

# ── 调用（临时文件承载参数，stdout 只有一行 JSON）────────────────────
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('scene-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot | Out-Null
$paramsPath = Join-Path $tempRoot 'params.json'
$resultPath = Join-Path $tempRoot 'result.json'

try {
    $payload | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $paramsPath -Encoding utf8

    # 动作名映射：PS 面用 item（人的语汇），CLI 面用 bake-item（管线的语汇）。
    $cliAction = if ($Action -eq 'item') { 'bake-item' } else { $Action }

    $nodeExe = (Get-Command node -ErrorAction Stop).Source
    $stdout = & $nodeExe $cliPath $cliAction '--in' $paramsPath '--out' $resultPath 2>&1 | ForEach-Object { [string]$_ }
    $exitCode = Get-NormalizedExitCode $LASTEXITCODE

    $result = $null
    if (Test-Path -LiteralPath $resultPath -PathType Leaf) {
        $result = Get-Content -LiteralPath $resultPath -Raw -Encoding utf8 | ConvertFrom-Json
    }
    elseif ($stdout.Count -gt 0) {
        # 未落结果文件时（用法错误/崩溃），原样回显 node 的诊断而不是静默成功。
        $stdout | ForEach-Object { Write-Host $_ }
        exit $exitCode
    }

    if ($Json) { $result | ConvertTo-Json -Depth 8 | Write-Output }
    else {
        $status = [string]$result.status
        $color = if ($status -eq 'success') { 'Green' } else { 'Red' }
        Write-Host ("[scene:{0}] {1} — {2}" -f $Action, $status, $result.message) -ForegroundColor $color
        foreach ($issue in @($result.errors)) {
            if ($issue) { Write-Host ("  error {0}: {1}" -f $issue.code, $issue.message) -ForegroundColor Red }
        }
        foreach ($issue in @($result.warnings)) {
            if ($issue) { Write-Host ("  warn  {0}: {1}" -f $issue.code, $issue.message) -ForegroundColor Yellow }
        }
        if ($result.data) {
            $flat = $result.data.PSObject.Properties | Where-Object { $_.Name -notin @('errors', 'warnings') }
            foreach ($property in $flat) {
                $value = $property.Value
                if ($value -is [System.Collections.IEnumerable] -and $value -isnot [string]) {
                    $value = (@($value) -join ', ')
                }
                Write-Host ("  {0} = {1}" -f $property.Name, $value)
            }
        }
    }

    exit $exitCode
}
finally {
    if (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
