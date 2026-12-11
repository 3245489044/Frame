#requires -Version 5.1
<#
GateBaseline.psm1 —— 门禁基线装载与规范校验（纯原语，无判据语义）

设计：
  · 基线单源 = Frame\PowerShellScript\Baselines\<Gate>.psd1（纯数据）；脚本内禁内联数值基线；
  · 每条基线必带 Origin ∈ {Derived,Debt,Verdict}（四分事实，见 Baselines\README.md）；
  · 内联基线的**唯一定义** = Get-InlineBaselineRegex（守卫 U1 与负对照 U5 共用同一正则，防两套口径）。

用法（门禁脚本头部）：
    Import-Module (Join-Path $PSScriptRoot '..\..\Baselines\GateBaseline.psm1') -Force
    $b = Import-GateBaseline -Name <Gate>
#>

$script:BaselinesRoot = $PSScriptRoot
$script:Index = $null
$script:SpecModeByName = $null
$script:SpecPromotionByName = $null
$script:SpecBaselinePathByName = $null

function Get-BaselinesRoot
{
    return $script:BaselinesRoot
}

<#
.SYNOPSIS
    判定件是否属于「非单件」面（文件名或任一路径段以 `_` 前缀）。
.DESCRIPTION
    约定（Baselines\README.md）：`_` 前缀 = 清册/登记表，不进入单件门禁基线判据。
    目录段同样生效 ⇒ `_registers\` / `_legacy\` 等子目录不会污染单件面（目录轴可扩展）。
#>
function Test-NonSingleBaseline
{
    param([Parameter(Mandatory = $true)][string]$Path)

    $root = $script:BaselinesRoot.TrimEnd('\')
    $rel = $Path
    if ($rel.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase))
    {
        $rel = $rel.Substring($root.Length)
    }
    foreach ($seg in @($rel -split '\\'))
    {
        if ($seg -and $seg.StartsWith('_')) { return $true }
    }
    return $false
}

<#
.SYNOPSIS
    单件门禁基线名字索引（文件名主干 → 绝对路径；递归；重名即抛）。
.DESCRIPTION
    支持目录分域落点 `Baselines\<Domain>\<Gate>.psd1`（域与 directory-map.json 的 gateDomains 同源）。
    重名 = 消费端绑定不确定 ⇒ fail-closed 抛错，禁静默取先命中项。
#>
function Get-BaselineIndex
{
    param([switch]$Refresh)

    if (-not $Refresh -and $null -ne $script:Index) { return $script:Index }

    $map = @{}
    foreach ($f in @(Get-ChildItem -LiteralPath $script:BaselinesRoot -Recurse -Filter '*.psd1' -File -ErrorAction SilentlyContinue))
    {
        if (Test-NonSingleBaseline -Path $f.FullName) { continue }
        $name = [IO.Path]::GetFileNameWithoutExtension($f.Name)
        if ($map.ContainsKey($name))
        {
            throw "门禁基线重名：$name.psd1（$($map[$name]) / $($f.FullName)）⇒ 消费端绑定不确定；约定见 Baselines\README.md"
        }
        $map[$name] = $f.FullName
    }
    $script:Index = $map
    return $map
}

<#
.SYNOPSIS
    装载单件门禁基线（缺文件即抛：禁隐式空基线导致判据空转）。
#>
function Get-BaselineSpecMetadata
{
    param([switch]$Refresh)

    if (-not $Refresh -and $null -ne $script:SpecModeByName) { return }
    $script:SpecModeByName = @{}
    $script:SpecPromotionByName = @{}
    $script:SpecBaselinePathByName = @{}
    try
    {
        $repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
        if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'Environment\CentralTest\Tools\Gate\Spec'))) {
            $repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
        }
        $indexPath = Join-Path $repoRoot 'Environment\CentralTest\Tools\Gate\Spec\_index.json'
        if (-not (Test-Path -LiteralPath $indexPath)) { return }
        $doc = Get-Content -LiteralPath $indexPath -Raw | ConvertFrom-Json
        foreach ($property in @($doc.gates.PSObject.Properties))
        {
            $gate = $property.Name
            $entry = $property.Value
            $mode = [string]$entry.mode
            if ($mode -eq 'Report') { $script:SpecModeByName[$gate] = 'shadow' }
            elseif ($mode -eq 'Enforce') { $script:SpecModeByName[$gate] = 'enforce' }
            if ($null -ne $entry.promotion) { $script:SpecPromotionByName[$gate] = $entry.promotion }
            foreach ($rel in @($entry.baselines))
            {
                if ([string]::IsNullOrWhiteSpace([string]$rel)) { continue }
                $name = [IO.Path]::GetFileNameWithoutExtension([string]$rel)
                $full = [IO.Path]::GetFullPath((Join-Path $repoRoot ([string]$rel)))
                if (-not $script:SpecBaselinePathByName.ContainsKey($name)) {
                    $script:SpecBaselinePathByName[$name] = @($full)
                } elseif (@($script:SpecBaselinePathByName[$name]) -notcontains $full) {
                    $script:SpecBaselinePathByName[$name] = @($script:SpecBaselinePathByName[$name]) + $full
                }
                if (-not $script:SpecModeByName.ContainsKey($name)) { $script:SpecModeByName[$name] = $script:SpecModeByName[$gate] }
                if (-not $script:SpecPromotionByName.ContainsKey($name)) { $script:SpecPromotionByName[$name] = $entry.promotion }
            }
        }
    }
    catch
    {
        # 索引缺失/损坏时仍允许按文件名装载事实基线（原 U13/GateSurfaceFresh 判红已随门禁层于 2026-12-11 删除，静默降级不再可见化）。
        $script:SpecModeByName = @{}
        $script:SpecPromotionByName = @{}
        $script:SpecBaselinePathByName = @{}
    }
}

function Get-GateSpecMode
{
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [string]$Default = 'enforce'
    )
    Get-BaselineSpecMetadata
    if ($script:SpecModeByName.ContainsKey($Name)) { return [string]$script:SpecModeByName[$Name] }
    return $Default
}

function Import-GateBaseline
{
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [string]$Path = ''
    )

    if (-not [string]::IsNullOrWhiteSpace($Path))
    {
        $root = [IO.Path]::GetFullPath($script:BaselinesRoot)
        $candidate = if ([IO.Path]::IsPathRooted($Path)) { [IO.Path]::GetFullPath($Path) }
                     else { [IO.Path]::GetFullPath((Join-Path $root $Path)) }
        if (-not $candidate.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase))
        {
            throw "基线越出 Baselines 根：$Path"
        }
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { throw "门禁基线文件缺失：$Path" }
        $baselinePath = $candidate
    }
    else
    {
        Get-BaselineSpecMetadata
        $specPaths = @()
        if ($script:SpecBaselinePathByName.ContainsKey($Name)) { $specPaths = @($script:SpecBaselinePathByName[$Name]) }
        if ($specPaths.Count -gt 1)
        {
            throw "spec 中同名基线对应多个路径，无法为 $Name 唯一选择：$($specPaths -join '; ')"
        }
        $specPath = if ($specPaths.Count -eq 1) { [string]($specPaths[0]) } else { '' }
        if (-not [string]::IsNullOrWhiteSpace($specPath))
        {
            $root = [IO.Path]::GetFullPath($script:BaselinesRoot)
            if (-not $specPath.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase))
            {
                throw "spec 基线越出 Baselines 根：$Name -> $specPath"
            }
            if (-not (Test-Path -LiteralPath $specPath -PathType Leaf)) { throw "spec 声明的基线文件缺失：$Name -> $specPath" }
            $baselinePath = $specPath
        }
        else
        {
            $index = Get-BaselineIndex
            if (-not $index.ContainsKey($Name))
            {
                throw "门禁基线文件缺失：$Name.psd1（根 = $($script:BaselinesRoot)；禁内联基线常量；约定见 Baselines\README.md）"
            }
            $baselinePath = $index[$Name]
        }
    }

    $data = Import-PowerShellDataFile -LiteralPath $baselinePath
    Get-BaselineSpecMetadata
    # 兼容旧脚本：Mode/FlipBy 的作者面已迁到 spec，这里只注入只读有效投影。
    if ($script:SpecModeByName.ContainsKey($Name))
    {
        $data['Mode'] = $script:SpecModeByName[$Name]
    }
    if ($script:SpecPromotionByName.ContainsKey($Name) -and $null -ne $script:SpecPromotionByName[$Name])
    {
        $data['FlipBy'] = $script:SpecPromotionByName[$Name]
    }
    return $data
}

<#
.SYNOPSIS
    列出全部**单件**门禁基线文件（排除 `_` 前缀的清册/登记表）。
#>
function Get-BaselineFiles
{
    # 单根（SR-2a 已并入遗留子根：禁第二基线根 ⇒ 本函数不得再枚举其他根）
    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($f in @(Get-ChildItem -LiteralPath $script:BaselinesRoot -Recurse -Filter '*.psd1' -File -ErrorAction SilentlyContinue))
    {
        if (Test-NonSingleBaseline -Path $f.FullName) { continue }
        $files.Add($f)
    }
    return $files.ToArray()
}

<#
.SYNOPSIS
    校验基线条目类型（Origin 必填且受限；Debt/Verdict 必带 DueWhen）。
.OUTPUTS
    违规串列表（空 = 合规）。
#>
function Test-BaselineEntryTyped
{
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)]$Data
    )

    $allowed = @('Derived', 'Debt', 'Verdict')
    $violations = [System.Collections.Generic.List[string]]::new()

    if ($Data -isnot [System.Collections.IDictionary])
    {
        $violations.Add("[U3] $Name：基线根须为哈希表")
        return , $violations
    }

    # 条目 = 值中带 Origin 注记的哈希表（本表约定：每个事实行自带 Origin/DueWhen）
    foreach ($key in $Data.Keys)
    {
        $value = $Data[$key]
        $rows = if ($value -is [System.Collections.IDictionary]) { @($value) }
                elseif ($value -is [System.Collections.IEnumerable] -and $value -isnot [string]) { @($value) }
                else { @() }

        foreach ($row in $rows)
        {
            if ($row -isnot [System.Collections.IDictionary]) { continue }
            if (-not $row.Contains('Origin')) { continue }   # 非事实行（如 Schema/Notes）不计

            $origin = [string]$row['Origin']
            if ($origin -notin $allowed)
            {
                $violations.Add("[U3] $Name.$key：Origin='$origin' 非法（须 ∈ {Derived,Debt,Verdict}）")
                continue
            }

            $due = [string]$row['DueWhen']
            if ($origin -in @('Debt', 'Verdict') -and [string]::IsNullOrWhiteSpace($due))
            {
                $violations.Add("[U3] $Name.$key：Origin=$origin 缺 DueWhen（销账/重裁条件，禁无期债务）")
            }
        }
    }

    return , $violations
}

<#
.SYNOPSIS
    内联数值基线的唯一正则定义（守卫 U1 扫描面 + 负对照 U5 共用）。
.DESCRIPTION
    匹配「名字含 Baseline 的变量被赋十进制字面量」，如 `$k2Baseline = 5` / `$baseline = 0`。
    刻意**不**匹配「比较阈值」（如 `-ge 6`）：后者是判据本体，属判据载体治理（SR-4），不属基线清册。
#>
function Get-InlineBaselineRegex
{
    return '\$(?<name>[A-Za-z_][A-Za-z0-9_]*[Bb]aseline[A-Za-z0-9_]*)\s*=\s*(?<value>\d+)'
}

<#
.SYNOPSIS
    path-key-v1 门禁接线的唯一实现（CF-W 棘轮门共用；新增基线只需加一行调用）。

.DESCRIPTION
    迁移前：计数键 = 物理路径；迁移后：计数键 = 语义键（ns:/mod:），且基线键必须能解析。
    这段差异收进本函数，避免每个门禁各抄一遍——**漏接不是静默通过，而是必然判红**：
    基线是 ns: 键、计数是物理路径 ⇒ Test-BaselineNoIncrease 把每条命中都报成「新增散落点」。

    判据（全部 fail-closed；任一不成立 ⇒ 打印明细并 exit 2）：
      ① 守恒：FileCounts.Sum 必须显式登记且等于键值之和（改计数不改 Sum 即红）；
      ② 闭合：基线键全部可解析（缺失 / 歧义 / 销账复活 / 销账字段非法 ⇒ exit 2）；
      ③ 清册：当前键与 _pathkey-ledger.json 对账（新增未入册 / 删除未销账 ⇒ exit 2）；
      ④ 清册文件缺失 ⇒ exit 2（禁无册运行）；
      ⑤ 完备性（给了 -Hits 才判）：每个命中键必须在 FileCounts 或 Exemptions 里，
         否则 = 未登记存量 ⇒ exit 2（守恒只验 Sum，看不见「作用域内命中从未登记」）。

    未迁移基线（无 PathKeys 块）⇒ 返回 Migrated=$false、KeyIndex=$null，调用方维持旧物理路径计数。

.PARAMETER ScanFiles
    与门禁判据同源的扫描面文件清单（禁用另一份清单，防索引面与判据面漂移）。
.PARAMETER Hits
    门禁判据的命中项（与 Get-ConstraintWallCounts 同一份）。给出即启用⑤完备性判据。

.OUTPUTS
    [pscustomobject] Migrated / Gate / KeyIndex / Keys / Sum / Completeness
#>
function Initialize-PathKeyGate
{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Baseline,
        [Parameter(Mandatory = $true)][string]$Gate,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][string[]]$ScanFiles,
        [AllowNull()][object[]]$Hits = $null
    )

    if (-not $Baseline.Contains('PathKeys'))
    {
        return [pscustomobject]@{ Migrated = $false; Gate = $Gate; KeyIndex = $null; Keys = 0; Sum = $null; Completeness = $null; ExemptKeys = @() }
    }

    Import-Module (Join-Path $script:BaselinesRoot '..\Modules\Constraint\PathKeys.psm1') -Force -DisableNameChecking

    $baselineCounts = [hashtable]$Baseline.FileCounts.Value
    $writeOffs = if ($Baseline.Contains('WriteOffs')) { @($Baseline.WriteOffs.Value) } else { @() }
    $fatal = [System.Collections.Generic.List[string]]::new()

    # ① 守恒判据：Sum 是显式登记值，不由运行时重算覆盖。
    $sum = 0
    foreach ($v in @($baselineCounts.Values)) { $sum += [int]$v }
    if (-not $Baseline.FileCounts.Contains('Sum'))
    {
        $fatal.Add("基线 $Gate 的 FileCounts 缺 Sum（守恒判据缺失 ⇒ 计数被静默改动也不会发现）")
    }
    elseif ([int]$Baseline.FileCounts.Sum -ne $sum)
    {
        $fatal.Add("基线 $Gate 的 FileCounts.Sum=$([int]$Baseline.FileCounts.Sum) ≠ 键值和 $sum（改计数必须同步改 Sum）")
    }

    # ② 键闭合（含销账复活 / 销账字段非法）。
    $keyIndex = New-PathKeyIndex -Root $Root -Files $ScanFiles
    $closure = Test-PathKeyClosure -Root $Root -Keys @($baselineCounts.Keys) -Index $keyIndex -WriteOffs $writeOffs -Gate $Gate
    Write-PathKeySurvival -Closure $closure
    foreach ($m in @($closure.Fatal)) { if ($m) { $fatal.Add([string]$m) } }

    # ③ 清册对账（防悄悄删键 / 未入册新键）。
    $ledgerPath = Join-Path $script:BaselinesRoot ([string]$Baseline.PathKeys.Ledger -replace '/', '\')
    if (-not (Test-Path -LiteralPath $ledgerPath))
    {
        $fatal.Add("path-key 清册缺失：$ledgerPath（禁无册运行）")
    }
    else
    {
        $ledger = Get-Content -LiteralPath $ledgerPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $ledgerCheck = Test-PathKeyLedger -Ledger $ledger -Gate $Gate -Keys @($baselineCounts.Keys) -WriteOffs $writeOffs
        foreach ($m in @($ledgerCheck.Fatal)) { if ($m) { $fatal.Add([string]$m) } }
    }

    # ⑤ 完备性：命中项必须在基线或豁免里。守恒只验 Sum，看不见「作用域内命中从未登记」的存量债。
    $completeness = $null
    $exemptKeys = @()
    if ($null -ne $Hits)
    {
        $exemptions = if ($Baseline.Contains('Exemptions')) { @($Baseline.Exemptions.Value) } else { @() }
        $exemptKeys = @($exemptions | ForEach-Object { [string]$_.Key } | Where-Object { $_ })
        $completeness = Test-PathKeyCompleteness -Gate $Gate -Hits $Hits -Index $keyIndex `
            -BaselineKeys @($baselineCounts.Keys) -Exemptions $exemptions
        Write-Host ("[path-key] 扫描面命中覆盖：命中 {0} 处 ⇒ 已登记 {1} 处 / 豁免 {2} 处 / 未登记 {3} 键" -f `
                [int]$completeness.HitTotal, [int]$completeness.Registered, [int]$completeness.Exempt, [int]$completeness.UnregisteredKeys) `
            -ForegroundColor $(if ($completeness.UnregisteredKeys -gt 0) { 'Yellow' } else { 'Gray' })
        foreach ($m in @($completeness.Fatal)) { if ($m) { $fatal.Add([string]$m) } }
    }

    # ⑥ 基线真实性：基线值 > 实测 ⇒ 债务已还但未销账。只减不增看不见这一维（棘轮比现实更松）。
    $inflation = $null
    if ($null -ne $Hits)
    {
        $actual = @{}
        foreach ($h in @($Hits))
        {
            if ($null -eq $h) { continue }
            try { $k = ConvertTo-PathKey -Index $keyIndex -RelativePath ([string]$h.File) }
            catch { continue }
            if ($actual.ContainsKey($k)) { $actual[$k] = [int]$actual[$k] + 1 } else { $actual[$k] = 1 }
        }
        $inflation = Test-PathKeyInflation -Gate $Gate -Counts $actual -Baselines $baselineCounts
        Write-Host ("[path-key] 基线真实性：虚高 {0} 键 / {1} 处（基线值 > 实测 ⇒ 应销账或登记豁免）" -f `
                [int]$inflation.InflatedKeys, [int]$inflation.OverCount) `
            -ForegroundColor $(if ($inflation.InflatedKeys -gt 0) { 'Red' } else { 'Gray' })
        foreach ($m in @($inflation.Fatal)) { if ($m) { $fatal.Add([string]$m) } }
    }

    if ($fatal.Count -gt 0)
    {
        foreach ($m in $fatal) { Write-Host "[FAIL] $m" -ForegroundColor Red }
        Write-Host '结论：路径键不可判定（exit 2），不是通过。' -ForegroundColor Red
        exit 2
    }

    return [pscustomobject]@{ Migrated = $true; Gate = $Gate; KeyIndex = $keyIndex; Keys = $baselineCounts.Count; Sum = $sum; Completeness = $completeness; Inflation = $inflation; ExemptKeys = $exemptKeys }
}

# 装载契约：**必须** `Import-Module <path> -Force`。
#   实测（SR-W1c 验证批）：点源 `. <path>.psm1` **不会**把函数带进调用方作用域 ⇒ 消费方报
#   「术语 'Get-InlineBaselineRegex' 不会被识别为 cmdlet、函数…」。故消费方一律 Import-Module。
#   因用 Import-Module，本件**禁** `Export-ModuleMember`（无它时函数默认全导出，有它反而需逐名登记）。
