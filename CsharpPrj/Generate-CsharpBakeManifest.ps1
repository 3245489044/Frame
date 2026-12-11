# ============================================================
# Generate-CsharpBakeManifest.ps1
# CsharpPrj 权威烘焙 —— 完整性清单（manifest）生成器（Phase 2）
#
# 作用：
#   1) 从 6 伞工程（+ DataCenter 平台库解决方案）递归闭包解析全部被烘焙 csproj → 每个程序集的期望 dll；
#   2) 核对权威目录中每个 dll 是否存在，且**是否新鲜**（dll 时间 ≥ 其编译输入最新时间）；
#   3) 全在且全新鲜 → 写 ".csharp-bake-complete.stamp"（供 EnsureCsharpBaked 快速判定全集已烘焙）；
#      有缺或陈旧 → 删除 stamp 并列出项（触发补烘）。
#
# 消费方：Projects/BuildFramework/CsharpBakeDeploy.targets 的 EnsureCsharpBaked / _RunCsharpBake
# 设计依据：Docs/analysis/2026/9/9.8/2026-09-08-烘焙框架彻底完善-落地方案.md Phase 2
#           + D9/E1（存在性判据 ≠ 新鲜度判据：改了源而 dll 未重建时旧实现报「全部就绪」= 假绿）
# 用法：pwsh Generate-CsharpBakeManifest.ps1 [-Configuration Debug|Release] [-CsharpPrjRoot <dir>] [-SkipFreshnessCheck]
# ============================================================
param(
    [string]$Configuration = 'Debug',
    [string]$CsharpPrjRoot = (Split-Path -Parent $MyInvocation.MyCommand.Path),
    # 逃生开关：只跳过「新鲜度」判据（存在性判据始终生效）。用于陈旧源文件无法通过重烘消除的排查场景。
    [switch]$SkipFreshnessCheck,
    # 跨组共享复制件收敛域（程序集名）：计划层已测量时传入（closure-facts.loadGroupDrift）；
    # 空 ⇒ 本脚本按装配闭包唯一扫描实现现算并扣除许可账（直调烘焙路径）。禁在调用方手写清单。
    [string[]]$SharedCopyAssemblies = @(),
    # 计划层已完成测量（即使收敛域为 0 件）：置位后不再本地扫描（避免把「测得 0」误读成「未提供」）。
    [switch]$SharedCopyScopeSupplied,
    # 派生来源域表（写者 = BuildFramework\Graph\ProvenanceScopes.psm1）：用于把「程序集 → 所属域记录」
    # 解析为事实，避免把已归属他域的工程误报为「越域」。
    [string]$ScopeTable = '',
    # 内容索引（build-plan ledger 的 input-index.json）：批量摘要复用的唯一缓存面。
    # 空 ⇒ 回退无缓存摘要（逐程序集全量读文件；实测 prove 段 101.5s 的主因）。
    [string]$InputIndexPath = ''
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($CsharpPrjRoot)
$outDir = Join-Path $root "BuildOutput\$Configuration"
$manifestPath = Join-Path $outDir 'csharp-bake.manifest.json'
$stampPath   = Join-Path $outDir '.csharp-bake-complete.stamp'

# 来源记录内核（摘要唯一实现 = Share\BuildGeneration\BuildGeneration.psm1；本脚本是生产者唯一写者）。
$repoRoot = [IO.Path]::GetFullPath((Join-Path $root '..\..'))
# 平台库根（DataCenter 与 CsharpPrj 同级）：构建属性输入来源；缺此定义会让 Join-Path 绑空参而中断清单生成。
$dataCenterRoot = Join-Path $repoRoot 'Frame\DataCenter'
$provenanceModule = Join-Path $repoRoot 'Frame\PowerShellScript\Share\BuildGeneration\BuildGeneration.psm1'
# 内核导入单入口（D-04）：缺件即 throw 由 Initialize-BuildGeneration 统一承担（禁本件自写 Get-Module 条件）。
. (Join-Path $repoRoot 'Frame\PowerShellScript\Share\BuildGeneration\Bootstrap.ps1')
[void](Initialize-BuildGeneration -Path $provenanceModule)
$provenancePath = Join-Path $outDir 'provenance.json'

# ---------- 1. 收集简单属性映射（用于展开 $(X) 引用）----------
# 注：须连同**导入的生成式属性**一起读——$(Proj_X)/$(Mod_X) 定义在
#     generated\Directory.Build.props.modules.generated.props，只读 Directory.Build.props
#     会令 $(Proj_X) 无法展开 → 闭包递归在伞工程处即中断（清单只剩 6 伞）。
$props = @{}
$propsFiles = @(
    (Join-Path $root 'Directory.Build.props'),
    (Join-Path $root '..\generated\ModulePaths.generated.props'),
    (Join-Path $root 'generated\Directory.Build.props.versions.generated.props')
)
foreach ($propsFile in $propsFiles) {
    if (-not (Test-Path $propsFile)) { continue }
    $xml = Get-Content $propsFile -Raw
    foreach ($m in [regex]::Matches($xml, '<([A-Za-z][A-Za-z0-9_]*)[^>]*>([^<]+)</\1>')) {
        if ($m.Groups[2].Value -match '[\\/]') { $props[$m.Groups[1].Value] = $m.Groups[2].Value }
    }
}
# 生成式文件把 CsharpPrjDir 定义为 GetFullPath 调用（非简单路径）→ 展开后会残留 $(MSBuildThisFileDirectory)，
# 故以本脚本已解析的权威根目录覆盖之（须在收集之后、展开之前；**保留尾随分隔符**——生成式定义带 '\'，
# $(CsharpPrjDir)BasicMethod\... 依赖它拼出正确路径，缺分隔符会拼成 ...\CsharpPrjBasicMethod\...）。
$props["CsharpPrjDir"] = $root.TrimEnd('\') + '\'
for ($i = 0; $i -lt 8; $i++) {
    foreach ($k in @($props.Keys)) {
        $props[$k] = [regex]::Replace($props[$k], '\$\(([A-Za-z][A-Za-z0-9_]*)\)', {
            param($mm) if ($props.ContainsKey($mm.Groups[1].Value)) { $props[$mm.Groups[1].Value] } else { $mm.Value }
        })
    }
}

# ---------- 2. 解析 ProjectReference（含 $(..) 与相对路径） ----------
function Resolve-Prj([string]$inc, [string]$fromFile) {
    $inc = $inc.Trim()
    $dir = Split-Path -Parent $fromFile
    if ($inc -match '^\$\((MSBuildThisFileDirectory|MSBuildProjectDirectory)\)\\?(.*)$') {
        $inc = Join-Path $dir $matches[2]
    } else {
        # 属性值一律**逐字替换**：生成式定义自带约定（目录型 $(X) 含尾随 '\'，$(Proj_X) 为完整 csproj 路径）；
        # 旧实现统一补 '\' 会把 $(Proj_X) 变成 "X.csproj\"，令下方 .csproj 后缀判定失败 → 闭包递归静默中断。
        $inc = [regex]::Replace($inc, '\$\(([A-Za-z][A-Za-z0-9_]*)\)', {
            param($mm) if ($props.ContainsKey($mm.Groups[1].Value)) { $props[$mm.Groups[1].Value] } else { $mm.Value }
        })
    }
    if ($inc -match '\$\([A-Za-z]') { return $null }   # 无法展开 → 跳过（极少）
    $inc = $inc -replace '/', '\'
    if (-not [IO.Path]::IsPathRooted($inc)) { $inc = Join-Path $dir $inc }
    $inc = [IO.Path]::GetFullPath($inc)
    if ($inc -notmatch '\.csproj$') { $inc = $inc + '.csproj' }
    return $inc
}

# ---------- 3. 伞工程（派生 = MainProj.sln 顶层工程；禁手写清单）----------
$mainSln = Join-Path $root 'MainProj.sln'
$umbrellas = @()
if (Test-Path -LiteralPath $mainSln) {
    foreach ($m in [regex]::Matches((Get-Content -LiteralPath $mainSln -Raw), '=\s*"[^"]*",\s*"([^"]+\.csproj)"')) {
        $rel = $m.Groups[1].Value -replace '/', '\'
        if (($rel -split '\\').Count -ne 2) { continue }   # 伞 = 顶层（一层目录）；叶子由伞 ProjectReference 递归
        $abs = Join-Path $root $rel
        if (Test-Path -LiteralPath $abs) { $umbrellas += [IO.Path]::GetFullPath($abs) }
    }
}
$seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$stack = New-Object System.Collections.Generic.Stack[string]
foreach ($u in $umbrellas) { if (Test-Path $u) { $stack.Push([IO.Path]::GetFullPath($u)) } }

# ---------- 3b. 烘焙根表（派生 = build-graph.psd1 的 targets[kind=bake]；禁手写根清单）----------
# 每个根有自己的权威输出目录 ⇒「期望 dll 路径」按工程所属根解析，不能一律用 $outDir。
$bakeRoots = [System.Collections.Generic.List[object]]::new()
[void]$bakeRoots.Add([pscustomobject]@{ label = 'CsharpPrj'; dir = $root; outDir = $outDir })
$graphPath = Join-Path $repoRoot 'Projects\BuildFramework\Graph\build-graph.psd1'
if (Test-Path -LiteralPath $graphPath) {
    $graph = Import-PowerShellDataFile -LiteralPath $graphPath
    foreach ($id in @($graph.targets.Keys)) {
        $t = $graph.targets[$id]
        if ([string]$t.kind -ne 'bake') { continue }
        $slnPath = Join-Path $repoRoot ([string]$t.path)
        $dir = [IO.Path]::GetFullPath((Split-Path -Parent $slnPath))
        if ([string]::Equals($dir, $root, [StringComparison]::OrdinalIgnoreCase)) { continue }
        if (-not (Test-Path -LiteralPath $slnPath)) { continue }
        [void]$bakeRoots.Add([pscustomobject]@{
            label  = [string]$id
            dir    = $dir
            outDir = Join-Path $dir "BuildOutput\$Configuration"
        })
        $entryPattern = if ($slnPath -match '\.slnx$') { '<Project\s+Path="([^"]+)"' } else { '=\s*"[^"]*",\s*"([^"]+\.csproj)"' }
        foreach ($m in [regex]::Matches((Get-Content -LiteralPath $slnPath -Raw), $entryPattern)) {
            $p = Join-Path $dir (($m.Groups[1].Value) -replace '/', '\')
            if (Test-Path -LiteralPath $p) { $stack.Push([IO.Path]::GetFullPath($p)) }
        }
    }
}

while ($stack.Count -gt 0) {
    $f = $stack.Pop()
    if (-not $seen.Add($f)) { continue }
    try { $doc = [xml](Get-Content $f -Raw) } catch { Write-Warning "跳过不可解析工程：$f ($($_.Exception.Message))"; continue }
    foreach ($pr in $doc.Project.ItemGroup.ProjectReference) {
        $ref = Resolve-Prj $pr.Include $f
        if ($ref -and (Test-Path $ref) -and -not $seen.Contains($ref)) { $stack.Push($ref) }
    }
}

# ---------- 4. 每个工程 → 期望 dll（AssemblyName 或文件名基底） ----------
# 工程可能不在 $root 之下（DataCenter 平台库）⇒ 相对路径与输出目录一律按**所属烘焙根**解析；
# 旧实现 `$f.Substring($root.Length)` 对越根路径会错位/抛异常。
function Get-OwnerRoot([string]$projectFile) {
    $best = $null
    foreach ($r in $bakeRoots) {
        $prefix = $r.dir.TrimEnd('\') + '\'
        if ($projectFile.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            if (-not $best -or $r.dir.Length -gt $best.dir.Length) { $best = $r }
        }
    }
    # 越根工程（经 ProjectReference 进入闭包的 Projects\*）：返回 $null（无归属域）。
    # 禁回落首个烘焙根 —— 回落会把产品侧源并入 frame-csharp 的输入摘要，令产品侧任意改动都牵引
    # Frame 权威域判 Stale（D5 / ANTI-SCOPE-ESCAPE）。归属判定只用已声明的烘焙根。
    return $best
}

# ---------- 4a. 兼容工具（PS 5.1） + 工程排除面解析 ----------

# PS 5.1 兼容相对路径：构建目标 _RunCsharpBake 以 `powershell`（5.1 / .NET Framework）调用本脚本，
# 而 [IO.Path]::GetRelativePath 仅 .NET Core 2.0+ 提供 → 5.1 抛 MethodNotFound，令 manifest 刷新恒失败（MSB3073）。
function Get-RelativePathCompat([string]$BaseDir, [string]$TargetPath) {
    $sep = [char]92
    $base = [IO.Path]::GetFullPath($BaseDir).TrimEnd($sep)
    $target = [IO.Path]::GetFullPath($TargetPath)
    $baseParts = $base.Split($sep)
    $targetParts = $target.Split($sep)
    $common = 0
    while ($common -lt $baseParts.Count -and $common -lt $targetParts.Count -and
           [string]::Equals($baseParts[$common], $targetParts[$common], [StringComparison]::OrdinalIgnoreCase)) { $common++ }

    $parts = [System.Collections.Generic.List[string]]::new()
    for ($i = $common; $i -lt $baseParts.Count; $i++) { [void]$parts.Add('..') }
    for ($i = $common; $i -lt $targetParts.Count; $i++) { [void]$parts.Add($targetParts[$i]) }
    return ($parts -join $sep)
}

# 工程 <Compile Remove="glob">（相对工程目录）→ 锚定正则：** 跨目录、* 限单层、? 单字符。
# 作用：把本工程显式摘掉的源排除出「编译输入」扫描。同目录子树里的他被编译源（如
# HttpMethod.Transport 摘 Host 子树、Host 摘 Transport/OpenAI/Guard）若不排除，会给本工程
# 伪造永久陈旧信号 → stamp 永不落 → 每轮构建重复补烘（撞上执行期缺陷即整体失败）。
function ConvertTo-CompileRemoveRegex([string]$Glob) {
    $sep = [char]92
    $sepRe = [regex]::Escape([string]$sep)
    $glob = $Glob.Trim().Replace([char]47, $sep)
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.Append('^')
    for ($i = 0; $i -lt $glob.Length; $i++) {
        $ch = $glob[$i]
        if ($ch -eq '*') {
            if ($i + 1 -lt $glob.Length -and $glob[$i + 1] -eq '*') {
                [void]$sb.Append('.*')
                $i++
                if ($i + 1 -lt $glob.Length -and $glob[$i + 1] -eq $sep) { $i++ }
            }
            else { [void]$sb.Append('[^' + $sepRe + ']*') }
        }
        elseif ($ch -eq '?') { [void]$sb.Append('[^' + $sepRe + ']') }
        else { [void]$sb.Append([regex]::Escape([string]$ch)) }
    }
    [void]$sb.Append('$')
    return $sb.ToString()
}

# ---------- 4b. 新鲜度判据（D9/E1）：dll 是否 ≥ 其编译输入的最新时间 ----------
# 判据动机：本脚本此前只做 Test-Path 存在性检查 ⇒「改了源但 dll 未重建」仍报「全部就绪」（假绿），
# 下游以旧 dll 运行即 MissingMethodException（实测踩坑）。
# 编译输入 = 工程文件 + 工程目录树内 *.cs（排除 obj/bin/BuildOutput/_deprecated 与**其它工程根**子树，
# 后者由各自条目负责——否则「被 ProjectReference 排除的子工程」会给父工程伪造陈旧信号）。
$projectDirs = [System.Collections.Generic.List[string]]::new()
foreach ($f in $seen) { $projectDirs.Add((Split-Path -Parent $f)) }
$excludedDirNames = @('obj', 'bin', 'BuildOutput', '_deprecated', '.git', 'node_modules')
# 排除段预编译成「\seg\」子串：逐文件 Split 再 -contains 是热循环里最贵的 PS 操作。
$excludedSegmentPatterns = @($excludedDirNames | ForEach-Object { '\' + [string]$_ + '\' })

function Get-NewestSourceUtc([string]$projectFile) {
    $dir = Split-Path -Parent $projectFile
    $newest = (Get-Item $projectFile).LastWriteTimeUtc
    $newestFile = $projectFile
    # 编译输入集（供来源记录的 inputDigest 复算：与新鲜度判据同一输入面，禁另立口径）。
    $inputs = [System.Collections.Generic.List[string]]::new()
    $inputs.Add($projectFile)
    $dirPrefix = $dir.TrimEnd('\') + '\'
    $nested = @($projectDirs | Where-Object {
        $_ -ne $dir -and $_.StartsWith($dirPrefix, [StringComparison]::OrdinalIgnoreCase) })

    # 本工程 <Compile Remove> 排除面（相对工程目录 → 锚定正则）：被摘掉的源不是本工程的编译输入。
    $compileRemoveRes = @()
    try {
        $projDoc = [xml](Get-Content $projectFile -Raw)
        foreach ($node in @($projDoc.Project.ItemGroup.Compile)) {
            if ($node -and $node.Remove) { $compileRemoveRes += (ConvertTo-CompileRemoveRegex ([string]$node.Remove)) }
        }
    } catch { }

    # 目录树枚举唯一实现：.NET 递归（本机实测同一输入面 192 工程/17690 文件：
    # Get-ChildItem -Recurse -Filter *.cs 126.9s ⇒ [IO.Directory]::EnumerateFiles 0.285s，差 400×）。
    if (-not [IO.Directory]::Exists($dir)) { return [pscustomobject]@{ newestUtc = $newest; newestFile = $newestFile; Files = @($inputs) } }
    foreach ($full in [IO.Directory]::EnumerateFiles($dir, '*.cs', [IO.SearchOption]::AllDirectories)) {
        $skip = $false
        foreach ($pattern in $excludedSegmentPatterns) {
            if ($full.IndexOf($pattern, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $skip = $true; break }
        }
        if (-not $skip) {
            foreach ($n in $nested) {
                if ($full.StartsWith($n.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { $skip = $true; break }
            }
        }
        if (-not $skip -and $compileRemoveRes.Count -gt 0) {
            $relSource = $full.Substring($dirPrefix.Length)
            foreach ($rx in $compileRemoveRes) {
                if ($relSource -match $rx) { $skip = $true; break }
            }
        }
        if ($skip) { continue }

        $inputs.Add($full)
        $stamp = [IO.File]::GetLastWriteTimeUtc($full)
        if ($stamp -gt $newest) { $newest = $stamp; $newestFile = $full }
    }

    return [pscustomobject]@{ newestUtc = $newest; newestFile = $newestFile; Files = @($inputs) }
}

$entries = [System.Collections.Generic.List[object]]::new()
$missing = [System.Collections.Generic.List[string]]::new()
$stale = [System.Collections.Generic.List[object]]::new()
$byDll = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
# 越域工程（无烘焙根归属）：输入不计入 frame-csharp，产物仍按在位事实登记 ⇒ 须可见化（禁静默归并）。
$unrecordedProjects = [System.Collections.Generic.List[string]]::new()
# 已归属他域（该程序集出现在别的域记录 artifacts 中）⇒ 不是「未登记」，只是不属本域。
$externalDomainAssemblies = [System.Collections.Generic.List[string]]::new()
$domainByAssembly = @{}
if ([string]::IsNullOrWhiteSpace($ScopeTable)) { $ScopeTable = Join-Path $repoRoot 'Projects\BuildFramework\Graph\props\ProvenanceSets.props' }
# 生产者面表（**单次解析，两处消费**：域归属判定 / Phase C 的副本写入面）。
# 旧实现把同一份 ScopeTable 解析两遍（域归属一处、副本面另一处），两份清单各自演化 ⇒
# 「写入面 ⊃ 测量面」必然发生（实测覆写 20 根 vs 观测 7 根），被改写的根是否被观测全凭运气。
$producerScopes = [System.Collections.Generic.List[object]]::new()
$faceSeen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
if (Test-Path -LiteralPath $ScopeTable -PathType Leaf) {
    try {
        [xml]$scopeDoc = Get-Content -LiteralPath $ScopeTable -Raw -Encoding UTF8
        foreach ($node in @($scopeDoc.Project.ItemGroup.ProvenanceScope)) {
            if ($null -eq $node -or [string]$node.Role -ne 'Producer') { continue }
            $rootRel = ([string]$node.OutputRoot).Replace('$(Configuration)', $Configuration)
            if ([string]::IsNullOrWhiteSpace($rootRel)) { continue }
            $rootAbs = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($rootRel)) { $rootRel } else { Join-Path $repoRoot $rootRel }))
            if ($faceSeen.Add($rootAbs)) {
                $producerScopes.Add([pscustomobject]@{ Include = [string]$node.Include; Root = $rootAbs })
            }
            $recordPath = Join-Path $rootAbs 'provenance.json'
            if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
            $prev = Read-GenerationRecord -Path $recordPath -Kind generation
            if ([string]$prev.State -ne 'ok' -or $null -eq $prev.Document) { continue }
            if ($null -eq $prev.Document.PSObject.Properties['artifacts'] -or $null -eq $prev.Document.artifacts) { continue }
            foreach ($prop in @($prev.Document.artifacts.PSObject.Properties)) {
                if (-not $domainByAssembly.ContainsKey([string]$prop.Name)) { $domainByAssembly[[string]$prop.Name] = [string]$node.Include }
            }
        }
    }
    catch { Write-Host ("[CsharpBakeManifest] 来源域表不可解析（按无域处理）：{0}" -f $_.Exception.Message) -ForegroundColor Yellow }
}

# ---------- 3d. Phase C：共享副本字节收敛（本脚本**唯一**的产物写点）----------
# 不变式 INV-BAKE-1：provenance.json 只描述「最终字节」。
#   ⇒ 一切改写产物的动作必须发生在测量（逐件摘要）之前；记录落盘后，本脚本不得再写产物字节。
#
# 事故（2026-12-11，launch 退出码 9 / provenance-not-converged）：
#   旧实现次序 = 逐件哈希 → §5b 写记录 → §5c 按权威副本收敛 → 其后进程写消费记录。
#   CSG.Unified 在 §5b 被记成 73059a，§5c 随即把权威副本刷成 9504d9（Copy-Item 保留源 mtime，
#   所以任何按时间戳的检查都看不见这次改写），消费记录（按磁盘）写 9504d9 ⇒
#   生产者记录 ≠ 磁盘 ≠ 消费记录，64 条 Agent.* 消费行判 artifact-changed。
#   根因不是「副本该信谁」，而是「记账早于定稿」：账与产物谁先谁后没有任何约束。
#   处置 = 写入面整体前移成独立阶段 + 运行时断言（Assert-BakeMutationPhase）把次序固化。
$script:bakePhase = 'converge'
function Assert-BakeMutationPhase {
    <#
    .SYNOPSIS
        阶段顺序的运行时断言（INV-BAKE-1）。
    .DESCRIPTION
        产物字节只允许在 converge 阶段改写。若已进入 measure/record 阶段仍要写产物，
        说明「记账早于定稿」的次序又被破坏 ⇒ 直接抛错（禁静默产出自相矛盾的记录）。
    #>
    param([Parameter(Mandatory = $true)][string]$Action)

    if ([string]$script:bakePhase -ne 'converge') {
        throw ("烘焙阶段顺序违规：{0} 发生在 {1} 阶段之后（INV-BAKE-1：产物字节只允许在 converge 阶段改写，记录只能描述最终字节）" -f
            $Action, [string]$script:bakePhase)
    }
}

# 收敛域（程序集名）：计划层已测量则直接用（唯一测量 = closure-facts.loadGroupDrift）；
# 未提供 ⇒ 本地按装配闭包唯一实现现算并扣除许可账（直调烘焙路径），两条入口同一判据。
$sharedCopyNames = @($SharedCopyAssemblies | ForEach-Object { [string]$_ } |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique)
$sharedCopySource = 'plan-closure-facts'
if (-not $SharedCopyScopeSupplied -and $sharedCopyNames.Count -eq 0) {
    $sharedCopySource = 'closure-scan-minus-accepted'
    $closureModule = Join-Path $repoRoot 'Frame\PowerShellScript\Share\AssemblyClosure\AssemblyClosure.psm1'
    $acceptedDriftPath = Join-Path $repoRoot 'Frame\PowerShellScript\Baselines\Meta\AssemblyClosure.psd1'
    if (Test-Path -LiteralPath $closureModule -PathType Leaf) {
        Import-Module $closureModule -Force -DisableNameChecking
        $acceptedNames = @()
        if (Test-Path -LiteralPath $acceptedDriftPath -PathType Leaf) {
            $acceptedNames = @((Import-PowerShellDataFile -LiteralPath $acceptedDriftPath).AcceptedDrift |
                ForEach-Object { [string]$_.Assembly })
        }
        $sharedCopyNames = @(Get-ClosureDuplicateAssemblyDrift -RepoRoot $repoRoot -Configuration $Configuration |
            Where-Object { $_.Drift -and ($acceptedNames -notcontains [string]$_.Assembly) } |
            ForEach-Object { [string]$_.Assembly })
    }
    else {
        Write-Host ("[CsharpBakeManifest] 共享副本刷新跳过：装配闭包实现缺失（{0}）" -f $closureModule) -ForegroundColor Yellow
    }
}
Write-Host ("[CsharpBakeManifest] 共享副本收敛域：{0} 件（来源={1}）" -f $sharedCopyNames.Count, $sharedCopySource) -ForegroundColor DarkGray

# 写入面 = 烘焙根（frame/平台库等权威输出）∪ 派生生产域（ScopeTable 的 Producer 面）。
# 面表与域归属共用同一次解析结果（$producerScopes）⇒ 写入面与测量面不可能再各说一套。
$faceDirs = @($bakeRoots | ForEach-Object { [string]$_.outDir } |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
foreach ($ps in $producerScopes) { $faceDirs += [string]$ps.Root }
$faceDirs = @($faceDirs | Select-Object -Unique | Where-Object { Test-Path -LiteralPath $_ -PathType Container })

# 副本面对账（可见化，不改写行为）：闭包组（被 loadGroupDrift 观测的面）vs 派生生产域（被本步覆写）。
$closureModuleForFace = Join-Path $repoRoot 'Frame\PowerShellScript\Share\AssemblyClosure\AssemblyClosure.psm1'
if (Test-Path -LiteralPath $closureModuleForFace -PathType Leaf) {
    try {
        Import-Module $closureModuleForFace -Force -DisableNameChecking
        $faceRecon = Get-ClosureFaceReconciliation -RepoRoot $repoRoot -Configuration $Configuration -ScopeTable $ScopeTable
        $closureFaceSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($st in @(Get-AssemblyClosureStates -RepoRoot $repoRoot -Configuration $Configuration)) {
            if ($null -ne $st.PSObject.Properties['RootExists'] -and -not [bool]$st.RootExists) { continue }
            if ([string]::IsNullOrWhiteSpace([string]$st.Root)) { continue }
            [void]$closureFaceSet.Add(([IO.Path]::GetFullPath([string]$st.Root)).TrimEnd('\', '/'))
        }
        $bakeRootSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($br in @($bakeRoots)) {
            if ([string]::IsNullOrWhiteSpace([string]$br.outDir)) { continue }
            [void]$bakeRootSet.Add(([IO.Path]::GetFullPath([string]$br.outDir)).TrimEnd('\', '/'))
        }
        $unmeasured = @($faceDirs | Where-Object {
                $full = ([IO.Path]::GetFullPath($_)).TrimEnd('\', '/')
                -not ($closureFaceSet.Contains($full) -or $bakeRootSet.Contains($full))
            })
        if ($unmeasured.Count -gt 0) {
            Write-Host ("[CsharpBakeManifest] 副本面不对称：覆写面 {0} 根 ⊃ 测量面 {1} 根（闭包组 ∪ 烘焙根）；{2} 根不在测量面内，其副本漂移不经 loadGroupDrift 即可被本步改写：{3}" -f `
                    @($faceDirs).Count, ($closureFaceSet.Count), $unmeasured.Count, `
                    ((@($unmeasured) | ForEach-Object { [IO.Path]::GetRelativePath($repoRoot, $_) } | Select-Object -First 6) -join ',')) -ForegroundColor DarkYellow
        }
        if ($null -ne $faceRecon -and -not $faceRecon.Reconciled) {
            Write-Host ("[CsharpBakeManifest] 副本面清单不一致：闭包组={0} / 派生生产域={1}（交={2}）；仅生产域有 {3} 个根，其副本漂移不进计划层 loadGroupDrift" -f `
                    $faceRecon.ClosureGroups, $faceRecon.ProducerDomains, $faceRecon.Intersect, @($faceRecon.OnlyProducer).Count) -ForegroundColor DarkYellow
        }
    }
    catch {
        Write-Host ("[CsharpBakeManifest] 副本面对齐不可得（覆写面照旧为全生产域，仅少一行可见化）：{0}" -f $_.Exception.Message) -ForegroundColor DarkYellow
    }
}

# 权威副本 = 现存副本中 mtime 最新的一份（同刻保留 $faceDirs 先到者，烘焙根在前）。
# 判据只用「谁最近被写过」这一个事实：副本是编译产物的镜像，最新的一份即最近一代构建的字节。
$convergenceWrites = [System.Collections.Generic.List[object]]::new()
foreach ($asm in $sharedCopyNames) {
    $authority = $null
    $authorityUtc = [DateTime]::MinValue
    foreach ($dir in $faceDirs) {
        $candidate = Join-Path $dir ($asm + '.dll')
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        $stamp = (Get-Item -LiteralPath $candidate).LastWriteTimeUtc
        if ($null -eq $authority -or $stamp -gt $authorityUtc) {
            $authority = $candidate
            $authorityUtc = $stamp
        }
    }
    if ($null -eq $authority) { continue }
    $authorityHash = Get-ContentHash -Path $authority
    foreach ($dir in $faceDirs) {
        $target = Join-Path $dir ($asm + '.dll')
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { continue }
        if ([string]::Equals([IO.Path]::GetFullPath($target), [IO.Path]::GetFullPath($authority), [StringComparison]::OrdinalIgnoreCase)) { continue }
        try {
            if ((Get-ContentHash -Path $target) -eq $authorityHash) { continue }
            Assert-BakeMutationPhase -Action ('副本收敛 {0} → {1}' -f $asm, $dir)
            Copy-Item -LiteralPath $authority -Destination $target -Force
            # 写入必须对「stat 指纹」可见：内容索引 / 域变指纹的契约都是「(size, mtimeTicks) 不变 ⇒ 内容不变」，
            # 而 Copy-Item 默认保留源 mtime ⇒ 同长同刻、字节已换 ⇒ 索引与指纹双双失明（旧实现在此静默污染 5 个域记录）。
            # 处置：收敛写完后把 mtime 拨到当前时刻，让「写过」这件事在指纹面上成立。
            [IO.File]::SetLastWriteTimeUtc($target, [DateTime]::UtcNow)
            $convergenceWrites.Add([pscustomobject]@{ Assembly = $asm; Face = $dir; Authority = $authority })
            Write-Host ("[CsharpBakeManifest] 共享副本同源刷新：{0} → {1}" -f $asm, $dir) -ForegroundColor DarkGray
        }
        catch {
            Write-Host ("[CsharpBakeManifest] 共享副本刷新跳过（{0} → {1}）：{2}" -f $asm, $dir, $_.Exception.Message) -ForegroundColor Yellow
        }
    }
}
Write-Host ("[CsharpBakeManifest] 字节收敛完成：写入 {0} 件 / 面 {1} 个；此后只测量、不再改写产物（INV-BAKE-1）" -f
    $convergenceWrites.Count, @($faceDirs).Count) -ForegroundColor DarkGray

# 来源记录（provenance-v1）取数面：输入集 = 各工程编译输入 ∪ 构建属性/生成式属性；输出集 = 在位产物。
$inputFiles = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$declaredInputs = @('Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'global.json', 'NuGet.config')
$declaredInputs += @($propsFiles)
$declaredInputs += @(
    (Join-Path $root 'Directory.Build.targets'),
    (Join-Path $dataCenterRoot 'Directory.Build.props'),
    (Join-Path $dataCenterRoot 'Directory.Build.targets')
)
foreach ($buildInput in $declaredInputs) {
    if ([string]::IsNullOrWhiteSpace([string]$buildInput)) { continue }
    $buildInputPath = if ([IO.Path]::IsPathRooted([string]$buildInput)) { [string]$buildInput } else { Join-Path $repoRoot ([string]$buildInput) }
    if (Test-Path -LiteralPath $buildInputPath) { [void]$inputFiles.Add([IO.Path]::GetFullPath($buildInputPath)) }
}
$entryDigests = [ordered]@{}
# 程序集级输入面（I2）：共享构建输入（属性/生成式 props）对所有程序集生效；
# 每程序集源摘要 = 共享输入 ∪ 其自身工程输入（scoped 判定依据，消费方 Assert-BakeFreshness -Assemblies）。
$assemblyScopes = [ordered]@{}
# 摘要延迟到全部输入面收集完成后统一算（一次索引 + 一次哈希 ⇒ 每个程序集零 IO 归一）。
$assemblyInputs = [ordered]@{}
$sharedInputFull = @($inputFiles)
# 归属域产物（本域身份面）vs 越域产物（别域所有，仅可见化）：
# 越域工程的产物不属于 frame-csharp 的产物集（其源也不在输入面）⇒ 不得进 artifacts，
# 否则它每次在自身域重建都会让本域产物自述"立刻过期"，下游消费方永久判 Stale。
$domainDigests = [ordered]@{}
$foreignAssemblies = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$presentDlls = [System.Collections.Generic.List[string]]::new()
# ---- 阶段切点：此后只测量，禁再改写产物（INV-BAKE-1；违反由 Assert-BakeMutationPhase 抛出）----
$script:bakePhase = 'measure'
# 工程枚举序 = 排序后（HashSet 枚举序随插入路径漂移）：同名程序集「先到者定归属」必须可复现。
foreach ($f in @($seen | Sort-Object)) {
    $asm = [IO.Path]::GetFileNameWithoutExtension($f)
    try {
        $doc = [xml](Get-Content $f -Raw)
        # 取首个非空的 <AssemblyName>；无则退回文件名基底（SDK 默认 TargetName）。
        # 注：多 PropertyGroup 时属性枚举会混入 null，必须过滤，否则覆盖成空名。
        $an = @($doc.Project.PropertyGroup.AssemblyName) | Where-Object { -not [string]::IsNullOrEmpty($_) } | Select-Object -First 1
        if ($an) { $asm = $an }
    } catch { }
    $dll = $asm + '.dll'
    if (-not $byDll.Add($dll)) { continue }   # 同名程序集去重

    $owner = Get-OwnerRoot $f
    # 无归属域：产物路径沿用首个烘焙根（产物确在该权威目录），但**输入面不并入** frame-csharp（D5）。
    $inDomain = $null -ne $owner
    if (-not $inDomain) { $owner = $bakeRoots[0] }
    # 越根工程的 rel 不可用 Substring（会错位）⇒ 用 GetRelativePath 口径；同根工程结果与旧实现逐字一致。
    $rel = if ($f.StartsWith($owner.dir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        $f.Substring($owner.dir.Length).TrimStart('\')
    } else {
        Get-RelativePathCompat $owner.dir $f
    }
    if (-not $inDomain) {
        if ($domainByAssembly.ContainsKey($asm)) {
            # 已在他域记录中登记 ⇒ 归属明确（只是不属本域），不计入「未登记」。
            [void]$externalDomainAssemblies.Add(('{0}@{1}' -f $asm, [string]$domainByAssembly[$asm]))
        }
        else { [void]$unrecordedProjects.Add($rel) }
    }
    $dllPath = Join-Path $owner.outDir $dll
    $exists = Test-Path $dllPath
    if (-not $exists) { $missing.Add($dll) }
    else {
        $presentDlls.Add($dllPath)
        $entryDigests[$asm] = Get-ContentHash -Path $dllPath
        if ($inDomain) { $domainDigests[$asm] = $entryDigests[$asm] } else { [void]$foreignAssemblies.Add($asm) }
    }

    $fresh = $false
    $dllUtc = $null
    $newestSourceUtc = $null
    $newestSourceFile = $null
    $dllUtcText = $null
    $newestSourceUtcText = $null
    # 输入集取数不依赖产物是否在位（缺产物时也要能说明「输入是哪一代」）。
    $src = Get-NewestSourceUtc $f
    # 输入面归属：越域工程的源归其自身目标域，不进 frame-csharp 摘要（V4：prefix_outside_domain=0）。
    if ($inDomain) { foreach ($inputFile in @($src.Files)) { [void]$inputFiles.Add($inputFile) } }
    $newestSourceUtc = $src.newestUtc
    $newestSourceFile = $src.newestFile
    # 程序集级源摘要（I2）：共享输入 ∪ 本工程编译输入；供消费方按「本工程引用集」判定新鲜度。
    # 摘要值在循环后批量计算（sourceDigest 先占位）：167 个子集各自全量哈希是本段 101.5s 的主因。
    if ($inDomain -and -not $assemblyScopes.Contains($asm)) {
        $asmInputs = [string[]]@(@($sharedInputFull) + @($src.Files))
        $assemblyScopes[$asm] = [ordered]@{
            project      = $rel
            inputs       = @($asmInputs | ForEach-Object { Get-ProvenanceRelativePath -BasePath $repoRoot -FullPath $_ } | Sort-Object -Unique)
            sourceDigest = ''
        }
        $assemblyInputs[$asm] = $asmInputs
    }
    if ($exists) {
        $dllUtc = (Get-Item $dllPath).LastWriteTimeUtc
        $dllUtcText = $dllUtc.ToString('o')
        $newestSourceUtcText = $newestSourceUtc.ToString('o')
        $fresh = $dllUtc -ge $newestSourceUtc
        if (-not $fresh) {
            $stale.Add([pscustomobject]@{ dll = $dll; root = $owner.label; project = $rel; newestSource = $newestSourceFile })
        }
    }

    $entries.Add([pscustomobject]@{
        name = $asm; dll = $dll; root = $owner.label; project = $rel
        exists = $exists; fresh = $fresh
        dllUtc = $dllUtcText
        newestSourceUtc = $newestSourceUtcText
        newestSourceFile = $newestSourceFile
    })
}

# ---- 4c. 程序集源摘要（批量：索引只读一次、文件只哈希一次）----
# 输入面 = 本域工程源 ∪ 全局声明面（$inputFiles 在循环内已累积）；越域工程源不进输入面（D5）。
# 旧实现：每个程序集各算一次 Get-ProvenanceDigest（共享输入被重复读 167 次，实测 prove 段 101.5s）。
$hashBundle = $null
if (-not [string]::IsNullOrWhiteSpace($InputIndexPath)) {
    $hashBundle = Get-ProvenanceIndexedFileHashes -BasePath $repoRoot -Path ([string[]]@($inputFiles)) -IndexPath $InputIndexPath
}
foreach ($name in @($assemblyScopes.Keys)) {
    $asmFiles = [string[]]@($assemblyInputs[$name])
    $assemblyScopes[$name]['sourceDigest'] = if ($null -ne $hashBundle) {
        Get-ProvenanceDigestFromHashes -BasePath $repoRoot -Path $asmFiles -Hashes $hashBundle.Entries
    }
    else { Get-ProvenanceDigest -BasePath $repoRoot -Path $asmFiles }
}

# ---- 4d. 内容判据复核（during-1）：mtime 只证明「写过」，不证明「变了」 ----
# 事故链：生成器以相同字节重写 SurfaceSlots.g.cs ⇒ mtime 前进、源摘要不变；
#         本脚本按 mtime 判陈旧，而 BuildConfigGeneration 按摘要判「未改写编译输入」⇒ owner 不进构建面
#         ⇒ 产物永不被重建、stamp 永不写 ⇒ 每轮都报「陈旧 1 件、将触发补烘」（永久不自愈）。
# 处置：mtime 降为快路径；当「上代记录的源摘要 == 本轮源摘要」且「上代记录产物摘要 == 本轮产物摘要」时判同代。
# 判据载体 = 内容摘要（与 generation 记录同源，禁另算一份哈希）；两侧任一不可得则维持陈旧（fail-closed）。
$previousRecord = Read-GenerationRecord -Path $provenancePath -Kind generation
$contentFresh = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
if ([string]$previousRecord.State -eq 'ok') {
    $prevDoc = $previousRecord.Document
    $prevAsm = $prevDoc.PSObject.Properties['assemblies']
    $prevArtifactSet = $prevDoc.PSObject.Properties['artifacts']
    if ($null -ne $prevAsm -and $null -ne $prevArtifactSet) {
        foreach ($e in @($entries)) {
            if ([bool]$e.fresh) { continue }
            $name = [string]$e.name
            $scope = if ($assemblyScopes.Contains($name)) { $assemblyScopes[$name] } else { $null }
            if ($null -eq $scope -or [string]::IsNullOrWhiteSpace([string]$scope['sourceDigest'])) { continue }
            $prevEntry = $prevAsm.Value.PSObject.Properties[$name]
            $prevArtifact = $prevArtifactSet.Value.PSObject.Properties[$name]
            if ($null -eq $prevEntry -or $null -eq $prevArtifact) { continue }
            $prevSource = [string]$prevEntry.Value.sourceDigest
            $prevDigest = [string]$prevArtifact.Value
            $curDigest = [string]$entryDigests[$name]
            if ([string]::IsNullOrWhiteSpace($prevSource) -or [string]::IsNullOrWhiteSpace($prevDigest) -or [string]::IsNullOrWhiteSpace($curDigest)) { continue }
            if ($prevSource -ne [string]$scope['sourceDigest']) { continue }   # 源真的变了 ⇒ 保持陈旧（该重建）
            if ($prevDigest -ne $curDigest) { continue }                       # 产物与上代记录不同 ⇒ 不能判同代
            $e.fresh = $true
            [void]$contentFresh.Add($name)
        }
    }
}
if ($contentFresh.Count -gt 0) {
    $staleByName = [System.Collections.Generic.List[object]]::new()
    foreach ($s in @($stale)) {
        if ($contentFresh.Contains([IO.Path]::GetFileNameWithoutExtension([string]$s.dll))) { continue }
        $staleByName.Add($s)
    }
    $stale.Clear()
    foreach ($s in $staleByName) { $stale.Add($s) }
    Write-Host ("[CsharpBakeManifest] 内容判据复核：{0} 件 mtime 落后但源摘要与产物摘要均与上代记录一致 ⇒ 判同代（mtime 降为快路径）：{1}" -f
        $contentFresh.Count, ((@($contentFresh) | Sort-Object) -join ',')) -ForegroundColor DarkGray
}

# ---------- 5. 落 manifest + stamp ----------
# 判据语义（D9/E1）：stamp 只在「全在 ∧ 全新鲜」时写 → 存在缺项或陈旧项即触发补烘；
# 逃生开关 -SkipFreshnessCheck 仅豁免新鲜度（存在性始终生效）。
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
$manifest = [pscustomobject]@{
    generatedUtc       = [DateTime]::UtcNow.ToString('o')
    configuration      = $Configuration
    roots              = @($bakeRoots | ForEach-Object { [pscustomobject]@{ label = $_.label; dir = $_.dir; outDir = $_.outDir } })
    count              = $entries.Count
    missingCount       = $missing.Count
    staleCount         = if ($SkipFreshnessCheck) { 0 } else { $stale.Count }
    unrecordedProjects = @($unrecordedProjects)
    entries            = $entries
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -Path $manifestPath -Encoding utf8

# ---------- 5b. 生产者世代记录（generation-v2，唯一写者 = 本脚本）----------
# 判定只比较本记录与消费方记录，不读 mtime、不读启动账本；buildId 供构建凭据贯通（INV-P4）。
# 位置约束（INV-BAKE-1）：本段必须位于 Phase C（副本收敛）与全部测量之后。
#   $entryDigests / $sourceDigest 都是「此刻磁盘字节」的函数 ⇒ 记录与产物同代，消费者不可能读到「记录旧、字节新」。
$script:bakePhase = 'record'
if ($entries.Count -gt 0) {
    # buildId 贯通（INV-P4）：编排经 WF_BUILD_ID 下发本次构建标识；缺失（裸构建）才自生成。
    $buildId = [string]$env:WF_BUILD_ID
    if ([string]::IsNullOrWhiteSpace($buildId)) { $buildId = New-ProvenanceBuildId }
    # 输入坐标（仓库相对；跨机可复算）：当前侧按同一身份函数复算源摘要。
    $inputRel = @($inputFiles | ForEach-Object { Get-ProvenanceRelativePath -BasePath $repoRoot -FullPath $_ } | Sort-Object -Unique)
    $artifacts = [ordered]@{}
    $foreignArtifacts = [ordered]@{}
    foreach ($name in @($entryDigests.Keys)) {
        if ($domainDigests.Contains([string]$name)) { $artifacts[[string]$name] = [string]$domainDigests[$name] }
        else { $foreignArtifacts[[string]$name] = [string]$entryDigests[$name] }
    }
    $toolchain = Get-GenerationToolchainId -RepoRoot $repoRoot
    # 全局源摘要：复用 4c 的批量哈希表（同一批输入只算一次 IO；禁再全量读一遍）。
    $sourceDigest = if ($null -ne $hashBundle) {
        Get-ProvenanceDigestFromHashes -BasePath $repoRoot -Path ([string[]]@($inputFiles)) -Hashes $hashBundle.Entries
    }
    else { Get-ProvenanceDigest -BasePath $repoRoot -Path @($inputFiles) }
    $generation = Get-GenerationIdentityHash -SourceDigest $sourceDigest -Configuration $Configuration -ToolchainId $toolchain

    # 可复现性（独立项）：同源世代重烘两次而字节不同 ⇒ 显式可见，但不改变身份结论（B2b N2b-3）。
    $reproducible = $null
    $previous = $previousRecord   # 同一快照：4d 已读一次（禁为可复现性再读一遍同一文件）
    if ([string]$previous.State -eq 'ok' -and [string]$previous.Document.generation -eq $generation) {
        $cmp = Test-GenerationReproducible -Recorded $previous.Document.artifacts -Current $artifacts
        if ($cmp.Known) {
            $reproducible = [bool]$cmp.Same
            if (-not $cmp.Same) {
                Write-Host ("[CsharpBakeManifest] 可复现性违反：同源世代产物字节不同（{0} 件）" -f @($cmp.Drift).Count) -ForegroundColor Yellow
                foreach ($d in @($cmp.Drift | Select-Object -First 8)) { Write-Host ("   - " + $d) -ForegroundColor Yellow }
            }
        }
    }
    $extra = [ordered]@{}
    # 越域产物单列（可见化，不进身份面）：其归属域须自行产出记录。
    if ($foreignArtifacts.Count -gt 0) { $extra['foreignArtifacts'] = $foreignArtifacts }
    # 程序集级输入面（I2）：消费方按 -Assemblies 只判本工程引用集；整区 generation 仍作兜底。
    if ($assemblyScopes.Count -gt 0) { $extra['assemblies'] = $assemblyScopes }
    if ($null -ne $reproducible) { $extra['reproducible'] = $reproducible }
    $provenanceRecord = New-GenerationRecord -Scope 'frame-csharp' -Generation $generation `
        -SourceDigest $sourceDigest -Toolchain $toolchain -BuildId $buildId `
        -Artifacts $artifacts -Inputs @($inputRel) -Extra $extra
    Write-ProvenanceRecord -Path $provenancePath -Record $provenanceRecord
    Write-Host ("[CsharpBakeManifest] generation 已记录：{0}（generation={1}, artifacts={2}）" -f $provenancePath, $generation.Substring(0, [Math]::Min(12, $generation.Length)), $artifacts.Count) -ForegroundColor DarkGray
}


if ($unrecordedProjects.Count -gt 0) {
    Write-Host ("[CsharpBakeManifest] {0} 个工程既无烘焙根归属、也不在任何派生域记录中（来源不可判定）：其源不计入 frame-csharp 输入面，其产物不入身份面。" -f @($unrecordedProjects | Sort-Object -Unique).Count) -ForegroundColor Yellow
    foreach ($u in @($unrecordedProjects | Sort-Object -Unique)) { Write-Host ("   - " + $u) -ForegroundColor Yellow }
    Write-Host '   处置：来源域由 TargetPath + 引用边派生（Graph\ProvenanceScopes.psm1）；先跑一次计划构建写出域表/记录。' -ForegroundColor DarkYellow
}
if ($externalDomainAssemblies.Count -gt 0) {
    Write-Host ("[CsharpBakeManifest] {0} 个程序集已归属其他派生域（不计入 frame-csharp 身份面）：{1}" -f @($externalDomainAssemblies | Sort-Object -Unique).Count, ((@($externalDomainAssemblies | Sort-Object -Unique) | Select-Object -First 8) -join ',')) -ForegroundColor DarkGray
}

$freshnessOk = $SkipFreshnessCheck -or $stale.Count -eq 0
if ($missing.Count -eq 0 -and $freshnessOk) {
    Set-Content -Path $stampPath -Value ("complete " + [DateTime]::UtcNow.ToString('o')) -Encoding ascii
    # E6：已知越域工程（无烘焙根归属）存在时，「全在且新鲜」只对归属域成立；
    # 禁与「全部就绪」同句盖章（否则已知缺口与绿色结论并存）。
    $outOfDomain = @($unrecordedProjects | Sort-Object -Unique)
    if ($outOfDomain.Count -gt 0) {
        Write-Host ("[CsharpBakeManifest] {0} 件归属域程序集就绪且新鲜 → stamp 已写；另有 {1} 个越域工程未纳入身份面（见上），不得宣称「全部就绪」。" -f $entries.Count, $outOfDomain.Count) -ForegroundColor Yellow
    }
    else {
        Write-Host "[CsharpBakeManifest] OK: $($entries.Count) 程序集全部就绪且新鲜 → stamp 已写" -ForegroundColor Green
    }
} else {
    if (Test-Path $stampPath) { Remove-Item $stampPath -Force }

    if ($missing.Count -gt 0) {
        Write-Host "[CsharpBakeManifest] 缺 $($missing.Count) 个 dll（未写 stamp，将触发补烘）：" -ForegroundColor Yellow
        $missing | Sort-Object | ForEach-Object { Write-Host "   - $_" -ForegroundColor Yellow }
    }

    if (-not $freshnessOk) {
        Write-Host "[CsharpBakeManifest] 陈旧 $($stale.Count) 个 dll（源比产物新，未写 stamp，将触发补烘）：" -ForegroundColor Yellow
        $stale | Sort-Object dll | ForEach-Object {
            Write-Host "   - $($_.dll) [$($_.root)] ← 最新源 $($_.newestSource)" -ForegroundColor Yellow
        }
        Write-Host "     （若确属「产物无需重建」的来源，用 -SkipFreshnessCheck 豁免并在此登记理由）" -ForegroundColor DarkYellow
    }
}
