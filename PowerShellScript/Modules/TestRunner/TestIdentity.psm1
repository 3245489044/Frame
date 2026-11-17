<#
.SYNOPSIS
    测试输入身份面（通用）：内容指纹 / 分项身份 / 运行索引 / 依赖索引读取 / 新鲜度判定。

.DESCRIPTION
    判据边界（不可互换）：
      · 内容指纹（inputFp）—— 复用判定的唯一依据，禁 mtime / 文件长度 / 执行者叙述参与；
      · mtime（Get-FreshnessVerdict）—— 仅构建触发预筛，允许误报，禁作为「可跳过」依据。
    两者同件但不同判据；本件不做选择策略、不执行测试。

    依赖方向（硬约束）：CentralTest → Frame（单向）；本件零 CentralTest 引用、零工程布局假设。
#>

Set-StrictMode -Version Latest

function Get-TestRelativePath {
    <#
    .SYNOPSIS
        仓库相对路径（PS 5.1 兼容；不用 [IO.Path]::GetRelativePath，.NET Framework 无此静态方法）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$Full
    )

    $r = ([IO.Path]::GetFullPath($Root)).TrimEnd('\', '/')
    $f = [IO.Path]::GetFullPath($Full)
    if ($f.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)) {
        return $f.Substring($r.Length).TrimStart('\', '/')
    }
    return $f
}

function Get-TestLineSetHash {
    <#
    .SYNOPSIS
        行集合 → SHA256（排序后拼接；空集返回空串，供上层判「无输入」）。
    #>
    param([string[]]$Lines = @())

    $rows = @($Lines | Where-Object { $null -ne $_ })
    if ($rows.Count -eq 0) { return '' }
    $joined = ($rows | Sort-Object) -join "`n"
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($joined)
        return (($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join '')
    }
    finally { $sha.Dispose() }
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

    $cache = @{}
    if ($CachePath -and (Test-Path -LiteralPath $CachePath)) {
        try {
            $raw = Get-Content -LiteralPath $CachePath -Raw | ConvertFrom-Json
            foreach ($p in $raw.PSObject.Properties) { $cache[$p.Name] = $p.Value }
        }
        catch { $cache = @{} }
    }

    $dirty = $false
    $entries = foreach ($f in $Files) {
        $rel = Get-TestRelativePath -Root $BasePath -Full $f.FullName
        $size = [long]$f.Length
        $ticks = [long]$f.LastWriteTimeUtc.Ticks
        $h = $null
        $c = $cache[$rel]
        if ($null -ne $c -and [long]$c.size -eq $size -and [long]$c.ticks -eq $ticks) {
            $h = [string]$c.hash
        }
        else {
            $h = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
            $cache[$rel] = [pscustomobject]@{ size = $size; ticks = $ticks; hash = $h }
            $dirty = $true
        }
        "$rel=$h"
    }

    $fp = Get-TestLineSetHash -Lines @($entries)

    if ($CachePath -and $dirty) {
        try {
            $dir = Split-Path -Parent $CachePath
            if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $node = [ordered]@{}
            foreach ($k in ($cache.Keys | Sort-Object)) { $node[$k] = @{ size = $cache[$k].size; ticks = $cache[$k].ticks; hash = $cache[$k].hash } }
            ($node | ConvertTo-Json -Depth 3) | Set-Content -LiteralPath $CachePath -Encoding UTF8
        }
        catch { Write-Warning ("[TestIdentity] 写文件哈希缓存失败（不阻断）：{0}" -f $_.Exception.Message) }
    }

    return $fp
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
        specCaseFilter = $SpecCaseFilter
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
        [string[]]$Filters = @()
    )

    $rel = (($ProjectRelativePath -replace '\\', '/').Trim()).ToLowerInvariant()
    if (-not $rel) { throw '[TestIdentity] ProjectRelativePath 为空：单元身份不可构造' }
    $keys = @($Filters | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ } | Sort-Object -Unique)
    return ('{0}::{1}' -f $rel, ($keys -join '&'))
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

    $required = @('carrierFp', 'frameworkFp', 'productFp', 'runSettingsFp', 'envFp', 'caseSetFp', 'knownRedFp')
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

function Test-InputIdentityMatch {
    <#
    .SYNOPSIS
        两组分项指纹的失配清单（空数组 = 完全一致）。

    .OUTPUTS
        失配项：`<key>` = 值不等；`<key>:missing` = 一侧缺失。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Expected,
        [Parameter(Mandatory = $true)][hashtable]$Actual
    )

    $out = New-Object System.Collections.Generic.List[string]
    $keys = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($k in $Expected.get_Keys()) { [void]$keys.Add([string]$k) }
    foreach ($k in $Actual.get_Keys()) { [void]$keys.Add([string]$k) }
    foreach ($k in ($keys | Sort-Object)) {
        if (-not $Expected.ContainsKey($k) -or -not $Actual.ContainsKey($k)) { $out.Add(('{0}:missing' -f $k)); continue }
        if ([string]$Expected[$k] -ne [string]$Actual[$k]) { $out.Add([string]$k) }
    }
    return , $out.ToArray()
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

function Get-FreshnessVerdict {
    <#
    .SYNOPSIS
        新鲜度裁决（mtime 口径）：输入新于产物 ⇒ 需构建；**不**构成「可跳过」判据。

    .OUTPUTS
        pscustomobject { IsStale; StaleUnits = 逐条可读原因 }
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][object[]]$Units,
        [Parameter(Mandatory = $true)][string]$Root,
        [string]$Configuration = 'Debug',
        [string[]]$SharedRoots = @()
    )

    $stale = New-Object System.Collections.Generic.List[string]
    $outputRoot = Join-Path $Root ('BuildOutput\{0}' -f $Configuration)

    foreach ($unit in @($Units)) {
        $projectPath = [string]$unit.ProjectPath
        if (-not $projectPath) { continue }        # ConsoleCheck：可执行产物由别处构建

        $name = [IO.Path]::GetFileNameWithoutExtension($projectPath)
        $asm = @(Get-ChildItem -Path $outputRoot -Recurse -Filter ('{0}.dll' -f $name) -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1)
        if ($asm.Count -eq 0) {
            $stale.Add(('{0}：未找到构建产物（{1}\**\{0}.dll 不存在）' -f $name, ('BuildOutput\{0}' -f $Configuration)))
            continue
        }

        $asmTime = $asm[0].LastWriteTime
        $scanRoots = @((Split-Path -Parent $projectPath))
        foreach ($sr in @($SharedRoots)) { if ($sr -and (Test-Path -LiteralPath $sr)) { $scanRoots += $sr } }

        foreach ($scanRoot in ($scanRoots | Select-Object -Unique)) {
            $newer = @(Get-ChildItem -Path $scanRoot -Recurse -File -Include '*.cs', '*.specs' -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -notmatch '\\BuildOutput\\|\\obj\\|\\bin\\|\\_deprecated\\' -and $_.LastWriteTime -gt $asmTime } |
                Sort-Object LastWriteTime -Descending | Select-Object -First 3)
            foreach ($f in $newer) {
                $stale.Add(('{0}：输入 {1}（{2:MM-dd HH:mm:ss}）新于产物（{3:MM-dd HH:mm:ss}）' -f
                        $name, (Get-TestRelativePath -Root $Root -Full $f.FullName), $f.LastWriteTime, $asmTime))
            }
        }
    }

    $rows = $stale.ToArray()
    return [pscustomobject]@{ IsStale = ($rows.Count -gt 0); StaleUnits = $rows }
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
    'Test-InputIdentityMatch',
    'Read-TestDependencyIndex',
    'Get-FreshnessVerdict',
    'Write-TestJsonAtomic'
)
