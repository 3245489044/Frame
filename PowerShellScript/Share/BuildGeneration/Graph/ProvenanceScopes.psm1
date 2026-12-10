#requires -Version 5.1
<#
.SYNOPSIS
    来源域派生内核（Provenance Scopes）—— 域键 = 工程实际 TargetPath 目录，角色/上游由引用边派生。

.DESCRIPTION
    为什么需要：来源域若被建模成手写注册表，新增产物根必须改声明 ⇒ 「新增工程零登记」不成立。
    本件把来源域收敛为三类结构事实的纯投影：
      ① 工程实际产物路径（TargetPath，来自构建期 inputs 清单）
      ② 工程引用边（AssemblyToProject / ProjectReference）
      ③ 在位产物摘要（唯一实现 = 内核 Get-ProvenanceFileHash）

    规则（可判）：
      · OutputRoot = Normalize(Directory(TargetPath))
      · 同 root 多工程 ⇒ 同一域（成员集合）
      · 域被其他域引用 ⇒ Producer；域引用其他域 ⇒ Consumer（可同时成立）
      · Upstream(domain) = { 引用边指向的域 }（去重、排序）
      · TargetPath 不可得 ⇒ 显式违规（禁静默跳过）

    权威：«axioms:Strategy.SingleImplementation» · «axioms:AX.NoSilentOutlet»
    约束：本目录零领域词（守卫 Check-FrameDomainLeak）。
#>

$ErrorActionPreference = 'Stop'

function Resolve-ProvenanceScopeDirectory {
    <#
    .SYNOPSIS
        工程产物路径 → 域目录（绝对、去尾分隔符）；不可得 ⇒ ''。
    #>
    param(
        [AllowEmptyString()][string]$TargetPath,
        [string]$RepoRoot = ''
    )

    if ([string]::IsNullOrWhiteSpace($TargetPath)) { return '' }
    $path = $TargetPath
    if (-not [IO.Path]::IsPathRooted($path)) {
        if ([string]::IsNullOrWhiteSpace($RepoRoot)) { return '' }
        $path = Join-Path $RepoRoot $path
    }
    try { $path = [IO.Path]::GetFullPath($path) } catch { return '' }
    $dir = [IO.Path]::GetDirectoryName($path)
    if ([string]::IsNullOrWhiteSpace($dir)) { return '' }
    return $dir.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
}

function Get-ProvenanceScopePathComparer {
    return [StringComparer]::OrdinalIgnoreCase
}

function Initialize-ProvenanceScopeKernel {
    # 域键实现单源 = BuildGeneration::Get-ProvenanceScopeId（禁在本件复制路径归一）。
    if (Get-Command -Name 'Get-ProvenanceScopeId' -ErrorAction SilentlyContinue) { return }
    $bootstrap = Join-Path $PSScriptRoot '..\Bootstrap.ps1'
    $kernel = Join-Path $PSScriptRoot '..\BuildGeneration.psm1'
    if (-not (Test-Path -LiteralPath $bootstrap -PathType Leaf) -or -not (Test-Path -LiteralPath $kernel -PathType Leaf)) {
        throw '来源域内核缺失：BuildGeneration.psm1（域键不可复算）'
    }
    . $bootstrap
    [void](Initialize-BuildGeneration -Path $kernel)
    # 已加载实例可能来自旧版本（同路径不重载）⇒ 仍不可见时显式 -Force 刷新（域键不可缺）。
    if (-not (Get-Command -Name 'Get-ProvenanceScopeId' -ErrorAction SilentlyContinue)) {
        Import-Module $kernel -Force -DisableNameChecking
    }
}


function Resolve-ProvenanceScopes {
    <#
    .SYNOPSIS
        纯函数：工程事实 ⇒ 来源域表（无 I/O、无声明面读取）。

    .PARAMETER Projects
        工程事实数组：{ Path, TargetPath, AssemblyName?, References?(程序集名), ProjectReferences?(路径) }

    .OUTPUTS
        { Ok; Mapped; Total; Unmapped[]; Scopes[]; Violations[] }
        Scope = { Scope(绝对域目录); ScopeId(仓库相对); OutputRoot; Role; IsProducer; Upstream[]; UpstreamIds[]; Members[] }
    #>
    param(
        [AllowEmptyCollection()][object[]]$Projects = @(),
        [string]$RepoRoot = ''
    )

    Initialize-ProvenanceScopeKernel
    $violations = [System.Collections.Generic.List[string]]::new()
    $rows = [System.Collections.Generic.List[object]]::new()
    $unmapped = [System.Collections.Generic.List[string]]::new()
    $comparer = Get-ProvenanceScopePathComparer

    foreach ($p in @($Projects)) {
        if ($null -eq $p) { continue }
        $path = [string]$p.Path
        $target = [string]$p.TargetPath
        $root = Resolve-ProvenanceScopeDirectory -TargetPath $target -RepoRoot $RepoRoot
        if ([string]::IsNullOrWhiteSpace($root)) {
            [void]$unmapped.Add($path)
            $violations.Add(('来源域不可派生：工程 TargetPath 缺失/非法（{0}）' -f $path))
            continue
        }
        $refs = @()
        if ($null -ne $p.PSObject.Properties['References']) { $refs = @($p.References | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }) }
        $projRefs = @()
        if ($null -ne $p.PSObject.Properties['ProjectReferences']) { $projRefs = @($p.ProjectReferences | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) }) }
        $absPath = $path
        if ([IO.Path]::IsPathRooted($path)) { $absPath = [IO.Path]::GetFullPath($path) }
        elseif (-not [string]::IsNullOrWhiteSpace($RepoRoot)) { $absPath = [IO.Path]::GetFullPath((Join-Path $RepoRoot $path)) }
        $rows.Add([pscustomobject]@{
                Path     = $path
                AbsPath  = $absPath
                Assembly = [string]$p.AssemblyName
                Root     = $root
                Refs     = @($refs)
                ProjRefs = @($projRefs)
            })
    }

    # 索引：程序集名 → 域；工程路径 → 域
    $rootByAssembly = [hashtable]::new($comparer)
    $rootByProject = [hashtable]::new($comparer)
    foreach ($row in $rows) {
        if (-not [string]::IsNullOrWhiteSpace($row.Assembly) -and -not $rootByAssembly.ContainsKey($row.Assembly)) { $rootByAssembly[$row.Assembly] = $row.Root }
        if (-not [string]::IsNullOrWhiteSpace($row.AbsPath) -and -not $rootByProject.ContainsKey($row.AbsPath)) { $rootByProject[$row.AbsPath] = $row.Root }
    }

    # 引用边：域 → { 上游域 }
    $edges = [hashtable]::new($comparer)
    foreach ($row in $rows) {
        if (-not $edges.ContainsKey($row.Root)) { $edges[$row.Root] = [System.Collections.Generic.HashSet[string]]::new($comparer) }
        $set = $edges[$row.Root]
        foreach ($asm in @($row.Refs)) {
            $key = [string]$asm
            if ([string]::IsNullOrWhiteSpace($key)) { continue }
            if ($rootByAssembly.ContainsKey($key)) {
                $target = [string]$rootByAssembly[$key]
                if (-not [string]::Equals($target, $row.Root, [StringComparison]::OrdinalIgnoreCase)) { [void]$set.Add($target) }
            }
        }
        foreach ($pr in @($row.ProjRefs)) {
            $dep = [string]$pr
            if ([string]::IsNullOrWhiteSpace($dep)) { continue }
            if (-not [IO.Path]::IsPathRooted($dep) -and -not [string]::IsNullOrWhiteSpace($RepoRoot)) { $dep = [IO.Path]::GetFullPath((Join-Path $RepoRoot $dep)) }
            if ($rootByProject.ContainsKey($dep)) {
                $target = [string]$rootByProject[$dep]
                if (-not [string]::Equals($target, $row.Root, [StringComparison]::OrdinalIgnoreCase)) { [void]$set.Add($target) }
            }
        }
    }

    # 每域被引用 ⇒ Producer；有上游 ⇒ Consumer（两者可同时成立，由调用方各出条目）
    $referenced = [System.Collections.Generic.HashSet[string]]::new($comparer)
    foreach ($root in @($edges.Keys)) { foreach ($up in @($edges[$root])) { [void]$referenced.Add([string]$up) } }

    $scopes = [System.Collections.Generic.List[object]]::new()
    foreach ($root in @($edges.Keys | Sort-Object)) {
        $members = @($rows | Where-Object { [string]::Equals($_.Root, [string]$root, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { $_.Path })
        $upstream = @($edges[$root] | Sort-Object)
        $scopeId = if ([string]::IsNullOrWhiteSpace($RepoRoot)) { [string]$root } else { Get-ProvenanceScopeId -Path $root -RepoRoot $RepoRoot }
        $upIds = @()
        foreach ($up in $upstream) {
            $upIds += if ([string]::IsNullOrWhiteSpace($RepoRoot)) { [string]$up } else { Get-ProvenanceScopeId -Path ([string]$up) -RepoRoot $RepoRoot }
        }
        $scopes.Add([pscustomobject]@{
                Scope       = [string]$root
                ScopeId     = $scopeId
                OutputRoot  = $scopeId
                Role        = $(if ($upstream.Count -gt 0) { 'Consumer' } else { 'Producer' })
                IsProducer  = $referenced.Contains([string]$root)
                Upstream    = @($upstream)
                UpstreamIds = @($upIds)
                Members     = @($members | Sort-Object)
            })
    }

    return [pscustomobject]@{
        Ok         = ($violations.Count -eq 0)
        Mapped     = $rows.Count
        Total      = @($Projects | Where-Object { $null -ne $_ }).Count
        Unmapped   = @($unmapped)
        Scopes     = @($scopes)
        Violations = @($violations)
    }
}

function ConvertTo-ProvenanceScopeTableXml {
    <#
    .SYNOPSIS
        域表 ⇒ ProvenanceSets.props 文本（唯一格式化实现；读侧 = BuildGeneration::Get-ProvenanceScopes）。
    .DESCRIPTION
        每个域恒出 Producer 条目（供下游取上游产物表）；
        有上游的域追加 Consumer 条目（Upstream = ';' 分隔的域 id）。
    #>
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Scopes,
        [string]$SourceDigest = ''
    )

    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.Append("<Project>`n`n")
    [void]$sb.Append("  <!-- ============================================================`n")
    [void]$sb.Append("       DO NOT EDIT —— 派生来源域表（DERIVED-SCOPE-TABLE）。`n")
    [void]$sb.Append("       写者：Frame\PowerShellScript\Share\BuildGeneration\Graph\ProvenanceScopes.psm1`n")
    [void]$sb.Append("       输入：构建期工程事实（TargetPath + 引用边）；禁止手写域/角色/上游。`n")
    [void]$sb.Append("       复算：Resolve-ProvenanceScopes（见 Check-ProvenanceScopeCoverage -Check）。`n")
    if (-not [string]::IsNullOrWhiteSpace($SourceDigest)) { [void]$sb.Append(("       SourceDigest: {0}`n" -f $SourceDigest)) }
    [void]$sb.Append("       ============================================================ -->`n")
    [void]$sb.Append("  <ItemGroup Label=`"ProvenanceScopes`">`n")

    foreach ($s in @($Scopes | Sort-Object -Property @{ Expression = { [string]$_.ScopeId } })) {
        $esc = [System.Security.SecurityElement]::Escape([string]$s.ScopeId)
        [void]$sb.Append(("    <ProvenanceScope Include=`"{0}`" Role=`"Producer`">`n" -f $esc))
        [void]$sb.Append(("      <OutputRoot>{0}</OutputRoot>`n" -f $esc))
        [void]$sb.Append("      <Record>provenance.json</Record>`n")
        [void]$sb.Append("      <ConsumersFrom>Derived</ConsumersFrom>`n")
        [void]$sb.Append("      <OnUnrecorded>Fail</OnUnrecorded>`n")
        [void]$sb.Append("    </ProvenanceScope>`n")
    }
    foreach ($s in @($Scopes | Where-Object { @($_.UpstreamIds).Count -gt 0 } | Sort-Object -Property @{ Expression = { [string]$_.ScopeId } })) {
        $esc = [System.Security.SecurityElement]::Escape([string]$s.ScopeId)
        $up = (@($s.UpstreamIds) | Sort-Object) -join ';'
        [void]$sb.Append(("    <ProvenanceScope Include=`"{0}`" Role=`"Consumer`" Upstream=`"{1}`">`n" -f $esc, [System.Security.SecurityElement]::Escape($up)))
        [void]$sb.Append(("      <ProductRoot>{0}</ProductRoot>`n" -f $esc))
        [void]$sb.Append("      <RecordGlob>*.consumed.json</RecordGlob>`n")
        [void]$sb.Append("      <ConsumersFrom>Derived</ConsumersFrom>`n")
        [void]$sb.Append("      <OnUnrecorded>Fail</OnUnrecorded>`n")
        [void]$sb.Append("    </ProvenanceScope>`n")
    }

    [void]$sb.Append("  </ItemGroup>`n`n")
    [void]$sb.Append("</Project>`n")
    return $sb.ToString()
}

function Write-ProvenanceScopeTable {
    <#
    .SYNOPSIS
        域表写者（原子写；唯一写点）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Scopes,
        [string]$SourceDigest = ''
    )

    $text = ConvertTo-ProvenanceScopeTableXml -Scopes $Scopes -SourceDigest $SourceDigest
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $tmp = "$Path.tmp-" + [guid]::NewGuid().ToString('N')
    [System.IO.File]::WriteAllText($tmp, $text, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmp -Destination $Path -Force
    return [pscustomobject]@{ Path = $Path; ScopeCount = @($Scopes).Count; Text = $text }
}


function Read-ProvenanceInputsDump {
    <#
    .SYNOPSIS
        读计划输入清单（$(PlanLedgerDir)\inputs\*.inputs）⇒ 工程事实（唯一解析实现）。
    .OUTPUTS
        { Path; TargetPath; AssemblyName; References[]; SourceFiles[] }
    #>
    param([Parameter(Mandatory = $true)][string]$LedgerDir)

    $dir = Join-Path $LedgerDir 'inputs'
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return @() }
    $facts = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $dir -Filter '*.inputs' -File -ErrorAction SilentlyContinue | Sort-Object FullName)) {
        $project = ''
        $assembly = ''
        $target = ''
        $refs = [System.Collections.Generic.List[string]]::new()
        $sources = [System.Collections.Generic.List[string]]::new()
        foreach ($line in [System.IO.File]::ReadAllLines($file.FullName)) {
            $sep = $line.IndexOf('|')
            if ($sep -le 0) { continue }
            $key = $line.Substring(0, $sep)
            $value = $line.Substring($sep + 1)
            switch ($key) {
                'project' { $project = $value }
                'assembly' { $assembly = $value }
                'target' { $target = $value }
                'reference' { [void]$refs.Add(([IO.Path]::GetFileNameWithoutExtension($value))) }
                'compile' { [void]$sources.Add($value) }
                'resource' { [void]$sources.Add($value) }
                'analyzer' { [void]$sources.Add($value) }
            }
        }
        if ([string]::IsNullOrWhiteSpace($project)) { continue }
        $facts.Add([pscustomobject]@{
                Path         = $project
                TargetPath   = $target
                AssemblyName = $assembly
                References   = @($refs)
                SourceFiles  = @($sources)
            })
    }
    return @($facts)
}


function Write-ProvenanceDomainRecords {
    <#
    .SYNOPSIS
        按派生域写生产者记录 provenance.json（generation-v2；唯一写者）。
    .DESCRIPTION
        输入集 = 域内工程自身源（compile/resource/analyzer/project）∪ 仓库级共享属性；
        产物集 = 域内工程在位 TargetPath 的摘要（内核唯一实现）。
        -SkipRoots 命中的域不写（该域由专属写者负责，例如权威烘焙清单）。
    .PARAMETER Hashes
        已算好的逐文件摘要表（rel → { sha256 … }）。给出时本函数零内容 IO：整树由上游
        Get-ProvenanceIndexedFileHashes 一次哈希，域内只取子集做纯内存归一（与单件摘要同构）。
    .PARAMETER ScopeFilter
        只写这些域（绝对路径，大小写不敏感）。空 = 全部（等价于增量重构前的整量语义）。
        调用方据此实现「未变域不重写」，写入清单由返回值的 Written/Skipped 给出。
    #>
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Scopes,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Projects,
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string[]]$SkipRoots = @(),
        # 已算好的逐文件摘要表（rel → { sha256 … }，Get-ProvenanceIndexedFileHashes 形态）。
        # 给出时本函数**零内容 IO**：整树只在上游哈希一次，域内取子集纯内存归一（同摘要口径）。
        [AllowNull()][System.Collections.IDictionary]$Hashes = $null,
        # 只写这些域（绝对路径，大小写不敏感）。空 = 全部：缺省行为与增量重构前一致。
        [AllowEmptyCollection()][string[]]$ScopeFilter = @()
    )

    Initialize-ProvenanceScopeKernel
    $skip = [System.Collections.Generic.HashSet[string]]::new((Get-ProvenanceScopePathComparer))
    foreach ($s in @($SkipRoots)) {
        if ([string]::IsNullOrWhiteSpace([string]$s)) { continue }
        $norm = [IO.Path]::GetFullPath([string]$s).TrimEnd([IO.Path]::DirectorySeparatorChar)
        [void]$skip.Add($norm)
    }

    $shared = @()
    foreach ($rel in @('Projects\Directory.Build.props', 'Projects\Directory.Build.targets', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'global.json', 'NuGet.config')) {
        $p = Join-Path $RepoRoot $rel
        if (Test-Path -LiteralPath $p -PathType Leaf) { $shared += $p }
    }

    $buildId = [string]$env:WF_BUILD_ID
    if ([string]::IsNullOrWhiteSpace($buildId)) { $buildId = New-ProvenanceBuildId }
    $toolchain = Get-GenerationToolchainId -RepoRoot $RepoRoot
    $written = [System.Collections.Generic.List[string]]::new()
    $skipped = [System.Collections.Generic.List[string]]::new()
    # 域过滤集（调用方已判定「本轮需要重写」的域）：一次归一，循环内只查表，禁逐域比较字符串。
    $filter = [System.Collections.Generic.HashSet[string]]::new((Get-ProvenanceScopePathComparer))
    foreach ($s in @($ScopeFilter)) {
        if ([string]::IsNullOrWhiteSpace([string]$s)) { continue }
        [void]$filter.Add(([IO.Path]::GetFullPath([string]$s)).TrimEnd([IO.Path]::DirectorySeparatorChar))
    }
    $hasTable = ($null -ne $Hashes)

    foreach ($scope in @($Scopes)) {
        $root = [string]$scope.Scope
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $rootNorm = [IO.Path]::GetFullPath($root).TrimEnd([IO.Path]::DirectorySeparatorChar)
        if ($skip.Contains($rootNorm)) { continue }
        if ($filter.Count -gt 0 -and -not $filter.Contains($rootNorm)) { [void]$skipped.Add($rootNorm); continue }
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }

        $members = @($Projects | Where-Object {
                $pRoot = Resolve-ProvenanceScopeDirectory -TargetPath ([string]$_.TargetPath) -RepoRoot $RepoRoot
                [string]::Equals($pRoot, $root, [StringComparison]::OrdinalIgnoreCase)
            })
        if ($members.Count -eq 0) { continue }

        $inputFiles = [System.Collections.Generic.List[string]]::new()
        $artifacts = [ordered]@{}
        foreach ($m in $members) {
            if (-not [string]::IsNullOrWhiteSpace([string]$m.Path)) { [void]$inputFiles.Add([string]$m.Path) }
            foreach ($f in @($m.SourceFiles)) { if (-not [string]::IsNullOrWhiteSpace([string]$f)) { [void]$inputFiles.Add([string]$f) } }
            $dll = [string]$m.TargetPath
            if (-not [string]::IsNullOrWhiteSpace($dll) -and (Test-Path -LiteralPath $dll -PathType Leaf)) {
                $name = [IO.Path]::GetFileNameWithoutExtension($dll)
                if (-not $artifacts.Contains($name)) {
                    $digest = ''
                    if ($hasTable) {
                        $relDll = Get-ProvenanceRelativePath -BasePath $RepoRoot -FullPath $dll
                        if ($Hashes.Contains($relDll)) { $digest = [string]$Hashes[$relDll].sha256 }
                    }
                    # 表里没有（调用方未覆盖该件）⇒ 回落单件哈希：缓存缺失不得改变判据。
                    if ([string]::IsNullOrWhiteSpace($digest)) { $digest = [string](Get-ContentHash -Path $dll) }
                    $artifacts[$name] = $digest
                }
            }
        }
        if ($artifacts.Count -eq 0) { continue }

        $allInputs = @(@($shared) + @($inputFiles) | Select-Object -Unique)
        # 同一摘要口径的两条阶梯：有表 ⇒ 纯内存归一（零 IO）；无表 ⇒ 内核摘要原语（保持独立可调用）。
        $sourceDigest = if ($hasTable) {
            Get-ProvenanceDigestFromHashes -BasePath $RepoRoot -Path @($allInputs) -Hashes $Hashes
        }
        else {
            Get-ProvenanceDigest -BasePath $RepoRoot -Path @($allInputs)
        }
        $generation = Get-GenerationIdentityHash -SourceDigest $sourceDigest -Configuration $Configuration -ToolchainId $toolchain
        $inputRel = @($allInputs | ForEach-Object { Get-ProvenanceRelativePath -BasePath $RepoRoot -FullPath ([string]$_) } | Sort-Object -Unique)

        $record = New-GenerationRecord -Scope ([string]$scope.ScopeId) -Generation $generation `
            -SourceDigest $sourceDigest -Toolchain $toolchain -BuildId $buildId `
            -Artifacts $artifacts -Inputs @($inputRel)

        $path = Join-Path $root 'provenance.json'
        $previous = Read-GenerationRecord -Path $path -Kind generation
        if ([string]$previous.State -eq 'ok' -and [string]$previous.Document.generation -eq $generation) {
            $cmp = Test-GenerationReproducible -Recorded $previous.Document.artifacts -Current $artifacts
            if ($cmp.Known) { $record['reproducible'] = [bool]$cmp.Same }
        }
        Write-ProvenanceRecord -Path $path -Record $record
        [void]$written.Add($path)
    }

    return [pscustomobject]@{ Written = @($written); Skipped = @($skipped); Count = $written.Count }
}


function Invoke-ProvenanceScopesSelfTest {
    <#
    .SYNOPSIS
        判据自证：域派生/角色/上游/零登记（合成样本正负对照）。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $violations = [System.Collections.Generic.List[string]]::new()
    $svc = Join-Path $RepoRoot 'Frame\PowerShellScript\Share\BuildGeneration\BuildGeneration.psm1'
    if (-not (Test-Path -LiteralPath $svc -PathType Leaf)) { return [pscustomobject]@{ Ok = $false; Violations = @('内核缺失：BuildGeneration.psm1') } }
    . (Join-Path $RepoRoot 'Frame\PowerShellScript\Share\BuildGeneration\Bootstrap.ps1')
    [void](Initialize-BuildGeneration -Path $svc)

    $fixture = Join-Path ([IO.Path]::GetTempPath()) ('prov-scope-' + [guid]::NewGuid().ToString('N'))
    try {
        $mk = {
            param([string]$rel, [string]$target, [string]$asm, [string[]]$refs)
            $abs = Join-Path $fixture $rel
            $dir = Split-Path -Parent $abs
            if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            Set-Content -LiteralPath $abs -Value '<Project />' -Encoding UTF8
            return [pscustomobject]@{
                Path = $abs; TargetPath = (Join-Path $fixture $target); AssemblyName = $asm
                References = @($refs); ProjectReferences = @()
            }
        }
        # 形态覆盖：BuildOutput\Debug / bin\Debug\net10.0 / 带 RID
        $pa = & $mk 'A\A.csproj' 'Out\A\BuildOutput\Debug\A.dll' 'A' @()
        $pb = & $mk 'B\B.csproj' 'Out\B\bin\Debug\net10.0\B.dll' 'B' @('A')
        $pc = & $mk 'C\C.csproj' 'Out\C\bin\Debug\net10.0\win-x64\C.dll' 'C' @('B')
        $pd = & $mk 'D\D.csproj' 'Out\B\bin\Debug\net10.0\D.dll' 'D' @('A')
        $res = Resolve-ProvenanceScopes -Projects @($pa, $pb, $pc, $pd) -RepoRoot $fixture
        if (-not $res.Ok) { $violations.Add(('正对照失败：{0}' -f (@($res.Violations) -join ';'))) }
        if ([int]$res.Mapped -ne 4) { $violations.Add(('域覆盖计数不符：mapped={0} total={1}' -f $res.Mapped, $res.Total)) }
        if (@($res.Scopes).Count -ne 3) { $violations.Add(('域数不符：{0}（期望 3：B 与 D 同 root 合并）' -f @($res.Scopes).Count)) }
        if (@($res.Scopes | Where-Object { @($_.Members).Count -eq 2 }).Count -ne 1) { $violations.Add('同 root 工程未合并为一域') }
        $cScope = @($res.Scopes | Where-Object { @($_.Members) -contains $pc.Path })
        if ($cScope.Count -ne 1 -or @($cScope[0].Upstream).Count -ne 1) { $violations.Add('引用边未派生出上游域') }

        # 负对照：TargetPath 缺失 ⇒ 必须违规（禁静默跳过）
        $bad = Resolve-ProvenanceScopes -Projects @([pscustomobject]@{ Path = 'X.csproj'; TargetPath = ''; AssemblyName = 'X' }) -RepoRoot $fixture
        if ($bad.Ok) { $violations.Add('负对照失败：TargetPath 缺失仍判合规') }
        if (@($bad.Unmapped).Count -ne 1) { $violations.Add('负对照失败：未映射工程未登记') }

        # 负对照：注入引用边 ⇒ 上游变化（无需改声明）
        $injected = Resolve-ProvenanceScopes -Projects @($pa, $pb, [pscustomobject]@{ Path = $pa.Path; TargetPath = $pa.TargetPath; AssemblyName = 'A'; References = @('B'); ProjectReferences = @($pb.Path) }) -RepoRoot $fixture
        $aScope = @($injected.Scopes | Where-Object { @($_.Members) -contains $pa.Path })
        if ($aScope.Count -ne 1 -or @($aScope[0].UpstreamIds).Count -eq 0) { $violations.Add('负对照失败：注入引用边未改变域上游') }

        # 表文本：Producer 条目 + Consumer 条目 + 派生标记
        $xml = ConvertTo-ProvenanceScopeTableXml -Scopes $res.Scopes -SourceDigest 'selftest'
        if ($xml -notmatch 'Role="Producer"' -or $xml -notmatch 'Role="Consumer"' -or $xml -notmatch 'DERIVED-SCOPE-TABLE') { $violations.Add('域表文本缺 Producer/Consumer 条目或派生标记') }
    }
    finally {
        if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue }
    }

    return [pscustomobject]@{ Ok = ($violations.Count -eq 0); Violations = @($violations) }
}

Export-ModuleMember -Function Resolve-ProvenanceScopeDirectory, Resolve-ProvenanceScopes, ConvertTo-ProvenanceScopeTableXml,
    Get-ProvenanceScopePathComparer, Write-ProvenanceScopeTable, Read-ProvenanceInputsDump, Write-ProvenanceDomainRecords, Invoke-ProvenanceScopesSelfTest

