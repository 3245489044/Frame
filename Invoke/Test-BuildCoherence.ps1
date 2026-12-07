#requires -Version 7.0
<#
.SYNOPSIS
    运行目录「混合部署」检测 —— 判断同一目录内的程序集是否来自同一次构建。
.DESCRIPTION
    判据载体 = 内容指纹（SHA256）与构建身份（.build-identity.json）的逐文件 buildId；
    mtime 仅作证据展示，以及「发布后是否又被写入」这一事实的旁证（POST_BUILD_MUTATION）。

    红色（退出码 1）：
      IDENTITY_MISSING       目录无构建身份（默认要求；-AllowUnstamped 降为黄）
      ROSTER_TAMPERED        身份文件自身指纹与内容不符（被手改）
      MANIFEST_MISMATCH      manifest.json 实际内容指纹 ≠ 身份记录
      ASSEMBLY_DRIFT         程序集当前 SHA256 ≠ 身份记录（覆盖「运行期被重新写入」）
      ASSEMBLY_MISSING       身份登记的程序集已缺失（半套产物）
      ASSEMBLY_UNLISTED      出现身份未登记的程序集（发布后又被构建写入）
      POST_BUILD_MUTATION    程序集写入时刻晚于身份 committedUtc + slack（-IgnoreTimestamps 关）
      PROVENANCE_MIXED       仅 -StrictSameBuild 时红：目录内程序集分属多个 buildId
    黄色（不改变退出码）：
      IDENTITY_FOREIGN       身份记录的 root 与当前目录不同（整体拷贝部署，默认只告警）
      PROVENANCE_MIXED       未开 -StrictSameBuild 时：多 buildId 但内容全部可追溯
      MTIME_MULTI_CLUSTER    无/有身份时的 mtime 聚类证据（-FailOnMtimeCluster 可转红）
      BAKE_MANIFEST_STALE    csharp-bake.manifest.json 报陈旧/缺件（源比产物新）
      SIBLING_COPY_DIVERGED  与 -CompareWith 目录同名程序集内容不同

    误报条件（设计边界）：
      · 整体拷贝 Runtime（root 字段不同）→ 仅 IDENTITY_FOREIGN 黄；
      · 正常增量发布字节不变会继承旧 buildId → 默认不判红，开启 -StrictSameBuild 会红；
      · robocopy/touch/杀软改写时间戳但字节不变 → POST_BUILD_MUTATION 误报（用 -IgnoreTimestamps）；
      · 用户自行放入的第三方 dll → ASSEMBLY_UNLISTED（属真实「未登记产物」，需重新发布或移出）；
      · -Fast 只比对 size（同大小替换会漏报）；
      · 无身份目录只能给出 mtime 聚类旁证，不能证明同源（默认不红，需 -FailOnMtimeCluster）。
.PARAMETER Root
    待检测目录；缺省为仓库根 Runtime。
.EXAMPLE
    pwsh Frame\Invoke\Test-BuildCoherence.ps1 -Root 'D:\Project\Main\Runtime'
.EXAMPLE
    pwsh Frame\Invoke\Test-BuildCoherence.ps1 -Root 'Frame\CsharpPrj\BuildOutput\Debug' -Json
.OUTPUTS
    退出码：0 = 同源（可含黄色）；1 = 混合/漂移；2 = 参数或 IO 异常。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Json,
    [switch]$Fast,
    [switch]$AllowUnstamped,
    [switch]$StrictSameBuild,
    [switch]$IgnoreTimestamps,
    [int]$TimestampSlackMinutes = 2,
    [int]$ClusterGapMinutes = 10,
    [switch]$FailOnMtimeCluster,
    [switch]$AllFiles,
    [string[]]$CompareWith = @(),
    [string]$BakeManifest = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repoRoot 'Projects\BuildFramework\Foundation\BuildIdentity.psm1') -Force -Global
Import-Module (Join-Path $repoRoot 'Projects\BuildFramework\Foundation\Hash.psm1') -Force -Global

function New-Finding {
    param([string]$Code, [string]$Severity, [string]$Path = '', [string]$Detail = '')
    return [pscustomobject][ordered]@{ code = $Code; severity = $Severity; path = $Path; detail = $Detail }
}

function Get-OptionalProperty {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $null }
    $p = $Object.PSObject.Properties[$Name]
    if ($null -eq $p) { return $null }
    return $p.Value
}

function Get-MtimeClusters {
    <#
    .SYNOPSIS
        程序集写入时刻聚类（旁证）：相邻写入间隔超过阈值即分簇。
    #>
    param([object[]]$Items = @(), [int]$GapMinutes = 10)

    $sorted = @($Items | Where-Object { $null -ne $_ } | Sort-Object -Property mtimeUtc)
    if ($sorted.Count -eq 0) { return @() }
    $clusters = [System.Collections.Generic.List[object]]::new()
    $current = [System.Collections.Generic.List[object]]::new()
    $last = $null
    foreach ($item in $sorted) {
        $t = [DateTime]::Parse([string]$item.mtimeUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        if ($null -ne $last -and ($t - $last).TotalMinutes -gt $GapMinutes -and $current.Count -gt 0) {
            $clusters.Add($current.ToArray())
            $current = [System.Collections.Generic.List[object]]::new()
        }
        $current.Add([pscustomobject]@{ path = $item.path; timeUtc = $t })
        $last = $t
    }
    if ($current.Count -gt 0) { $clusters.Add($current.ToArray()) }
    return $clusters.ToArray()
}

function Get-DirectoryArtifacts {
    param([string]$Directory, [switch]$IncludeAll)

    $rootFull = [IO.Path]::GetFullPath($Directory).TrimEnd('\')
    $items = [System.Collections.Generic.List[object]]::new()
    foreach ($f in @(Get-ChildItem -LiteralPath $rootFull -Recurse -File -Force -ErrorAction SilentlyContinue)) {
        $rel = [IO.Path]::GetRelativePath($rootFull, $f.FullName).Replace('\', '/')
        if ($rel -eq '.build-identity.json') { continue }
        # 运行期生成物（不进 manifest、不进身份）：crash / Data / WebView2 缓存。
        if ($rel -match '^(crash|Data)(/|$)' -or $rel -match '^App/[^/]+\.WebView2(/|$)') { continue }
        if (-not $IncludeAll -and -not (Test-BuildArtifactPath -RelativePath $rel)) { continue }
        $items.Add([pscustomobject]@{
                path     = $rel
                full     = $f.FullName
                size     = [int64]$f.Length
                mtimeUtc = $f.LastWriteTimeUtc.ToString('o')
            })
    }
    return $items.ToArray()
}

try {
    $target = if ([string]::IsNullOrWhiteSpace($Root)) { Join-Path $repoRoot 'Runtime' } else { $Root }
    if (-not [IO.Path]::IsPathRooted($target)) { $target = Join-Path $repoRoot $target }
    $target = [IO.Path]::GetFullPath($target)
    if (-not (Test-Path -LiteralPath $target)) { throw "目录不存在：$target（可用 -Root 指定；缺省 Runtime 需先 publish）" }

    $findings = [System.Collections.Generic.List[object]]::new()
    $identity = Read-BuildIdentity -Root $target
    $current = @(Get-DirectoryArtifacts -Directory $target -IncludeAll:$AllFiles)

    $identitySummary = $null
    if ($null -eq $identity) {
        if ($AllowUnstamped) {
            $findings.Add((New-Finding -Code 'IDENTITY_MISSING' -Severity 'warn' -Detail '目录无 .build-identity.json（-AllowUnstamped 降级；无法证明同源）'))
        } else {
            $findings.Add((New-Finding -Code 'IDENTITY_MISSING' -Severity 'red' -Detail '目录无 .build-identity.json，无法判定是否同一次构建（重新发布或先跑 New-BuildOutputIdentity.ps1）'))
        }
    } else {
        $fileCount = [int](Get-OptionalProperty $identity 'fileCount')
        $identitySummary = [ordered]@{
            buildId       = [string](Get-OptionalProperty $identity 'buildId')
            producer      = [string](Get-OptionalProperty $identity 'producer')
            builtUtc      = [string](Get-OptionalProperty $identity 'builtUtc')
            committedUtc  = [string](Get-OptionalProperty $identity 'committedUtc')
            fileCount     = $fileCount
            rosterSha256  = [string](Get-OptionalProperty $identity 'rosterSha256')
        }

        # 身份自证：roster 重算
        $recordedFiles = @((Get-OptionalProperty $identity 'files'))
        $rosterExpected = [string](Get-OptionalProperty $identity 'rosterSha256')
        $rosterActual = Get-BuildIdentityRosterSha256 -Files $recordedFiles
        if (-not [string]::IsNullOrWhiteSpace($rosterExpected) -and $rosterExpected -ne $rosterActual) {
            $findings.Add((New-Finding -Code 'ROSTER_TAMPERED' -Severity 'red' -Detail "身份文件 roster 指纹不符（记录 $rosterExpected / 实算 $rosterActual）"))
        }

        # manifest 自证
        $manifestRec = Get-OptionalProperty $identity 'manifest'
        $manifestSha = if ($null -ne $manifestRec) { [string](Get-OptionalProperty $manifestRec 'sha256') } else { '' }
        if (-not [string]::IsNullOrWhiteSpace($manifestSha)) {
            $manifestPath = Join-Path $target 'manifest.json'
            if (-not (Test-Path -LiteralPath $manifestPath)) {
                $findings.Add((New-Finding -Code 'MANIFEST_MISMATCH' -Severity 'red' -Path 'manifest.json' -Detail '身份登记了 manifest，但目录内 manifest.json 缺失'))
            } else {
                $actualManifestSha = Get-BuildFileSha256 -Path $manifestPath
                if ($actualManifestSha -ne $manifestSha) {
                    $findings.Add((New-Finding -Code 'MANIFEST_MISMATCH' -Severity 'red' -Path 'manifest.json' -Detail "manifest 内容已被改写（记录 $manifestSha / 实算 $actualManifestSha）"))
                }
            }
        }

        # 身份 root（整体拷贝部署 → 只告警）
        $recordedRoot = [string](Get-OptionalProperty $identity 'root')
        if (-not [string]::IsNullOrWhiteSpace($recordedRoot) -and
            ([IO.Path]::GetFullPath($recordedRoot).TrimEnd('\') -ine $target.TrimEnd('\'))) {
            $findings.Add((New-Finding -Code 'IDENTITY_FOREIGN' -Severity 'warn' -Detail "身份签发目录与当前目录不同（整体拷贝部署？记录 $recordedRoot）"))
        }

        # committedUtc（发布完成时刻）→ 发布后写入判据
        $committedUtc = [string](Get-OptionalProperty $identity 'committedUtc')
        $committed = [DateTime]::MinValue
        $hasCommitted = $false
        if (-not [string]::IsNullOrWhiteSpace($committedUtc)) {
            try {
                $committed = [DateTime]::Parse($committedUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
                $hasCommitted = $true
            } catch { }
        }

        $recordedByPath = @{}
        foreach ($f in $recordedFiles) { $recordedByPath[([string]$f.path) -replace '\\', '/'] = $f }

        foreach ($f in $current) {
            if (-not $recordedByPath.ContainsKey($f.path)) {
                if (Test-BuildArtifactPath -RelativePath $f.path) {
                    $findings.Add((New-Finding -Code 'ASSEMBLY_UNLISTED' -Severity 'red' -Path $f.path -Detail '该程序集不在构建身份内（发布后又被写入）'))
                }
                continue
            }
            $rec = $recordedByPath[$f.path]
            $expectedSha = [string](Get-OptionalProperty $rec 'sha256')
            if ([string]::IsNullOrWhiteSpace($expectedSha)) {
                $findings.Add((New-Finding -Code 'ASSEMBLY_DRIFT' -Severity 'red' -Path $f.path -Detail '身份未记录内容指纹，无法证明同源'))
            } elseif ($Fast) {
                if ([int64](Get-OptionalProperty $rec 'size') -ne $f.size) {
                    $findings.Add((New-Finding -Code 'ASSEMBLY_DRIFT' -Severity 'red' -Path $f.path -Detail '-Fast：大小与身份不符'))
                }
            } elseif ((Get-BuildFileSha256 -Path $f.full) -ne $expectedSha) {
                $findings.Add((New-Finding -Code 'ASSEMBLY_DRIFT' -Severity 'red' -Path $f.path -Detail ('内容指纹与身份不符（记录 ' + $expectedSha.Substring(0, 12) + '…；写入时刻 ' + $f.mtimeUtc + '）')))
            }

            if ($hasCommitted -and -not $IgnoreTimestamps -and (Test-BuildArtifactPath -RelativePath $f.path)) {
                $t = [DateTime]::Parse($f.mtimeUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
                if ($t -gt $committed.AddMinutes($TimestampSlackMinutes)) {
                    $findings.Add((New-Finding -Code 'POST_BUILD_MUTATION' -Severity 'red' -Path $f.path -Detail "写入时刻 $($f.mtimeUtc) 晚于发布完成时刻 $committedUtc（发布后又被写入）"))
                }
            }
        }

        foreach ($rel in $recordedByPath.Keys) {
            $rec = $recordedByPath[$rel]
            if (-not $AllFiles -and -not (Test-BuildArtifactPath -RelativePath $rel)) { continue }
            $full = Join-Path $target ($rel -replace '/', '\')
            if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
                $findings.Add((New-Finding -Code 'ASSEMBLY_MISSING' -Severity 'red' -Path $rel -Detail '身份登记的程序集已缺失（半套产物）'))
            }
        }

        # 来源同源度（buildId 集合）
        $buildIds = @($recordedFiles | ForEach-Object { [string](Get-OptionalProperty $_ 'buildId') } | Where-Object { $_ } | Sort-Object -Unique)
        $identitySummary['distinctBuildIds'] = $buildIds.Count
        if ($buildIds.Count -gt 1) {
            $severity = if ($StrictSameBuild) { 'red' } else { 'warn' }
            $findings.Add((New-Finding -Code 'PROVENANCE_MIXED' -Severity $severity -Detail ("目录内文件分属 $($buildIds.Count) 个 buildId：" + ($buildIds -join ', ') + '（增量发布字节不变会继承旧 buildId）')))
        }
    }

    # mtime 聚类旁证（无身份时是唯一可用证据；有身份时仍可交叉验证）
    $clusters = @(Get-MtimeClusters -Items @($current | Where-Object { Test-BuildArtifactPath -RelativePath $_.path }) -GapMinutes $ClusterGapMinutes)
    $clusterReport = @()
    if ($clusters.Count -gt 1) {
        $total = ($clusters | ForEach-Object { $_.Count } | Measure-Object -Sum).Sum
        $minShare = [Math]::Max(2, [int]($total * 0.05))
        $significant = @($clusters | Where-Object { $_.Count -ge $minShare })
        foreach ($c in $clusters) {
            $sorted = @($c | Sort-Object -Property timeUtc)
            $clusterReport += [ordered]@{
                count = $c.Count
                firstUtc = $sorted[0].timeUtc.ToString('o')
                lastUtc = $sorted[-1].timeUtc.ToString('o')
                sample = @($sorted | Select-Object -First 3 | ForEach-Object { $_.path })
            }
        }
        if ($significant.Count -gt 1) {
            $severity = if ($FailOnMtimeCluster) { 'red' } else { 'warn' }
            $findings.Add((New-Finding -Code 'MTIME_MULTI_CLUSTER' -Severity $severity -Detail ("程序集写入时刻分成 $($clusters.Count) 簇（间隔 > $ClusterGapMinutes 分钟），疑似不同构建时刻混装")))
        }
    }

    # bake manifest 交叉证据
    if ([string]::IsNullOrWhiteSpace($BakeManifest)) {
        $candidate = Join-Path $target 'csharp-bake.manifest.json'
        if (Test-Path -LiteralPath $candidate) { $BakeManifest = $candidate }
    }
    if (-not [string]::IsNullOrWhiteSpace($BakeManifest) -and (Test-Path -LiteralPath $BakeManifest)) {
        try {
            $doc = Get-Content -LiteralPath $BakeManifest -Raw -Encoding UTF8 | ConvertFrom-Json
            $stale = [int](Get-OptionalProperty $doc 'staleCount')
            $missingBake = [int](Get-OptionalProperty $doc 'missingCount')
            if ($stale -gt 0 -or $missingBake -gt 0) {
                $findings.Add((New-Finding -Code 'BAKE_MANIFEST_STALE' -Severity 'warn' -Detail "csharp-bake.manifest.json：stale=$stale，missing=$missingBake（源比产物新，权威目录不是同一次构建的完整产物）"))
            }
        } catch {
            $findings.Add((New-Finding -Code 'BAKE_MANIFEST_STALE' -Severity 'warn' -Detail "csharp-bake.manifest.json 解析失败：$($_.Exception.Message)"))
        }
    }

    # 同名程序集跨副本一致性（可选）
    foreach ($other in @($CompareWith)) {
        if ([string]::IsNullOrWhiteSpace($other)) { continue }
        $otherFull = if ([IO.Path]::IsPathRooted($other)) { $other } else { Join-Path $repoRoot $other }
        if (-not (Test-Path -LiteralPath $otherFull)) { continue }
        $otherFiles = @{}
        foreach ($f in @(Get-DirectoryArtifacts -Directory $otherFull)) { $otherFiles[$f.path] = $f }
        foreach ($f in $current) {
            if (-not $otherFiles.ContainsKey($f.path)) { continue }
            $otherItem = $otherFiles[$f.path]
            $same = if ($Fast) { $otherItem.size -eq $f.size } else { (Get-BuildFileSha256 -Path $f.full) -eq (Get-BuildFileSha256 -Path $otherItem.full) }
            if (-not $same) {
                $severity = if ($StrictSameBuild) { 'red' } else { 'warn' }
                $findings.Add((New-Finding -Code 'SIBLING_COPY_DIVERGED' -Severity $severity -Path $f.path -Detail "与 $otherFull 的同名程序集内容不同（副本非同一构建时刻）"))
            }
        }
    }

    $redCount = @($findings | Where-Object { $_.severity -eq 'red' }).Count
    $warnCount = @($findings | Where-Object { $_.severity -eq 'warn' }).Count
    $coherent = ($redCount -eq 0)

    if ($Json) {
        [ordered]@{
            root      = $target
            coherent  = $coherent
            redCount  = $redCount
            warnCount = $warnCount
            identity  = $identitySummary
            findings  = @($findings)
            mtimeClusters = @($clusterReport)
        } | ConvertTo-Json -Depth 10
    } else {
        Write-Host ''
        Write-Host ("[BuildCoherence] {0}" -f $target) -ForegroundColor Cyan
        if ($null -ne $identitySummary) {
            Write-Host ("  buildId={0} producer={1} files={2} distinctBuildIds={3}" -f $identitySummary['buildId'], $identitySummary['producer'], $identitySummary['fileCount'], $identitySummary['distinctBuildIds']) -ForegroundColor Gray
        }
        foreach ($c in $clusterReport) {
            Write-Host ("  mtime 簇：{0} 个 [{1} → {2}]" -f $c['count'], $c['firstUtc'], $c['lastUtc']) -ForegroundColor DarkGray
        }
        foreach ($f in $findings) {
            $color = if ($f.severity -eq 'red') { 'Red' } else { 'Yellow' }
            $loc = if ($f.path) { " $($f.path)" } else { '' }
            Write-Host ("  [{0}] {1}{2} — {3}" -f $f.severity.ToUpperInvariant(), $f.code, $loc, $f.detail) -ForegroundColor $color
        }
        if ($coherent) {
            Write-Host ("[OK]   同源：未发现混合部署（黄 {0} 项）" -f $warnCount) -ForegroundColor Green
        } else {
            Write-Host ("[FAIL] 混合部署/产物漂移：红 {0} 项，黄 {1} 项" -f $redCount, $warnCount) -ForegroundColor Red
        }
        Write-Host ''
    }

    if ($coherent) { exit 0 }
    exit 1
} catch {
    Write-Error $_.Exception.Message
    exit 2
}
