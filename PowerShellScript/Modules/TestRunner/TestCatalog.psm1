<#
.SYNOPSIS
    测试工程 catalog（通用）：归一 / 排除归因 / 查询 / 差集 / 读写。

.DESCRIPTION
    唯一枚举实现仍在下游（本仓 = CentralTest 的 Find-TestProject）；本件只做「枚举结果的单源形状」，
    使规划器 / 运行器 / 门禁读同一份 `.test-catalog.json`，不再各自解释工程清单。
    本件不含选择策略、不执行测试、不读测试结果。

    依赖方向（硬约束）：CentralTest → Frame（单向）；本件零 CentralTest 引用。
#>

Set-StrictMode -Version Latest

# 跨件依赖（落盘原子写单源 = TestIdentity）：单独 Import 本件时按需装配同族，已可用即跳过。
$script:IdentitySibling = Join-Path $PSScriptRoot 'TestIdentity.psm1'
if (-not (Get-Command 'Write-TestJsonAtomic' -ErrorAction SilentlyContinue)) {
    if (-not (Test-Path -LiteralPath $script:IdentitySibling)) {
        throw "[TestCatalog] 同族模块缺失（应含 TestIdentity.psm1）：$script:IdentitySibling"
    }
    Import-Module $script:IdentitySibling -Force -DisableNameChecking -Global
}

function Read-TestProjectMeta {
    <#
    .SYNOPSIS
        从 csproj 读取 TFM 与输出程序集名（缺失即 null，不猜默认值）。

    .OUTPUTS
        pscustomobject { Tfm; OutputAssembly; Incomplete }
    #>
    param([Parameter(Mandatory = $true)][string]$ProjectPath)

    $tfm = $null
    $asm = $null
    if (Test-Path -LiteralPath $ProjectPath) {
        try {
            [xml]$doc = Get-Content -LiteralPath $ProjectPath -Raw -ErrorAction Stop
            $tf = @($doc.SelectNodes('//*[local-name()="TargetFramework"]'))
            if ($tf.Count -eq 0) { $tf = @($doc.SelectNodes('//*[local-name()="TargetFrameworks"]')) }
            if ($tf.Count -gt 0) { $tfm = ([string]$tf[0].InnerText).Trim() }
            $an = @($doc.SelectNodes('//*[local-name()="AssemblyName"]'))
            if ($an.Count -gt 0) { $asm = ([string]$an[0].InnerText).Trim() }
        }
        catch { $tfm = $null; $asm = $null }
    }

    return [pscustomobject]@{
        Tfm            = $tfm
        OutputAssembly = $asm
        Incomplete     = ([string]::IsNullOrWhiteSpace($tfm) -or [string]::IsNullOrWhiteSpace($asm))
    }
}

function New-TestCatalog {
    <#
    .SYNOPSIS
        构造 catalog（schema=test-catalog-v1）：唯一枚举面的单源形状。

    .PARAMETER Projects
        枚举结果（未剔除排除面；元素须含 Name / RelativePath / Directory）。

    .PARAMETER Aliases
        别名视图（别名 → @{ Project; Kind; Category }）。

    .PARAMETER Excluded
        排除规则（@{ Pattern; Reason }）；命中即 Enabled=$false 并登记归因。

    .PARAMETER Lanes
        车道/根声明（@{ Id; Roots; Note }），只作视图，不参与裁决。

    .PARAMETER Path
        非空即原子落盘 `.test-catalog.json`。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][object[]]$Projects,
        [hashtable]$Aliases = @{},
        [object[]]$Excluded = @(),
        [object[]]$Lanes = @(),
        [string]$Configuration = 'Debug',
        [string]$Path = ''
    )

    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $nodes = New-Object System.Collections.Generic.List[object]

    if (@($Projects).Count -eq 0) { throw '[TestCatalog] Projects 为空：唯一枚举面不得为空' }

    foreach ($p in @($Projects)) {
        if ($null -eq $p) { continue }
        $rel = [string]$p.RelativePath
        if ([string]::IsNullOrWhiteSpace($rel)) { $rel = [string]$p.FullName }
        if ([string]::IsNullOrWhiteSpace($rel)) { throw '[TestCatalog] 工程缺少 RelativePath/FullName：无法建立唯一枚举面' }
        if (-not $seen.Add($rel)) { throw ("[TestCatalog] 工程重复登记：{0}（枚举面必须唯一）" -f $rel) }

        $enabled = $true
        $reason = ''
        foreach ($ex in @($Excluded)) {
            if ($null -eq $ex) { continue }
            $pattern = [string]$ex.Pattern
            if (-not $pattern) { continue }
            if ([string]$p.Name -match $pattern -or $rel -match $pattern) {
                $enabled = $false
                $reason = if ([string]$ex.Reason) { [string]$ex.Reason } else { 'excluded(no-reason)' }
                break
            }
        }

        $meta = Read-TestProjectMeta -ProjectPath ([string]$p.FullName)
        $nodes.Add([pscustomobject]@{
            Name            = [string]$p.Name
            RelativePath    = $rel
            Directory       = [string]$p.Directory
            FullName        = [string]$p.FullName
            Tfm             = $meta.Tfm
            OutputAssembly  = $meta.OutputAssembly
            MetaIncomplete  = [bool]$meta.Incomplete
            Enabled         = $enabled
            ExclusionReason = $reason
        })
    }

    $projectNodes = @($nodes | Sort-Object -Property RelativePath)

    $aliasNodes = New-Object System.Collections.Generic.List[object]
    foreach ($k in ($Aliases.get_Keys() | Sort-Object)) {
        $def = $Aliases[$k]
        $aliasNodes.Add([pscustomobject]@{
            Id      = [string]$k
            Project = [string]$def.Project
            Kind    = [string]$def.Kind
            Category = [string]$def.Category
        })
    }

    $excludedNodes = New-Object System.Collections.Generic.List[object]
    foreach ($ex in @($Excluded)) {
        if ($null -eq $ex) { continue }
        $exPattern = [string]$ex.Pattern
        $exReason = if ([string]$ex.Reason) { [string]$ex.Reason } else { 'excluded(no-reason)' }
        $exMatched = @()
        if ($exPattern) {
            $exMatched = @($projectNodes | Where-Object {
                    -not $_.Enabled -and (([string]$_.Name -match $exPattern) -or ([string]$_.RelativePath -match $exPattern))
                } | ForEach-Object { [string]$_.RelativePath })
        }
        $excludedNodes.Add([pscustomobject]@{ pattern = $exPattern; reason = $exReason; matched = $exMatched })
    }

    $catalog = [pscustomobject]@{
        schema        = 'test-catalog-v1'
        generatedAt   = [DateTime]::UtcNow.ToString('o')
        configuration = $Configuration
        counts        = [pscustomobject]@{
            discovered = $projectNodes.Count
            enabled    = @($projectNodes | Where-Object { $_.Enabled }).Count
            excluded   = @($projectNodes | Where-Object { -not $_.Enabled }).Count
        }
        projects      = $projectNodes
        aliases       = @($aliasNodes.ToArray())
        excluded      = @($excludedNodes.ToArray())
        lanes         = @($Lanes)
    }

    if ($Path) { Write-TestJsonAtomic -Path $Path -InputObject $catalog }
    return $catalog
}

function Get-TestCatalogProject {
    <#
    .SYNOPSIS
        catalog 内按工程名或仓库相对路径取唯一工程（未命中返回 $null，调用方 fail-fast）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Catalog,
        [string]$Name = '',
        [string]$RelativePath = ''
    )

    foreach ($p in @($Catalog.projects)) {
        if ($RelativePath -and ([string]$p.RelativePath -ieq $RelativePath)) { return $p }
        if ($Name -and ([string]$p.Name -ieq $Name)) { return $p }
    }
    return $null
}

function Compare-TestCatalog {
    <#
    .SYNOPSIS
        两份 catalog 的差集（工程增删 / 元数据变更），供清理与门禁。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Previous,
        [Parameter(Mandatory = $true)]$Current
    )

    $prevMap = @{}
    foreach ($p in @($Previous.projects)) { $prevMap[([string]$p.RelativePath).ToLowerInvariant()] = $p }
    $curMap = @{}
    foreach ($p in @($Current.projects)) { $curMap[([string]$p.RelativePath).ToLowerInvariant()] = $p }

    $added = New-Object System.Collections.Generic.List[string]
    $removed = New-Object System.Collections.Generic.List[string]
    $changed = New-Object System.Collections.Generic.List[string]

    foreach ($k in ($curMap.Keys | Sort-Object)) {
        if (-not $prevMap.ContainsKey($k)) { $added.Add([string]$curMap[$k].RelativePath); continue }
        $a = $prevMap[$k]; $b = $curMap[$k]
        if ([string]$a.Name -ne [string]$b.Name -or
            [string]$a.Tfm -ne [string]$b.Tfm -or
            [string]$a.OutputAssembly -ne [string]$b.OutputAssembly -or
            [bool]$a.Enabled -ne [bool]$b.Enabled) {
            $changed.Add([string]$b.RelativePath)
        }
    }
    foreach ($k in ($prevMap.Keys | Sort-Object)) {
        if (-not $curMap.ContainsKey($k)) { $removed.Add([string]$prevMap[$k].RelativePath) }
    }

    return [pscustomobject]@{
        Added   = @($added.ToArray())
        Removed = @($removed.ToArray())
        Changed = @($changed.ToArray())
    }
}

function Test-TestCatalogSchema {
    <#
    .SYNOPSIS
        catalog 结构校验（门禁与运行器共用同一实现）。

    .OUTPUTS
        违规项数组（空 = 通过）。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Catalog)

    $v = New-Object System.Collections.Generic.List[string]
    if ([string]$Catalog.schema -ne 'test-catalog-v1') { $v.Add(('schema 非法：{0}（应为 test-catalog-v1）' -f [string]$Catalog.schema)) }

    $projects = @($Catalog.projects)
    if ($projects.Count -eq 0) { $v.Add('projects 为空：唯一枚举面不得为空') }

    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in $projects) {
        $rel = [string]$p.RelativePath
        if ([string]::IsNullOrWhiteSpace($rel)) { $v.Add('存在缺 RelativePath 的工程'); continue }
        if (-not $seen.Add($rel)) { $v.Add(('工程重复：{0}' -f $rel)) }
        if ([string]::IsNullOrWhiteSpace([string]$p.Name)) { $v.Add(('工程缺 Name：{0}' -f $rel)) }
        if (-not [bool]$p.Enabled -and [string]::IsNullOrWhiteSpace([string]$p.ExclusionReason)) {
            $v.Add(('排除面缺归因：{0}（禁无理由排除）' -f $rel))
        }
        if ([bool]$p.MetaIncomplete) { $v.Add(('工程元数据不全（TFM/AssemblyName）：{0}' -f $rel)) }
    }

    return , $v.ToArray()
}

function Read-TestCatalog {
    <#
    .SYNOPSIS
        读取 catalog（缺件/损坏/结构不合格即 throw：调用方不得以半份清单继续）。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { throw ("[TestCatalog] catalog 缺失：{0}" -f $Path) }
    try { $catalog = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
    catch { throw ("[TestCatalog] catalog 不可解析：{0}（{1}）" -f $Path, $_.Exception.Message) }

    $violations = Test-TestCatalogSchema -Catalog $catalog
    if (@($violations).Count -gt 0) { throw ("[TestCatalog] catalog 结构不合格：{0}" -f ($violations -join '; ')) }
    return $catalog
}

function Write-TestCatalog {
    <#
    .SYNOPSIS
        写 catalog（原子；结构不合格拒绝落盘）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Catalog,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $violations = Test-TestCatalogSchema -Catalog $Catalog
    if (@($violations).Count -gt 0) { throw ("[TestCatalog] 拒绝落盘（结构不合格）：{0}" -f ($violations -join '; ')) }
    Write-TestJsonAtomic -Path $Path -InputObject $Catalog
}

Export-ModuleMember -Function @(
    'New-TestCatalog',
    'Get-TestCatalogProject',
    'Compare-TestCatalog',
    'Test-TestCatalogSchema',
    'Read-TestCatalog',
    'Write-TestCatalog'
)
