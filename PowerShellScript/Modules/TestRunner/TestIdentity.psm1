<#
.SYNOPSIS
    测试输入身份面（通用）：内容指纹 / 分项身份 / 运行索引 / 依赖索引读取 / 新鲜度判定。

.DESCRIPTION
    判据边界（不可互换）：
      · 内容指纹（inputFp）—— 复用判定的唯一依据，禁 mtime / 文件长度 / 执行者叙述参与；
      · mtime（调用方陈旧扫描）—— 仅构建触发预筛，允许误报，禁作为「可跳过」依据。
    两者同件但不同判据；本件不做选择策略、不执行测试。

    依赖方向（硬约束）：CentralTest → Frame（单向）；本件零 CentralTest 引用、零工程布局假设。
#>

Set-StrictMode -Version Latest

# 内容身份单源（Frame 内核）：哈希/文件集指纹不再在本件自持实现。
# 无 -Force：复用 facade 已加载的同一实例（D-08）。
$__testIdentityBootstrap = Join-Path $PSScriptRoot '..\..\Share\BuildGeneration\Bootstrap.ps1'
if (-not (Test-Path -LiteralPath $__testIdentityBootstrap)) {
    throw "[TestIdentity] 内容身份内核缺失：$__testIdentityBootstrap（禁本地实现顶替）"
}
. $__testIdentityBootstrap
[void](Initialize-BuildGeneration -Path (Join-Path $PSScriptRoot '..\..\Share\BuildGeneration\BuildGeneration.psm1'))

function Get-TestLineSetHash {
    <#
    .SYNOPSIS
        行集合 → SHA256（排序后拼接；空集返回空串，供上层判「无输入」）。
    #>
    param([string[]]$Lines = @())

    $rows = @($Lines | Where-Object { $null -ne $_ })
    if ($rows.Count -eq 0) { return '' }
    return (Get-FingerprintTextHash -Text (($rows | Sort-Object) -join "`n"))
}

function Get-TestContentFingerprint {
    <#
    .SYNOPSIS
        文件集内容指纹：按「相对路径=SHA256」排序后取 SHA256（路径无关、内容敏感）。

    .DESCRIPTION
        CachePath 为 (相对路径, 长度, 最后写入 UTC ticks) → 哈希 的增量缓存：
        命中即零内容读取，未命中才 Get-FileHash。判据仍是内容哈希，缓存只省重算。

    .OUTPUTS
        小写 hex 字符串；文件集为空时返回空串（调用方须显式处理「无输入」）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][System.IO.FileInfo[]]$Files,
        [Parameter(Mandatory = $true)][string]$BasePath,
        [string]$CachePath = ''
    )

    return (Get-FingerprintAggregate -Files $Files -BasePath $BasePath -CachePath $CachePath)
}

function Get-TestInputFp {
    <#
    .SYNOPSIS
        分项指纹 → 单元输入身份（按 key 排序后拼接取 SHA256）。

    .PARAMETER Parts
        分项指纹表（键集固定，见 New-TestRunIndex）；值可为空串（表示该分项无输入），但键必须存在。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][hashtable]$Parts)

    if ($Parts.Count -eq 0) { throw '[TestIdentity] Parts 为空：身份必须由分项组成（禁空身份放行）' }
    $lines = foreach ($k in ($Parts.get_Keys() | Sort-Object)) { '{0}={1}' -f $k, [string]$Parts[$k] }
    return (Get-TestLineSetHash -Lines @($lines))
}

function Get-TestEnvironmentIdentity {
    <#
    .SYNOPSIS
        环境身份（漂移即全量失效）：dotnet / OS / 测试数据根 / 声明式用例过滤器 / 配置 / PS 版本。
    #>
    [CmdletBinding()]
    param(
        [string]$DotnetVersion = '',
        [string]$TestDataRoot = '',
        [string]$SpecCaseFilter = '',
        [string]$Configuration = 'Debug'
    )

    if ([string]::IsNullOrWhiteSpace($DotnetVersion)) {
        if (Get-Command dotnet -ErrorAction SilentlyContinue) {
            try { $DotnetVersion = [string](& dotnet --version 2>$null | Select-Object -First 1) } catch { $DotnetVersion = '' }
        }
    }
    # 未知即显式 Unknown（禁静默省略；AX.NoSilentOutlet）
    if ([string]::IsNullOrWhiteSpace($DotnetVersion)) { $DotnetVersion = 'unknown' }

    return [pscustomobject]@{
        dotnet        = $DotnetVersion
        os            = [string]$env:OS
        osVersion     = [string][System.Environment]::OSVersion.VersionString
        psVersion     = [string]$PSVersionTable.PSVersion
        configuration = $Configuration
        testDataRoot  = $TestDataRoot
        # specCaseFilter 不在此（环境身份是「跨次稳定」面；过滤器作用于本次执行面）。
        # 定向运行的身份见 Get-TestUnitId 的 -CaseFilter，避免「一次过滤 ⇒ 全部单元跨批失效」。
    }
}

function Get-TestUnitId {
    <#
    .SYNOPSIS
        运行单元身份键：`<工程相对路径>::<filters 规范键>`（同一工程带不同过滤器 = 不同身份）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$ProjectRelativePath,
        [string[]]$Filters = @(),
        # 声明式用例过滤器：作用于「本次执行面」，必须进入身份（否则定向子集绿会被全量运行复用）。
        [string]$CaseFilter = ''
    )

    $rel = (($ProjectRelativePath -replace '\\', '/').Trim()).ToLowerInvariant()
    if (-not $rel) { throw '[TestIdentity] ProjectRelativePath 为空：单元身份不可构造' }
    $keys = @($Filters | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ } | Sort-Object -Unique)
    $suffix = if (-not [string]::IsNullOrWhiteSpace($CaseFilter)) {
        # 哈希保证 TRX 文件名合法（caseId 可能含路径/引号等字符）
        'case:' + (Get-FingerprintTextHash -Text $CaseFilter).Substring(0, 16)
    }
    else { '' }
    return ('{0}::{1}{2}' -f $rel, ($keys -join '&'), $(if ($suffix) { '&' + $suffix } else { '' }))
}

function New-TestRunIndex {
    <#
    .SYNOPSIS
        运行索引（.test-index.json）：逐单元身份快照 + 分项指纹 → inputFp。

    .DESCRIPTION
        Units 每项须带 Parts（分项已由调用方按「内容」采集）；本件只做组合与落盘，
        不采集分项、不做复用裁决。

    .PARAMETER Units
        元素：@{ UnitId | (ProjectRelativePath + Filters); Project; Kind; Filters; Deps; Parts
                 [; Reused; Reason; PreviousInputFp; Force] }
        Reused/Reason/PreviousInputFp/Force 为本轮复用裁决事实（缺省 = 未复用 / 无前值），
        与 InputFp 同落 index，供门禁 `Check-TestIncremental` 复算 T1–T5。

    .PARAMETER Environment
        Get-TestEnvironmentIdentity 的产物（参与身份；漂移即全量失配）。

    .PARAMETER RunId
        本批运行号（同批「恰一次」的载体；缺省 = 空串，门禁不做批次一致性判据）。

    .PARAMETER Path
        非空即原子落盘（.test-index.json）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][object[]]$Units,
        [Parameter(Mandatory = $true)]$Environment,
        [string]$Configuration = 'Debug',
        [string]$RunId = '',
        [string]$Path = ''
    )

    # 可选取值（StrictMode 安全：属性缺失即缺省，不抛 PropertyNotFound）
    $optional = {
        param($Node, [string]$Name, $Default)
        $prop = $Node.PSObject.Properties[$Name]
        if ($null -eq $prop) { return $Default }
        return $prop.Value
    }

    $required = @('carrierFp', 'frameworkFp', 'productFp', 'productSrcFp', 'runSettingsFp', 'envFp', 'caseSetFp', 'knownRedFp')
    $nodes = New-Object System.Collections.Generic.List[object]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)

    if (@($Units).Count -eq 0) { throw '[TestIdentity] Units 为空：不生成运行索引（禁以空索引冒充「无输入」）' }

    foreach ($unit in @($Units)) {
        if ($null -eq $unit) { continue }
        $unitId = [string]$unit.UnitId
        if ([string]::IsNullOrWhiteSpace($unitId)) {
            $rel = [string]$unit.ProjectRelativePath
            if ([string]::IsNullOrWhiteSpace($rel)) { $rel = [string]$unit.Project }
            $unitId = Get-TestUnitId -ProjectRelativePath $rel -Filters @($unit.Filters)
        }
        if (-not $seen.Add($unitId)) { throw ("[TestIdentity] 单元身份重复：{0}（身份必须唯一，禁静默覆盖）" -f $unitId) }

        $parts = $unit.Parts
        if ($null -eq $parts -or -not ($parts -is [hashtable]) -or $parts.Count -eq 0) {
            throw ("[TestIdentity] 单元缺少分项指纹：{0}（禁空身份）" -f $unitId)
        }
        $missing = @($required | Where-Object { -not $parts.ContainsKey($_) })
        if ($missing.Count -gt 0) {
            throw ("[TestIdentity] 单元分项不齐：{0} 缺 {1}（禁静默降维身份）" -f $unitId, ($missing -join ', '))
        }

        $nodes.Add([pscustomobject]@{
            UnitId   = $unitId
            Project  = [string]$unit.Project
            Kind     = [string]$unit.Kind
            Filters  = @($unit.Filters)
            Deps     = @($unit.Deps)
            Parts    = $parts
            InputFp  = (Get-TestInputFp -Parts $parts)
            Reused   = [bool](& $optional $unit 'Reused' $false)
            Reason   = [string](& $optional $unit 'Reason' '')
            PreviousInputFp = [string](& $optional $unit 'PreviousInputFp' '')
            Force    = [bool](& $optional $unit 'Force' $false)
            RunId    = [string](& $optional $unit 'RunId' $RunId)
        })
    }

    $index = [pscustomobject]@{
        schema        = 'test-index-v1'
        generatedAt   = [DateTime]::UtcNow.ToString('o')
        runId         = $RunId
        configuration = $Configuration
        environment   = $Environment
        unitCount     = $nodes.Count
        units         = @($nodes.ToArray())
    }

    if ($Path) { Write-TestJsonAtomic -Path $Path -InputObject $index }
    return $index
}

function Read-TestDependencyIndex {
    <#
    .SYNOPSIS
        读取编译级依赖索引（测试工程 → 引用的仓库自有产品 dll 路径）。

    .DESCRIPTION
        缺件/不可解析 ⇒ Present=$false + Reason（调用方据此置 reusable=false，并逐条可见），不静默降级。
        支持两种形态：JSON 数组；或 MSBuild 逐行 JSONL（每行一个 {"path": "..."}）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$ProjectName,
        [string]$Path = '',
        [string[]]$ExcludeNamePatterns = @('^(Microsoft\.|System\.|Newtonsoft\.Json)')
    )

    if (-not $Path) { $Path = Join-Path $Root ('BuildOutput\.test-deps\{0}.json' -f $ProjectName) }
    if (-not (Test-Path -LiteralPath $Path)) {
        return [pscustomobject]@{ Project = $ProjectName; Path = $Path; Present = $false; Reason = 'missing'; Deps = @() }
    }

    $deps = New-Object System.Collections.Generic.List[string]
    try {
        $raw = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($raw)) { throw 'empty' }
        if ($raw.TrimStart().StartsWith('[')) {
            foreach ($e in @($raw | ConvertFrom-Json)) {
                $p = if ($e -is [string]) { [string]$e } elseif ($null -ne $e.path) { [string]$e.path } else { '' }
                if ($p) { $deps.Add($p) }
            }
        }
        else {
            foreach ($line in @($raw -split "`r?`n")) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                $o = $line | ConvertFrom-Json
                if ($null -ne $o.path) { $deps.Add([string]$o.path) }
                elseif ($null -ne $o.deps) {
                    foreach ($d in @($o.deps)) {
                        if ($d -is [string]) { $deps.Add([string]$d) }
                        elseif ($null -ne $d.path) { $deps.Add([string]$d.path) }
                    }
                }
            }
        }
    }
    catch {
        return [pscustomobject]@{ Project = $ProjectName; Path = $Path; Present = $false; Reason = ('parse-error: ' + $_.Exception.Message); Deps = @() }
    }

    $filtered = @($deps | Where-Object {
            $leaf = [IO.Path]::GetFileName([string]$_)
            $noise = $false
            foreach ($rx in $ExcludeNamePatterns) { if ($leaf -match $rx) { $noise = $true; break } }
            -not $noise -and $leaf
        } | Sort-Object -Unique)

    return [pscustomobject]@{ Project = $ProjectName; Path = $Path; Present = $true; Reason = ''; Deps = $filtered }
}

function Write-TestJsonAtomic {
    <#
    .SYNOPSIS
        JSON 原子落盘（临时文件 + 覆盖移动），防半截文件被下轮读成「未命中」。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)]$InputObject,
        [int]$Depth = 8
    )

    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $tmp = '{0}.tmp-{1}' -f $Path, $PID
    ($InputObject | ConvertTo-Json -Depth $Depth) | Set-Content -LiteralPath $tmp -Encoding UTF8
    Move-Item -LiteralPath $tmp -Destination $Path -Force
}

Export-ModuleMember -Function @(
    'Get-TestContentFingerprint',
    'Get-TestInputFp',
    'Get-TestEnvironmentIdentity',
    'Get-TestUnitId',
    'New-TestRunIndex',
    'Read-TestDependencyIndex',
    'Write-TestJsonAtomic'
)
