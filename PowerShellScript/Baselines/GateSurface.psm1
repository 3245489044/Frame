#requires -Version 5.1
<#
.SYNOPSIS
    GateSpec 单源表面：spec 归一、稳定序列化、派生清单/注册表/索引/inventory。

.DESCRIPTION
    作者面只有 *.gate.psd1（以及可选基线数据）。本模块不解释业务判据，只负责：
      · 读取 gate-spec-v1/v2 并归一调度、运行期实现、基线与作用域元数据；
      · 生成 GateManifests.psd1 / GateRegistry.psd1 / _index.json / gate-inventory.json；
      · 为 GateManifest/GateBaseline/CallGovernor 提供同一索引口径。

    v1 的 Subject/Extract/Assert 正文原样保留。Scheduled 缺省 true；迁移期仅 runner
    的历史 spec 显式写 Scheduled=$false，避免默认聚合面突然扩张。
#>

$script:SurfaceSchema = 'gate-surface-index-v2'
$script:ManifestHeader = @(
    '# 本文件由 Generate-GateSurface.ps1 从 Gate\Spec\*.gate.psd1 生成，禁止手改。',
    '# 作者面：*.gate.psd1；本文件仅是调度投影（gate-manifest-v2 形状）。',
    '# Mode 投影：Enforce -> Check；Report -> Report。翻档只改 spec.Mode。'
)

function Get-SurfaceField {
    param([AllowNull()][object]$Spec, [Parameter(Mandatory = $true)][string]$Name)
    if ($null -eq $Spec) { return $null }
    if ($Spec -is [System.Collections.IDictionary]) {
        if ($Spec.Contains($Name)) { return $Spec[$Name] }
        return $null
    }
    $p = $Spec.PSObject.Properties[$Name]
    if ($null -ne $p) { return $p.Value }
    return $null
}

function Test-SurfaceDictionary {
    param([AllowNull()][object]$Value)
    return ($Value -is [System.Collections.IDictionary])
}

function ConvertTo-SurfaceRelativePath {
    param([Parameter(Mandatory = $true)][string]$Root, [Parameter(Mandatory = $true)][string]$Path)
    $full = [IO.Path]::GetFullPath($Path)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\', '/'))
    if ($full.StartsWith($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $full.Substring($rootFull.Length).TrimStart([char[]]@('\', '/')) -replace '\\', '/'
    }
    return ($full -replace '\\', '/')
}

function ConvertTo-SurfaceLiteral {
    param([AllowNull()][object]$Value, [int]$Indent = 0)

    $pad = ' ' * $Indent
    if ($null -eq $Value) { return '$null' }
    if ($Value -is [bool]) { return $(if ($Value) { '$true' } else { '$false' }) }
    if ($Value -is [int] -or $Value -is [long] -or $Value -is [double] -or $Value -is [decimal]) {
        return [string]$Value
    }
    if ($Value -is [string]) {
        return "'" + $Value.Replace("'", "''") + "'"
    }
    if ($Value -is [System.Collections.IDictionary]) {
        if ($Value.Count -eq 0) { return '@{}' }
        $lines = [System.Collections.Generic.List[string]]::new()
        [void]$lines.Add('@{')
        foreach ($key in @($Value.Keys | Sort-Object)) {
            $child = ConvertTo-SurfaceLiteral -Value $Value[$key] -Indent ($Indent + 4)
            $keyText = [string]$key
            if ($keyText -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { $keyText = "'" + $keyText.Replace("'", "''") + "'" }
            [void]$lines.Add(('{0}    {1} = {2}' -f $pad, $keyText, $child))
        }
        [void]$lines.Add($pad + '}')
        return ($lines -join "`n")
    }
    if ($Value -is [System.Collections.IEnumerable] -and $Value -isnot [string]) {
        $items = @($Value)
        if ($items.Count -eq 0) { return '@()' }
        if ($items.Count -eq 1 -and -not ($items[0] -is [System.Collections.IDictionary])) {
            return '@(' + (ConvertTo-SurfaceLiteral -Value $items[0]) + ')'
        }
        $parts = @($items | ForEach-Object { ConvertTo-SurfaceLiteral -Value $_ -Indent ($Indent + 4) })
        return '@(' + ($parts -join ', ') + ')'
    }
    return "'" + ([string]$Value).Replace("'", "''") + "'"
}

function ConvertTo-SurfacePsd1 {
    param([Parameter(Mandatory = $true)][System.Collections.IDictionary]$Data)
    $text = ConvertTo-SurfaceLiteral -Value $Data -Indent 0
    return $text + "`n"
}

function Get-NormalizedGateSpec {
    param(
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Data,
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    $id = [string](Get-SurfaceField $Data 'Id')
    if ([string]::IsNullOrWhiteSpace($id)) { $id = [IO.Path]::GetFileNameWithoutExtension($Path) -replace '\.gate$', '' }
    $domain = [string](Get-SurfaceField $Data 'Domain')
    $tier = [string](Get-SurfaceField $Data 'Tier')
    if ([string]::IsNullOrWhiteSpace($tier)) { $tier = 'full' }
    $modeText = [string](Get-SurfaceField $Data 'Mode')
    $mode = if ([string]::IsNullOrWhiteSpace($modeText)) { 'Enforce' } else { $modeText }
    if ($mode -eq 'Check') { $mode = 'Enforce' }
    if ($mode -notin @('Enforce', 'Report')) { throw "spec $id 的 Mode 非法：$mode（须 Enforce|Report；兼容 Check）" }

    $scheduledValue = Get-SurfaceField $Data 'Scheduled'
    $scheduled = if ($null -eq $scheduledValue) { $true } else { [bool]$scheduledValue }
    $expectValue = Get-SurfaceField $Data 'Expect'
    $expect = if ($null -eq $expectValue) { 0 } else { [int]$expectValue }
    $desc = [string](Get-SurfaceField $Data 'Desc')
    if ([string]::IsNullOrWhiteSpace($desc)) { $desc = [string](Get-SurfaceField $Data 'Note') }
    $note = [string](Get-SurfaceField $Data 'Note')
    if ([string]::IsNullOrWhiteSpace($note)) { $note = $desc }

    $runner = Get-SurfaceField $Data 'Runner'
    $external = Get-SurfaceField $Data 'External'
    $runnerScript = [string](Get-SurfaceField $runner 'Script')
    if ([string]::IsNullOrWhiteSpace($runnerScript)) { $runnerScript = [string](Get-SurfaceField $external 'Script') }
    $hasDeclarativeAssertions = $null -ne (Get-SurfaceField $Data 'Assert')
    $isSharedDeclarativeRunner = $false
    if ([string]::IsNullOrWhiteSpace($runnerScript) -and $hasDeclarativeAssertions) {
        $runnerScript = 'Environment/CentralTest/Tools/Gate/Invoke-GateRunner.ps1'
        $isSharedDeclarativeRunner = $true
        if ($null -eq $runner) {
            $runner = [ordered]@{ Script = $runnerScript; Args = @{}; Phases = @('gatecheck') }
        }
    } elseif ([IO.Path]::GetFileName($runnerScript) -eq 'Invoke-GateRunner.ps1') {
        $isSharedDeclarativeRunner = $true
    }
    $displayScript = $runnerScript
    if ($isSharedDeclarativeRunner) { $displayScript = (ConvertTo-SurfaceRelativePath -Root $RepoRoot -Path $Path) + '#' + $id }
    $runnerArgs = Get-SurfaceField $runner 'Args'
    if ($null -eq $runnerArgs) { $runnerArgs = @{} }
    if (-not ($runnerArgs -is [System.Collections.IDictionary])) {
        # External.Args 是位置参数数组；聚合器只接受命名参数，因此不把它误当 Args。
        $runnerArgs = @{}
    }
    $phases = @(Get-SurfaceField $runner 'Phases')
    if ($phases.Count -eq 0) { $phases = @('gatecheck') }

    $baseline = Get-SurfaceField $Data 'Baseline'
    $baselineFiles = @()
    if ($null -ne $baseline) {
        $baselineFiles += @(Get-SurfaceField $baseline 'File')
        $baselineFiles += @(Get-SurfaceField $baseline 'Files')
        $baselineFiles += @(Get-SurfaceField $baseline 'Paths')
    }
    $baselineFiles = @($baselineFiles | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ } | Sort-Object -Unique)

    $scope = Get-SurfaceField $Data 'Scope'
    $scopePaths = @(Get-SurfaceField $scope 'Paths') | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ }

    $promotion = Get-SurfaceField $Data 'Promotion'
    $expiry = Get-SurfaceField $Data 'Expiry'
    $runtime = Get-SurfaceField $Data 'Runtime'
    $runtimeRecord = $null
    if ($null -ne $runtime) {
        $runtimeRecord = [ordered]@{
            Declared = [string](Get-SurfaceField $runtime 'Declared')
            Carrier  = [string](Get-SurfaceField $runtime 'Carrier')
            Impl     = [string](Get-SurfaceField $runtime 'Impl')
            Layer    = [string](Get-SurfaceField $runtime 'Layer')
        }
    }

    $family = [string](Get-SurfaceField $Data 'Family')
    $form = [string](Get-SurfaceField $Data 'Form')
    $carrier = [string](Get-SurfaceField $Data 'Carrier')

    return [pscustomobject]@{
        Id            = $id
        Schema        = [string](Get-SurfaceField $Data 'Schema')
        Path          = (Resolve-Path -LiteralPath $Path).Path
        SpecPath      = ConvertTo-SurfaceRelativePath -Root $RepoRoot -Path $Path
        SpecHash      = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        Domain        = $domain
        Tier          = $tier
        Mode          = $mode
        Scheduled     = $scheduled
        Expect        = $expect
        Desc          = $desc
        Note          = $note
        Family        = $family
        Form          = $form
        Carrier       = $carrier
        RunnerScript  = $runnerScript
        DisplayScript = $displayScript
        RunnerArgs    = $runnerArgs
        Phases        = @($phases)
        BaselineFiles = @($baselineFiles)
        ScopePaths    = @($scopePaths)
        Promotion     = $promotion
        Expiry        = $expiry
        Runtime       = $runtimeRecord
        Raw           = $Data
    }
}

function Get-GateSurfaceRecords {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$SpecRoot
    )

    if (-not (Test-Path -LiteralPath $SpecRoot)) { throw "Gate Spec 目录不存在：$SpecRoot" }
    $script:SurfaceRepoRoot = $RepoRoot
    # 已由调用方装载时不要 -Force 重载：否则会移除调用方的顶层模块，令其后续 Get-GateSpec* 失效。
    if ($null -eq (Get-Module -Name 'GateSpec')) {
        $gateSpecModule = Join-Path $SpecRoot 'GateSpec.psm1'
        if (-not (Test-Path -LiteralPath $gateSpecModule -PathType Leaf)) {
            $gateSpecModule = Join-Path $PSScriptRoot '..\..\..\Environment\CentralTest\Tools\Gate\Spec\GateSpec.psm1'
        }
        $gateSpecModule = [IO.Path]::GetFullPath($gateSpecModule)
        if (-not (Test-Path -LiteralPath $gateSpecModule -PathType Leaf)) { throw "缺少统一 GateSpec 归一器：$gateSpecModule" }
        Import-Module $gateSpecModule -Force -DisableNameChecking
    }
    $records = [System.Collections.Generic.List[object]]::new()
    $seen = @{}
    foreach ($document in @(Get-GateSpecDocuments -SpecRoot $SpecRoot -RepoRoot $RepoRoot)) {
        $record = Get-NormalizedGateSpec -Data $document.Data -Path $document.Path -RepoRoot $RepoRoot
        if ($seen.ContainsKey($record.Id)) {
            throw "GateSpec Id 重复：$($record.Id)（$($seen[$record.Id]) / $($record.SpecPath)）"
        }
        $seen[$record.Id] = $record.SpecPath
        $records.Add($record)
    }
    if ($records.Count -eq 0) { throw "GateSpec 未找到任何记录，拒绝生成空表面：$SpecRoot" }
    return @($records | Sort-Object Id)
}

function ConvertTo-GateManifestProjection {
    param([Parameter(Mandatory = $true)]$Record)

    $entry = [ordered]@{
        Domain = $record.Domain
        Args   = $record.RunnerArgs
        Tier   = $record.Tier
        Expect = $record.Expect
        Note   = $record.Note
    }
    if (-not [string]::IsNullOrWhiteSpace($record.Family)) { $entry['Family'] = $record.Family }
    if (-not [string]::IsNullOrWhiteSpace($record.Form)) { $entry['Form'] = $record.Form }
    if (-not [string]::IsNullOrWhiteSpace($record.Carrier)) { $entry['Carrier'] = $record.Carrier }
    if ($record.Mode -eq 'Report') { $entry['Mode'] = 'Report' }
    return $entry
}

function Get-GateManifestContent {
    param([object[]]$Records)
    $data = [ordered]@{}
    foreach ($record in @($Records | Where-Object Scheduled | Sort-Object Id)) {
        $data[$record.Id] = ConvertTo-GateManifestProjection -Record $record
    }
    $body = ConvertTo-SurfacePsd1 -Data $data
    return ((($script:ManifestHeader -join "`n") + "`n") + $body)
}

function Get-GateMarkdownIndexContent {
    param([object[]]$Records)
    $scheduled = @($Records | Where-Object Scheduled | Sort-Object Id)
    $domains = @($scheduled | Group-Object Domain | Sort-Object Name)
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine('# 门禁索引（生成产物，禁手改）')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('> 由 `Generate-GateSurface.ps1` 从 `*.gate.psd1` 的 Domain / Family / Form / Runner 编译生成。')
    [void]$sb.AppendLine('> 新增/改域/改名后重跑该生成器；守卫 = `Check-GateSurfaceFresh.ps1` 与 `Check-GateTaxonomy.ps1`。')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('<!-- PROTO_AUTO:gateIndex:BEGIN -->')
    [void]$sb.AppendLine('')
    foreach ($group in $domains) {
        [void]$sb.AppendLine("## $($group.Name)（$($group.Count) 件）")
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('| Gate | Tier | Expect | Family | Form | 脚本/载体 |')
        [void]$sb.AppendLine('|---|---|---|---|---|---|---|')
        foreach ($record in @($group.Group | Sort-Object Id)) {
            $family = if ($record.Family) { $record.Family } else { '—' }
            $form = if ($record.Form) { $record.Form } else { '—' }
            $script = if ($record.DisplayScript) { $record.DisplayScript -replace '/', '\' } else { '—' }
            [void]$sb.AppendLine("| ``$($record.Id)`` | $($record.Tier) | $($record.Expect) | $family | $form | ``$script`` |")
        }
        [void]$sb.AppendLine('')
    }
    [void]$sb.AppendLine('<!-- PROTO_AUTO:gateIndex:END -->')
    return $sb.ToString().TrimEnd("`r", "`n") + "`n"
}

function Get-GateRegistryContent {
    param([object[]]$Records)
    $data = [ordered]@{}
    foreach ($record in @($Records | Where-Object { $null -ne $_.Runtime } | Sort-Object Id)) {
        $data[$record.Id] = $record.Runtime
    }
    $header = @(
        '# 本文件由 Generate-GateSurface.ps1 从 spec.Runtime 生成，禁止手改。',
        '# Declared/Carrier/Impl/Layer 是运行期实现对账元数据；调度实现路径见 _index.json。'
    ) -join "`n"
    return $header + "`n" + (ConvertTo-SurfacePsd1 -Data $data)
}

function Get-GateInventoryMap {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$GateRoot,
        [Parameter(Mandatory = $true)][string]$SpecRoot
    )
    $map = [ordered]@{}
    $targets = @()
    if (Test-Path -LiteralPath $GateRoot) {
        $targets += @(Get-ChildItem -LiteralPath $GateRoot -Recurse -File -Filter 'Check-*.ps1' -ErrorAction SilentlyContinue)
    }
    if (Test-Path -LiteralPath $SpecRoot) {
        $targets += @(Get-ChildItem -LiteralPath $SpecRoot -Recurse -File -Include '*.gate.psd1', '*.gates.psd1' -ErrorAction SilentlyContinue)
    }
    foreach ($file in @($targets | Sort-Object FullName)) {
        $rel = ConvertTo-SurfaceRelativePath -Root $RepoRoot -Path $file.FullName
        $map[$rel] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    return $map
}

function ConvertTo-SurfaceCanonicalObject {
    param([AllowNull()][object]$Value)
    if ($null -eq $Value) { return $null }
    # 管道中的标量可能带 PSObject 包装；必须先于 pscustomobject 分支返回，
    # 否则字符串会被误序列化成 @{ Length = n }。
    if ($Value -is [string] -or $Value -is [ValueType]) { return $Value }
    if ($Value -is [System.Collections.IDictionary]) {
        $ordered = [ordered]@{}
        foreach ($key in @($Value.Keys | Sort-Object)) {
            $ordered[[string]$key] = ConvertTo-SurfaceCanonicalObject $Value[$key]
        }
        return $ordered
    }
    if ($Value -is [System.Collections.IEnumerable] -and $Value -isnot [string]) {
        # 一元逗号阻止 PowerShell 展开返回值；否则单元素/空数组在调用方会退化成字符串或 $null。
        $items = @($Value | ForEach-Object { ConvertTo-SurfaceCanonicalObject $_ })
        return ,$items
    }
    if ($Value -is [pscustomobject]) {
        $ordered = [ordered]@{}
        foreach ($property in @($Value.PSObject.Properties | Sort-Object Name)) {
            $ordered[$property.Name] = ConvertTo-SurfaceCanonicalObject $property.Value
        }
        return $ordered
    }
    return $Value
}

function Get-GateIndexDocument {
    param([object[]]$Records)
    $gates = [ordered]@{}
    # 测试工程只从现有 PowerShellTests/CSharpTest 文件名索引关联，不递归扫描全仓。
    $testProjectFiles = @()
    foreach ($testRootRel in @('Environment/CentralTest/Frame/PowerShellTests', 'Environment/CentralTest/Frame/CSharpTest')) {
        $testRoot = Join-Path $script:SurfaceRepoRoot ($testRootRel -replace '/', '\')
        if (Test-Path -LiteralPath $testRoot -PathType Container) {
            $testProjectFiles += @(Get-ChildItem -LiteralPath $testRoot -Recurse -Filter '*.csproj' -File -ErrorAction SilentlyContinue)
        }
    }
    foreach ($record in @($Records | Sort-Object Id)) {
        $baselineFull = @()
        foreach ($rel in $record.BaselineFiles) {
            if ([IO.Path]::IsPathRooted($rel)) {
                $full = $rel
            } elseif ($rel -match '^Frame[\\/]PowerShellScript[\\/]Baselines[\\/]') {
                # 已是仓库相对路径（迁移后的显式路径）。
                $full = Join-Path $script:SurfaceRepoRoot ($rel -replace '/', '\')
            } else {
                # spec.Baseline.File 的契约根是 Frame\PowerShellScript\Baselines。
                $full = Join-Path (Join-Path $script:SurfaceRepoRoot 'Frame\PowerShellScript\Baselines') ($rel -replace '/', '\')
            }
            $baselineFull += (ConvertTo-SurfaceRelativePath -Root $script:SurfaceRepoRoot -Path $full)
        }
        $testProjects = @()
        $runnerLeaf = [IO.Path]::GetFileNameWithoutExtension($record.RunnerScript) -replace '^Check-', ''
        if ($runnerLeaf) {
            foreach ($project in $testProjectFiles) {
                if ($project.BaseName -match [regex]::Escape($runnerLeaf)) {
                    $testProjects += (ConvertTo-SurfaceRelativePath -Root $script:SurfaceRepoRoot -Path $project.FullName)
                }
            }
        }
        $gates[$record.Id] = [ordered]@{
            schema       = $record.Schema
            specPath     = $record.SpecPath
            specHash     = $record.SpecHash
            domain       = $record.Domain
            tier         = $record.Tier
            mode         = $record.Mode
            scheduled    = $record.Scheduled
            expect       = $record.Expect
            desc         = $record.Desc
            family       = $record.Family
            form         = $record.Form
            carrier      = $record.Carrier
            script       = ($record.RunnerScript -replace '\\', '/')
            display      = $record.DisplayScript
            args         = $record.RunnerArgs
            phases       = @($record.Phases)
            baselines    = @($baselineFull)
            scopePaths   = @($record.ScopePaths)
            testProjects = @($testProjects | Sort-Object -Unique)
            promotion    = $record.Promotion
            expiry       = $record.Expiry
            runtime      = $record.Runtime
        }
    }
    return (ConvertTo-SurfaceCanonicalObject ([ordered]@{
        schema    = $script:SurfaceSchema
        generator = 'Generate-GateSurface.ps1'
        gates     = $gates
    }))
}

function Get-GateSurfaceArtifacts {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$SpecRoot,
        [Parameter(Mandatory = $true)][string]$GateRoot,
        [Parameter(Mandatory = $true)][string]$ManifestPath,
        [Parameter(Mandatory = $true)][string]$RegistryPath,
        [Parameter(Mandatory = $true)][string]$IndexPath,
        [Parameter(Mandatory = $true)][string]$InventoryPath,
        [string]$MarkdownPath = ''
    )

    $script:SurfaceRepoRoot = $RepoRoot
    $records = @(Get-GateSurfaceRecords -RepoRoot $RepoRoot -SpecRoot $SpecRoot)
    $indexDoc = Get-GateIndexDocument -Records $records
    $inventoryMap = Get-GateInventoryMap -RepoRoot $RepoRoot -GateRoot $GateRoot -SpecRoot $SpecRoot

    $builtAt = (Get-Date).ToString('o')
    if (Test-Path -LiteralPath $InventoryPath) {
        try {
            $old = Get-Content -LiteralPath $InventoryPath -Raw | ConvertFrom-Json
            $oldFiles = [ordered]@{}
            foreach ($p in @($old.files.PSObject.Properties | Sort-Object Name)) { $oldFiles[$p.Name] = $p.Value }
            $same = ($oldFiles.Count -eq $inventoryMap.Count)
            if ($same) {
                foreach ($k in $inventoryMap.Keys) {
                    if (-not $oldFiles.Contains($k) -or [string]$oldFiles[$k] -ne [string]$inventoryMap[$k]) { $same = $false; break }
                }
            }
            if ($same -and $old.builtAt) { $builtAt = [string]$old.builtAt }
        } catch { }
    }
    $inventoryDoc = [ordered]@{
        schema    = 'gate-inventory-v1'
        builtAt   = $builtAt
        generator = 'Generate-GateSurface.ps1'
        files     = $inventoryMap
    }
    $inventoryForJson = [ordered]@{
        schema    = $inventoryDoc.schema
        builtAt   = $inventoryDoc.builtAt
        generator = $inventoryDoc.generator
        files     = $inventoryDoc.files
    }

    $artifacts = [ordered]@{
        $ManifestPath  = Get-GateManifestContent -Records $records
        $RegistryPath  = Get-GateRegistryContent -Records $records
        $IndexPath     = (($indexDoc | ConvertTo-Json -Depth 20) + "`n")
        $InventoryPath = (($inventoryForJson | ConvertTo-Json -Depth 10) + "`n")
    }
    if (-not [string]::IsNullOrWhiteSpace($MarkdownPath)) {
        $artifacts[$MarkdownPath] = Get-GateMarkdownIndexContent -Records $records
    }
    return $artifacts
}

function Write-GateSurfaceArtifacts {
    param([Parameter(Mandatory = $true)][System.Collections.IDictionary]$Artifacts)
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    $changed = @()
    foreach ($path in $Artifacts.Keys) {
        $content = [string]$Artifacts[$path]
        $existing = if (Test-Path -LiteralPath $path) { [IO.File]::ReadAllText($path) } else { $null }
        if ($existing -ne $content) {
            $dir = Split-Path -Parent $path
            if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            [IO.File]::WriteAllText($path, $content, $utf8)
            $changed += $path
        }
    }
    return @($changed)
}

function Get-GateSurfaceFreshViolations {
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$SpecRoot,
        [Parameter(Mandatory = $true)][string]$GateRoot,
        [Parameter(Mandatory = $true)][string]$ManifestPath,
        [Parameter(Mandatory = $true)][string]$RegistryPath,
        [Parameter(Mandatory = $true)][string]$IndexPath,
        [Parameter(Mandatory = $true)][string]$InventoryPath,
        [string]$MarkdownPath = ''
    )

    $violations = [System.Collections.Generic.List[string]]::new()
    try {
        $artifacts = Get-GateSurfaceArtifacts -RepoRoot $RepoRoot -SpecRoot $SpecRoot -GateRoot $GateRoot `
            -ManifestPath $ManifestPath -RegistryPath $RegistryPath -IndexPath $IndexPath -InventoryPath $InventoryPath -MarkdownPath $MarkdownPath
        foreach ($path in $artifacts.Keys) {
            if (-not (Test-Path -LiteralPath $path)) {
                $violations.Add("[S2] 派生面缺失：$path")
                continue
            }
            $actual = [IO.File]::ReadAllText($path)
            $expected = [string]$artifacts[$path]
            if ($path -eq $InventoryPath) {
                try {
                    $a = $actual | ConvertFrom-Json
                    $e = $expected | ConvertFrom-Json
                    if ([string]$a.schema -ne [string]$e.schema) { $violations.Add("[S2] inventory schema 漂移：$path") }
                    # 键分隔符统一为 '/' 后比较：inventory 的历史写入方（runner -Inventory）用 '\'，本模块用 '/'。
                    $aMap = @{}
                    foreach ($p in @($a.files.PSObject.Properties)) { $aMap[($p.Name -replace '\\', '/')] = [string]$p.Value }
                    $eMap = @{}
                    foreach ($p in @($e.files.PSObject.Properties)) { $eMap[($p.Name -replace '\\', '/')] = [string]$p.Value }
                    if ($aMap.Count -ne $eMap.Count) {
                        $violations.Add("[S2] inventory 文件数漂移：actual=$($aMap.Count) expected=$($eMap.Count)")
                    } else {
                        foreach ($key in @($eMap.Keys | Sort-Object)) {
                            if (-not $aMap.ContainsKey($key) -or $aMap[$key] -ne $eMap[$key]) {
                                $violations.Add("[S2] inventory 哈希/路径漂移：$key")
                                break
                            }
                        }
                    }
                } catch {
                    $violations.Add("[S2] inventory 不可解析：$path（$($_.Exception.Message)）")
                }
            } elseif ($actual -ne $expected) {
                $violations.Add("[S2] 派生面不是最新生成结果：$path（运行 Generate-GateSurface.ps1）")
            }
        }
    } catch {
        $violations.Add("[S1] spec 装载/身份校验失败：$($_.Exception.Message)")
    }
    return $violations.ToArray()
}

function Read-GateSurfaceIndex {
    param([Parameter(Mandatory = $true)][string]$IndexPath)
    if (-not (Test-Path -LiteralPath $IndexPath)) { return $null }
    try { return (Get-Content -LiteralPath $IndexPath -Raw | ConvertFrom-Json) } catch { return $null }
}

Export-ModuleMember -Function Get-SurfaceField, Test-SurfaceDictionary, ConvertTo-SurfaceLiteral, ConvertTo-SurfacePsd1,
    ConvertTo-SurfaceRelativePath, Get-NormalizedGateSpec, Get-GateSurfaceRecords, Get-GateManifestContent,
    Get-GateRegistryContent, Get-GateInventoryMap, Get-GateIndexDocument, Get-GateSurfaceArtifacts,
    Write-GateSurfaceArtifacts, Get-GateSurfaceFreshViolations, Read-GateSurfaceIndex,
    Get-GateMarkdownIndexContent, ConvertTo-GateManifestProjection, ConvertTo-SurfaceCanonicalObject
