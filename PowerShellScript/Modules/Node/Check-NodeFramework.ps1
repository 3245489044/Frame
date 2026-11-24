#requires -Version 5.1
<#
.SYNOPSIS
    节点通用框架（Modules.Node）架构不变式门禁 —— 位置层纯净性 / 无进程静态 / 无硬编码反解。

.DESCRIPTION
    对 Frame/CsharpPrj/Modules/Data/Node 执行四类静态判定（权威见 Modules/Node/docs/）：

      A. 语言类型不漏进位置层（P20 / K1 / K6）：本工程 csproj 与全部 *.cs 零 `Usharp` 命中；
      B. 无进程静态可变配置（K5 / P6 变体 / P14）：*.cs 零 `AsyncLocal` 用法
         （键层次化格式/前缀/后缀/分隔符必须来自声明，运行期只读）；
      C. 无硬编码位置反解（P22 / L-3）：*.cs 零 `loc =>` / `Location =>` 形式的映射字面量
         （loc → Placement 的唯一来源是声明，框架内只经 IPlacementResolver 取）；
      D. 位置层不引上层契约（D-1 案 A）：*.cs 零 `using Operation.` / `using Share.`
         （`NodeOutput`/`INodeOutputStore`(Operation) 与 `Chain<TKey,TNode>`/`UniversalMiddlewareEntry`(Share)
          由上层适配器持有，本工程契约以 JSON/BCL 为界）；
      E. （告警，不判失败）静态可变字段 / 静态属性（static 且非 readonly/const）：K5 建议一律实例级，
         静态属性须返回只读/冻结视图（原实现只查字段，静态属性漏检）。
      F. 运行态面不得出现在声明/载体注册（FW-1）：节点域声明 placements[].carrier 不得引用运行态
         内存载体 id（如 mem-process），Agent 载体装配亦不得把内存载体注册进 CarrierRegistry
         （运行态面**不是位置**；违者踩 spec.template-indistinguishable / spec.writer-duplicate）。
      G. （告警，不判失败）声明含运行态面（RuntimeBound=true）却无 run 身份承接点
         （缺框架契约 / 缺 Agent 供体 / 无 BeginRun 调用）⇒ 缺口可见化。
      H. 实例分区纯净性（G-1..G-5）：Modules/Node/Instances/*.cs 禁领域词（session/history/agent 标识符
         及字符串字面量中的小写领域词；Task 与 BCL 同形故不入标识符判据）、禁实现依赖
         （System.Data / Microsoft.Data / Operation / Share / Usharp / Dapper）；csproj 禁 PackageReference。
      S. Stream 形态 ⇒ 身份模板单键（S-1 · Error）：Agent 节点域声明 placements[].form=stream 的位置，
         其所属域 identity 模板不得含逐事件坐标（round/kind/ordinal/seq）——含之则每事件一键，退化为多行；
         与 C# 侧 NodeSpecValidator 的 spec.stream-identity-multi-row 对偶（附正/负对照）。
      I. 帧分区纯净性（FR5/FR6/FR9 · Error）：Modules/Node/Frame/ 禁领域词（session/history/agent 标识符与字面量）、
         禁 UI 资产（模板/HTML/样式）、禁折叠与面序词（fold/expanded/openLatest/RenderSurface/surfaces）；
         正/负对照恒常执行（不受目录存在性影响），目录缺失仅跳过扫描（N-F0 建分区前不阻断）。

    层序（向上引用）由 Share/Solution/Test-ProjectReferences.ps1 统一校验，本脚本不重复实现。
    CI 集成：返回码 0 = 无违规；非 0 = 存在违规（架构回归）。

.PARAMETER Root
    仓库根目录（默认由本脚本位置上溯四级推导：Frame\PowerShellScript\Modules\Node → 仓库根）。

.PARAMETER ShowDetail
    输出全部检查详情（默认仅输出违规/告警摘要）。

.PARAMETER AgentNodesDir
    Agent 节点声明目录（F/G 段扫描面；缺省 = <Root>\Projects\Plug\Agent\Config\nodes）。

.EXAMPLE
    .\Check-NodeFramework.ps1
    .\Check-NodeFramework.ps1 -ShowDetail
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [string]$AgentNodesDir = '',
    [switch]$ShowDetail
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Root))
{
    # 脚本位于 Frame\PowerShellScript\Modules\Node\，上溯四级即仓库根（与 Check-SingleWriter.ps1 一致）
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
}

# F/G 段扫描面（Agent 侧声明与装配）；显式给出可覆盖，路径缺失即跳过（Frame-only 检出仍 EXIT 0）。
if ([string]::IsNullOrWhiteSpace($AgentNodesDir))
{
    $AgentNodesDir = Join-Path $Root 'Projects\Plug\Agent\Config\nodes'
}

$violations = [System.Collections.Generic.List[string]]::new()
$warnings   = [System.Collections.Generic.List[string]]::new()

$nodeDir  = Join-Path $Root 'Frame\CsharpPrj\Modules\Data\Node'
$csproj   = Join-Path $nodeDir 'Modules.Node.csproj'

Write-Host ""
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  Modules.Node 框架门禁（位置层纯净性 / 无进程静态 / 无硬编码反解）" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

if (-not (Test-Path $nodeDir))
{
    Write-Host "  [失败] 缺失框架目录: $nodeDir" -ForegroundColor Red
    exit 1
}

$csFiles = @(Get-ChildItem -Path $nodeDir -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' -and $_.FullName -notlike '*\_deprecated\*' })

# ---------------- A. 语言类型不漏进位置层（P20） ----------------
# 判定形态为「限定名/路径」：`Proj_Usharp*` / `Usharp\` / `Usharp.<Token>`；
# 散文式提及（如规则说明里的"禁 Usharp 类型"）不算违规，避免自指误报。
$usharpTypeRegex = '(?<![A-Za-z0-9_])Usharp(\\|\.|\b[A-Z])|Proj_Usharp'

if (Test-Path $csproj)
{
    $hit = Select-String -Path $csproj -Pattern $usharpTypeRegex -ErrorAction SilentlyContinue
    if ($hit) { $violations.Add("[A/P20] Modules.Node.csproj 出现 Usharp 限定名/路径（位置层被语言绑定）") }
    elseif ($ShowDetail) { Write-Host "OK(A): csproj 零 Usharp 引用命中。" -ForegroundColor Green }
}
else
{
    $violations.Add("[A/P20] 缺失框架工程文件 Modules.Node.csproj")
}

$usharpHits = @($csFiles | Select-String -Pattern $usharpTypeRegex -ErrorAction SilentlyContinue)
if ($usharpHits.Count -gt 0)
{
    foreach ($h in $usharpHits) { $violations.Add("[A/P20] $($h.Path):$($h.LineNumber) 出现 Usharp 限定名（桥接类型只许在 Usharp 适配工程）") }
}
elseif ($ShowDetail) { Write-Host "OK(A): 源码零 Usharp 引用命中。" -ForegroundColor Green }

# ---------------- B. 无进程静态可变配置（K5/P14） ----------------
$asyncLocalHits = @($csFiles | Select-String -Pattern 'AsyncLocal' -ErrorAction SilentlyContinue)
if ($asyncLocalHits.Count -gt 0)
{
    foreach ($h in $asyncLocalHits) { $violations.Add("[B/P14] $($h.Path):$($h.LineNumber) 使用 AsyncLocal（键格式等可变配置必须声明化）") }
}
elseif ($ShowDetail) { Write-Host "OK(B): 零 AsyncLocal 用法。" -ForegroundColor Green }

# ---------------- C. 无硬编码位置反解（P22/L-3） ----------------
$locMapHits = @($csFiles | Select-String -Pattern '\bloc\s*=>|\bLocation\s*=>' -ErrorAction SilentlyContinue)
if ($locMapHits.Count -gt 0)
{
    foreach ($h in $locMapHits) { $violations.Add("[C/P22] $($h.Path):$($h.LineNumber) 出现 loc/Location 硬编码映射（反解唯一来源 = 声明）") }
}
elseif ($ShowDetail) { Write-Host "OK(C): 零 loc→carrier 硬编码映射。" -ForegroundColor Green }

# ---------------- D. 位置层不引上层契约（D-1 案 A） ----------------
$usingHits = @($csFiles | Select-String -Pattern '^\s*using\s+(Operation|HierarchyMethod|LoopFoldMethod|Share)\b' -ErrorAction SilentlyContinue)
if ($usingHits.Count -gt 0)
{
    foreach ($h in $usingHits) { $violations.Add("[D/D-1] $($h.Path):$($h.LineNumber) 直接 using 上层命名空间（契约应以 JSON/BCL 为界，适配器放在上层）") }
}
elseif ($ShowDetail) { Write-Host "OK(D): 零上层命名空间 using。" -ForegroundColor Green }

# ---------------- E. （告警）静态可变字段 / 静态暴露面（K5） ----------------
# E-1：静态字段（非 readonly/const）
$staticFieldRegex = [regex]'^\s*(?:public|private|internal|protected)\s+static\s+(?!readonly\b|const\b|partial\b|class\b)([A-Za-z_][\w<>\[\],\.\?\s]*?)\s+([A-Za-z_]\w*)\s*(?:=|;|=>)'
# E-2：静态属性（自动属性 / 表达式体属性）——字段检查之外的另一条静态暴露面（原实现只查字段，静态属性漏检）；
#      返回只读/冻结类型（IReadOnly*/ReadOnly*/Frozen*/Immutable*）即视为已隔离，不告警。
$staticPropertyRegex = [regex]'^\s*(?:public|private|internal|protected)\s+static\s+(?!readonly\b|const\b|partial\b|class\b|IReadOnly|ReadOnly|Frozen|Immutable)([A-Za-z_][\w<>\[\],\.\?\s]*?)\s+([A-Za-z_]\w*)\s*(?:\{\s*(?:get|set|init)\b|=>)'
foreach ($f in $csFiles)
{
    $lineNo = 0
    foreach ($line in [System.IO.File]::ReadAllLines($f.FullName))
    {
        $lineNo++
        if ($line -match '\(') { continue }
        # 表达式体成员（`static X Y => …`）不是字段，但静态表达式体属性仍属静态暴露面
        $arrowIndex = $line.IndexOf('=>')
        if ($arrowIndex -gt 0 -and $line[0..($arrowIndex - 1)] -notmatch '=')
        {
            if ($staticPropertyRegex.IsMatch($line))
            {
                $warnings.Add("[E2/K5] $($f.FullName):$lineNo 静态属性（静态暴露面，须返回只读/冻结视图）: $($line.Trim())")
            }

            continue
        }

        if ($staticFieldRegex.IsMatch($line))
        {
            $warnings.Add("[E/K5] $($f.FullName):$lineNo 疑似静态可变字段（应改为实例级）: $($line.Trim())")
        }
        elseif ($staticPropertyRegex.IsMatch($line))
        {
            $warnings.Add("[E2/K5] $($f.FullName):$lineNo 静态属性（静态暴露面，须返回只读/冻结视图）: $($line.Trim())")
        }
    }
}

# ---------------- F. 运行态面不得出现在声明/载体注册（FW-5 · Error） ----------------
# 判据：运行态内存面（内存过程节点等）**不是位置** —— 其载体 id（如 ProcessRunNodes.MemCarrierId = mem-process）
#       不得出现在节点域声明的 placements[].carrier，也不得被 Agent 载体装配注册进 CarrierRegistry
#       （同域多位置会踩 spec.template-indistinguishable / spec.writer-duplicate 两条 Error 判据）。
$memCarrierId = 'mem-process'
if (Test-Path $AgentNodesDir)
{
    $declFiles = @(Get-ChildItem -Path $AgentNodesDir -Filter *.json -File -ErrorAction SilentlyContinue)
    foreach ($decl in $declFiles)
    {
        try { $doc = Get-Content -Raw -LiteralPath $decl.FullName | ConvertFrom-Json } catch { continue }
        if ($null -eq $doc.placements) { continue }
        foreach ($p in @($doc.placements))
        {
            if ([string]::IsNullOrWhiteSpace($p.carrier)) { continue }
            if ($p.carrier -eq $memCarrierId)
            {
                $violations.Add("[F/FW-1] $($decl.Name): 位置 '$($p.id)' 声明了运行态内存载体 id '$memCarrierId'（运行态面不得声明为位置）")
            }
        }
    }

    $carrierFile = Join-Path $Root 'Projects\Plug\Agent\src\Agent.Modules\NodeCarriers\AgentNodeCarriers.cs'
    if (Test-Path $carrierFile)
    {
        $memRegisterHits = @(Select-String -Path $carrierFile -Pattern "Register\(.*$memCarrierId|MemCarrierId" -ErrorAction SilentlyContinue |
            Where-Object { $_.Line.TrimStart() -notmatch '^(//|/\*|\*)' })
        foreach ($h in $memRegisterHits)
        {
            $violations.Add("[F/FW-1] AgentNodeCarriers.cs:$($h.LineNumber) 运行态内存载体进入载体注册表（只作读侧 overlay 源，禁注册）")
        }
    }
}
elseif ($ShowDetail)
{
    Write-Host "SKIP(F): 未找到 Agent 节点声明目录（$AgentNodesDir）—— 跳过运行态面声明判定。" -ForegroundColor Gray
}

# ---------------- F2. 可写位置须声明载荷契约（J5 · Error） ----------------
# 判据：非 legacy 的 placement 行必须同时声明 record-type 与 payload-schema（写前校验/读侧同源解析的前置）。
if (Test-Path $AgentNodesDir)
{
    $declFiles = @(Get-ChildItem -Path $AgentNodesDir -Filter *.ushar -File -ErrorAction SilentlyContinue)
    foreach ($decl in $declFiles)
    {
        $lineNo = 0
        foreach ($line in [System.IO.File]::ReadAllLines($decl.FullName))
        {
            $lineNo++
            if ($line -notmatch '^\s*id=' -or $line -notmatch '\bwriter=') { continue }
            if ($line -match '\bstate=legacy\b') { continue }
            $placementId = if ($line -match '\bid=([^\s|]+)') { $Matches[1] } else { '?' }
            if ($line -notmatch '\brecord-type=') {
                $violations.Add("[F2/J5] $($decl.Name):$lineNo 可写位置 '$placementId' 缺 record-type（载荷落库判别值须声明）")
            }
            if ($line -notmatch '\bpayload-schema=') {
                $violations.Add("[F2/J5] $($decl.Name):$lineNo 可写位置 '$placementId' 缺 payload-schema（写前校验/读侧同源解析的前置）")
            }
        }
    }
}

# ---------------- G. （告警）声明运行态面须有 run 身份承接点（FW-5 · Warning） ----------------
# 判据：域描述声明 RuntimeBound=true（有运行态内存面）时，须存在运行域承接点：
#       ① 框架侧 INodeRunScopeSource（Modules.Node/Identity/NodeRunScope.cs）；
#       ② Agent 侧供体实现（NodeRunScopeSource.cs）；
#       ③ run 边界绑定调用（BeginRun）。
#       缺任一 ⇒ 告警（缺口可见化：运行态面的身份无人承接，事件源只能各自找身份）。
$runtimeBoundDecl = Join-Path $Root 'Projects\Plug\Agent\src\Agent.Modules\NodeSpec\NodeDomainCatalog.cs'
if (Test-Path $runtimeBoundDecl)
{
    $runtimeBoundHits = @(Select-String -Path $runtimeBoundDecl -Pattern 'RuntimeBound\s*:\s*true' -ErrorAction SilentlyContinue)
    if ($runtimeBoundHits.Count -gt 0)
    {
        $scopeContract = Join-Path $nodeDir 'Identity\NodeRunScope.cs'
        $scopeSource = Join-Path $Root 'Projects\Plug\Agent\src\Agent.Modules\NodeSpec\NodeRunScopeSource.cs'
        $beginRunHits = @(Get-ChildItem -Path (Join-Path $Root 'Projects\Plug\Agent\src') -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
            Select-String -Pattern '\.BeginRun\(' -ErrorAction SilentlyContinue)
        if (-not (Test-Path $scopeContract))
        {
            $warnings.Add("[G/FW-1] 声明含运行态面（RuntimeBound=true）但框架缺运行域契约（Modules.Node/Identity/NodeRunScope.cs）")
        }
        if (-not (Test-Path $scopeSource))
        {
            $warnings.Add("[G/FW-1] 声明含运行态面但 Agent 侧缺运行域供体（NodeRunScopeSource.cs）")
        }
        if ($beginRunHits.Count -eq 0)
        {
            $warnings.Add("[G/FW-1] 声明含运行态面但无 run 边界绑定调用（BeginRun）——运行态身份无人承接")
        }
    }
}

# ---------------- S. Stream 形态 ⇒ 身份模板单键（S-1 · Error；与 NodeSpecValidator 对偶） ----------------
# 判据：Form=Stream 要求「同一位置键把多事件聚为一条记录」⇒ 其所属域 identity 模板不得含**逐事件坐标**
#       （round/kind/ordinal/seq）；含之则每事件一键 ⇒ 退化为多行（Stream 语义失效）。
#       C# 侧编译期判据 = NodeSpecValidator 的 spec.stream-identity-multi-row；本段为声明面静态对偶。
$streamForbiddenCoords = @('round', 'kind', 'ordinal', 'seq')
function Get-StreamMultiRowCoords {
    param([string]$Identity)
    $found = [System.Collections.Generic.List[string]]::new()
    if ([string]::IsNullOrWhiteSpace($Identity)) { return $found }
    foreach ($c in $streamForbiddenCoords) {
        if ($Identity -match ('\{' + [regex]::Escape($c) + '\}')) { $found.Add($c) }
    }
    return $found
}
# 负/正对照（防判据恒真/恒假）：多段身份必须被捕获，单键身份必须放行。
$s1Neg = @(Get-StreamMultiRowCoords -Identity '{container}.r{round}.{kind}.{ordinal}')
$s1Pos = @(Get-StreamMultiRowCoords -Identity '{container}')
if ($s1Neg.Count -eq 0 -or $s1Pos.Count -ne 0) {
    $violations.Add("[S/S-1] 对照失效：stream-identity 判据恒真或恒假（负=$($s1Neg.Count) 正=$($s1Pos.Count)）")
}
if (Test-Path $AgentNodesDir) {
    $domainDeclFiles = @(Get-ChildItem -Path $AgentNodesDir -Filter *.json -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike 'node-gather-*' })
    foreach ($decl in $domainDeclFiles) {
        try { $doc = Get-Content -Raw -LiteralPath $decl.FullName | ConvertFrom-Json } catch { continue }
        if ($null -eq $doc.placements -or [string]::IsNullOrWhiteSpace($doc.identity)) { continue }
        foreach ($p in @($doc.placements)) {
            if ($p.form -ne 'stream') { continue }
            $coords = @(Get-StreamMultiRowCoords -Identity $doc.identity)
            if ($coords.Count -gt 0) {
                $violations.Add("[S/S-1] $($decl.Name): 位置 '$($p.id)' 声明 form=stream，但域 identity='$($doc.identity)' 含逐事件坐标 $([string]::Join(',', $coords))（Stream 要求单键身份）")
            }
        }
    }
}
elseif ($ShowDetail) { Write-Host "SKIP(S): 未找到 Agent 节点声明目录（$AgentNodesDir）。" -ForegroundColor Gray }

# ---------------- H. 实例分区纯净性（G-1..G-5 通用实例框架） ----------------
# 判据：Modules/Node/Instances/ 是**通用实例管理**分区 —— ① 不得出现领域词（防止把 session/history/agent
#       的语义写进通用件）；② 不得引实现依赖（SQLite/上层契约一律在框架之外，K6/§3.5）。
#       判定形态限定「标识符 / 字符串字面量」，注释与文档说明不判违规（避免自指误报）；
#       Task 与 BCL 同名故不列入标识符判据（小写 task 仍受字符串字面量判据约束）。
$instancesDir = Join-Path $nodeDir 'Instances'
if (Test-Path $instancesDir)
{
    $instanceFiles = @(Get-ChildItem -Path $instancesDir -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' })

    $domainIdentifierRegex = '(?<![A-Za-z0-9_])(Session|History|Agent)[A-Za-z]*(?![A-Za-z0-9_])'
    $domainLiteralRegex = '"[^"]*\b(session|history|task|agent)\b[^"]*"'
    foreach ($f in $instanceFiles)
    {
        $lineNo = 0
        foreach ($line in [System.IO.File]::ReadAllLines($f.FullName))
        {
            $lineNo++
            $trimmed = $line.TrimStart()
            if ($trimmed.StartsWith('//') -or $trimmed.StartsWith('*') -or $trimmed.StartsWith('/*')) { continue }
            if ($line -match $domainIdentifierRegex -or $line -match $domainLiteralRegex)
            {
                $violations.Add("[H/N-domain] $($f.FullName):$lineNo 通用实例分区出现领域词（Kind 名/领域语义不得进通用件）: $($line.Trim())")
            }
        }
    }

    $implUsingHits = @($instanceFiles | Select-String -Pattern '^\s*using\s+(?:static\s+)?(System\.Data|Microsoft\.Data|Operation|Share|Usharp|Dapper)\b' -ErrorAction SilentlyContinue)
    foreach ($h in $implUsingHits)
    {
        $violations.Add("[H/K6] $($h.Path):$($h.LineNumber) 实例分区出现实现依赖（承载实现属框架之外）")
    }

    $packageHits = @(Select-String -Path $csproj -Pattern '<PackageReference' -ErrorAction SilentlyContinue)
    if ($packageHits.Count -gt 0)
    {
        foreach ($h in $packageHits) { $violations.Add("[H/K6] Modules.Node.csproj:$($h.LineNumber) 出现 PackageReference（框架仅 BCL，禁包依赖）") }
    }

    if ($instanceFiles.Count -gt 0 -and $violations.Count -eq 0 -and $ShowDetail)
    {
        Write-Host "OK(H): 实例分区（$($instanceFiles.Count) 文件）零领域词 / 零实现依赖。" -ForegroundColor Green
    }
}
elseif ($ShowDetail)
{
    Write-Host "SKIP(H): 未找到实例分区（$instancesDir）。" -ForegroundColor Gray
}

# ---------------- I. 帧分区纯净性（节点与帧统一 · FR5/FR6/FR9 · Error） ----------------
# 判据：Modules/Node/Frame/ 是「帧 = 节点 Form 变体」分区 ——
#   ① 禁领域词（Session/History/Agent 标识符；session/history/task/agent 字符串字面量）；
#   ② 禁 UI 资产（HTML 标签 / class= / style= / templates.*）；
#   ③ 禁折叠与面序词（fold/expanded/openLatest/RenderSurface/surfaces）。
# 注释与文档说明不判违规（避免自指误报）；目录不存在 ⇒ 仅跳过扫描，正/负对照恒常执行。
$frameDir = Join-Path $nodeDir 'Frame'
$frameDomainIdentifierRegex = '(?<![A-Za-z0-9_])(Session|History|Agent)[A-Za-z]*(?![A-Za-z0-9_])'
$frameDomainLiteralRegex = '"[^"]*\b(session|history|task|agent)\b[^"]*"'
$frameUiAssetRegex = '<\s*(div|span|table|img)\b|\bclass\s*=\s*"|\bstyle\s*=\s*"|templates\.'
$frameFoldSurfaceRegex = '(?<![A-Za-z0-9_])(fold[A-Za-z]*|expanded|openLatest|RenderSurface|surfaces)(?![A-Za-z0-9_])'
# 帧类别字面量（领域 kind）同样不得进通用件：角色/槽/可编辑性一律声明注入。
$frameKindLiteralRegex = '\"(message|assistant-message|user-message|answer|verdict|tool-call|tool-result|tool-progress|llm-call|llm-text|stage)\"'

# 正/负对照（防判据恒真/恒假）：负样必需命中，正样必须全放行。
$iNegDomain = 'public sealed class SessionFrameIndex'
$iNegUi = '<div class="row">'
$iNegFold = 'public bool FoldOpen { get; init; }'
$iNegKind = 'roles["tool-call"] = spec;'
$iPos = 'public sealed record FrameRecord(string Kind, int Round, long Seq)'
$iControlsOk = (($iNegDomain -match $frameDomainIdentifierRegex) -and
                ($iNegUi -match $frameUiAssetRegex) -and
                ($iNegFold -match $frameFoldSurfaceRegex) -and
                ($iNegKind -match $frameKindLiteralRegex) -and
                (-not ($iPos -match $frameDomainIdentifierRegex)) -and
                (-not ($iPos -match $frameUiAssetRegex)) -and
                (-not ($iPos -match $frameFoldSurfaceRegex)) -and
                (-not ($iPos -match $frameKindLiteralRegex)))
if (-not $iControlsOk)
{
    $violations.Add('[I/FR6] 对照失效：帧分区纯净判据恒真或恒假（负样须三命中，正样须三放行）')
}
elseif ($ShowDetail) { Write-Host "OK(I): 帧分区纯净判据正/负对照通过。" -ForegroundColor Green }

if (Test-Path $frameDir)
{
    $frameFiles = @(Get-ChildItem -Path $frameDir -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' })

    foreach ($f in $frameFiles)
    {
        $lineNo = 0
        foreach ($line in [System.IO.File]::ReadAllLines($f.FullName))
        {
            $lineNo++
            $trimmed = $line.TrimStart()
            if ($trimmed.StartsWith('//') -or $trimmed.StartsWith('*') -or $trimmed.StartsWith('/*')) { continue }
            if ($line -match $frameDomainIdentifierRegex -or $line -match $frameDomainLiteralRegex)
            {
                $violations.Add("[I/FR5] $($f.FullName):$lineNo 帧分区出现领域词（kind 语义/领域标识不得进通用件）: $($line.Trim())")
            }
            if ($line -match $frameUiAssetRegex)
            {
                $violations.Add("[I/FR6] $($f.FullName):$lineNo 帧分区出现 UI 资产（模板/HTML/样式属消费方）: $($line.Trim())")
            }
            if ($line -match $frameFoldSurfaceRegex)
            {
                $violations.Add("[I/FR9] $($f.FullName):$lineNo 帧分区出现折叠/面序词（属视图状态，不进 Node）: $($line.Trim())")
            }
            if ($line -match $frameKindLiteralRegex)
            {
                $violations.Add("[I/FR10] $($f.FullName):$lineNo 帧分区出现领域 kind 字面量（角色/槽须声明注入）: $($line.Trim())")
            }
        }
    }

    if ($frameFiles.Count -gt 0 -and $violations.Count -eq 0 -and $ShowDetail)
    {
        Write-Host "OK(I): 帧分区（$($frameFiles.Count) 文件）零领域词 / 零 UI 资产 / 零折叠面序词。" -ForegroundColor Green
    }
}
elseif ($ShowDetail)
{
    Write-Host "SKIP(I): 未找到帧分区（$frameDir）—— 跳过帧分区扫描（正/负对照已执行）。" -ForegroundColor Gray
}

# ---------------- 汇总 ----------------
Write-Host ""
Write-Host "  扫描源码文件: $($csFiles.Count) 个" -ForegroundColor Gray

if ($warnings.Count -gt 0)
{
    Write-Host "  [告警] $($warnings.Count) 项：" -ForegroundColor Yellow
    foreach ($w in $warnings) { Write-Host "    - $w" -ForegroundColor Yellow }
}

if ($violations.Count -gt 0)
{
    Write-Host "  [违规] $($violations.Count) 项：" -ForegroundColor Red
    foreach ($v in $violations) { Write-Host "    - $v" -ForegroundColor Red }
    Write-Host ""
    Write-Host "  结果: 失败（架构回归）" -ForegroundColor Red
    Write-Host ""
    exit 1
}

Write-Host "  [成功] A/B/C/D/F/H/I/S 全部通过（告警 $($warnings.Count) 项）" -ForegroundColor Green
Write-Host ""
exit 0
