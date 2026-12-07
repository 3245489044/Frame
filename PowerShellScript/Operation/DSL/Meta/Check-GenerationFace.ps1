#requires -Version 5.1
<#
.SYNOPSIS
    世代面断言（GenerationFace）—— 通用门：装载面 == 构建产物 == 宿主自述。

.DESCRIPTION
    B5「通用门提取」：把「跑的面 == 刚构建的面」从领域门（EffectiveFace）中提出，改为**图声明驱动**：
    装载面根 / 自述文件位 / 产物根全部来自 `Projects\BuildFramework\Graph\build-graph.psd1`，
    本件不含任何产品/仓/领域路径字面（领域不变量另见 Agent 侧声明目录门）。

    判据（结构事实 · 内容指纹 SHA256；非 mtime / 非执行者叙述）：
      [G1] 判据可判：图声明可解析 ∧ 装载面已登记 ∧ 代表件数 ≥ 基线下限。
      [G2] 装载面代表件在位。
      [G3] 装载面代表件指纹 == 构建产物指纹；**装载面根 == 产物根（就地态）⇒ NotApplicable，不计绿**。
      [G4] 正/负对照（防判据空转）：同内容必命中、异内容必不命中。
      [G7] 宿主自述：attestation.loaded 每项 == 产物指纹 ∧ buildId == 回执 buildId；
           文件缺失 ⇒ Unavailable（红，不是 ⊥ 静默）。基线 AttestationRequired=false 时显式报告 pending。
      [G9] 越界项（自述含而产物无）逐条列出，不计违规（可见化）。
      [G10] 代身份一致：attestation.generationId == generation.json.generationId（构建收尾单写）。
      [G11] 装载面 ⊆ 代清单：同名程序集 sha 不同即越代；未登记名字只可见化（OutOfScope）。
            G10/G11 档位 = 基线 GenerationIdentityRequired（shadow 只可见化 / enforce 判红）。

    模式：默认报告；-Check 违规 ⇒ 退出码 1。只读仓库；零侧写。
    基线 = Baselines\Build\GenerationFace.psd1。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [string]$Configuration = 'Debug',
    [string]$Face = '',
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

$repo = $Root
if ([string]::IsNullOrWhiteSpace($repo)) {
    $probe = $PSScriptRoot
    while ($probe -and -not ((Test-Path -LiteralPath (Join-Path $probe 'Frame')) -and (Test-Path -LiteralPath (Join-Path $probe 'Projects')))) {
        $probe = Split-Path -Parent $probe
    }
    if (-not $probe) { throw '仓库根定位失败（未命中同时含 Frame\ 与 Projects\ 的目录）' }
    $repo = $probe
}
$repo = ([IO.Path]::GetFullPath($repo)).TrimEnd('\')

Import-Module (Join-Path $repo 'Frame\PowerShellScript\Baselines\GateBaseline.psm1') -Force
Import-Module (Join-Path $repo 'Projects\BuildFramework\BuildFact\ContentIndex.psm1') -DisableNameChecking
$baseline = Import-GateBaseline -Name GenerationFace

$violations = [System.Collections.Generic.List[string]]::new()
$report = [System.Collections.Generic.List[object]]::new()

function Get-FaceFingerprint([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    try { return (Get-ContentHash -Path $Path -Algorithm SHA256) }
    catch { return $null }
}

# 对齐判据本体：抽为函数供正/负对照复用（防判据分裂）。
function Test-FaceAligned([string]$A, [string]$B) {
    return [bool]($A -and $B -and ($A -eq $B))
}

$faceId = if (-not [string]::IsNullOrWhiteSpace($Face)) { $Face } else { [string]$baseline.FaceId.Value }
$minReps = [int]$baseline.MinReps.Value
$attestationRequired = [bool]$baseline.AttestationRequired.Value
# D1：代清单（构建收尾单写）在场才可判「这一代是谁」；档位由基线四分事实控制（禁新参数＝禁双源）。
$generationRequired = $false
if ($baseline.ContainsKey('GenerationIdentityRequired')) { $generationRequired = [bool]$baseline.GenerationIdentityRequired.Value }
$generationRelative = ''
if ($baseline.ContainsKey('GenerationRelative')) { $generationRelative = [string]$baseline.GenerationRelative.Value }

$graphPath = Join-Path $repo 'Projects\BuildFramework\Graph\build-graph.psd1'
$graph = $null
if (-not (Test-Path -LiteralPath $graphPath -PathType Leaf)) {
    $violations.Add('G1 判据不可得：缺 build-graph.psd1（图声明是装载面/产物根的唯一来源）')
}
else {
    try { $graph = Import-PowerShellDataFile -LiteralPath $graphPath }
    catch { $violations.Add(('G1 图声明不可解析：{0}' -f $_.Exception.Message)) }
}

$faceRoot = ''
$artifactRoot = ''
$producerRoots = @()
$attestationRelative = ''
if ($null -ne $graph) {
    if ($null -eq $graph.faces -or -not $graph.faces.ContainsKey($faceId)) {
        $violations.Add(("G1 装载面 '{0}' 未在图声明 faces 中登记（判据无标的）" -f $faceId))
    }
    else {
        $faceRoot = ([string]$graph.faces[$faceId].faceRoot).Replace('$(Configuration)', $Configuration)
        $attestationRelative = [string]$graph.faces[$faceId].attestation
    }
    # 产物根 = 装载面自身根（faces.faceRoot 已声明）；不再依赖手写来源域块。
    $artifactRoot = $faceRoot
    if ([string]::IsNullOrWhiteSpace($artifactRoot)) {
        $violations.Add(("G1 消费域 '{0}' 未声明产物根（无法判定同源）" -f $faceId))
    }
    if (-not [string]::IsNullOrWhiteSpace($faceRoot)) { $faceRoot = [IO.Path]::GetFullPath((Join-Path $repo $faceRoot)) }
    if (-not [string]::IsNullOrWhiteSpace($artifactRoot)) { $artifactRoot = [IO.Path]::GetFullPath((Join-Path $repo $artifactRoot)) }
    # 上游（权威）产物根：派生域表（Graph\ProvenanceScopes.psm1 写者）中「本装载面所属域的 Upstream」。
    $scopeProps = Join-Path $repo 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'
    if ((Test-Path -LiteralPath $scopeProps -PathType Leaf) -and -not [string]::IsNullOrWhiteSpace($artifactRoot)) {
        try {
            [xml]$scopeDoc = Get-Content -LiteralPath $scopeProps -Raw -Encoding UTF8
            $producerTable = @{}
            foreach ($node in @($scopeDoc.Project.ItemGroup.ProvenanceScope)) {
                if ($null -eq $node) { continue }
                if ([string]$node.Role -eq 'Producer') {
                    $rootRel = ([string]$node.OutputRoot).Replace('$(Configuration)', $Configuration)
                    if (-not [string]::IsNullOrWhiteSpace($rootRel)) { $producerTable[[string]$node.Include] = $rootRel }
                    continue
                }
                $productRel = ([string]$node.ProductRoot).Replace('$(Configuration)', $Configuration)
                if ([string]::IsNullOrWhiteSpace($productRel)) { continue }
                $productAbs = [IO.Path]::GetFullPath((Join-Path $repo $productRel)).TrimEnd('\')
                if (-not [string]::Equals($productAbs, $artifactRoot.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { continue }
                $tokens = @(([string]$node.Upstream) -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
                foreach ($tok in $tokens) {
                    if (-not $producerTable.ContainsKey([string]$tok)) { continue }
                    $rootRel = [string]$producerTable[[string]$tok]
                    if ([string]::IsNullOrWhiteSpace($rootRel)) { continue }
                    $producerRoots += [IO.Path]::GetFullPath((Join-Path $repo $rootRel))
                }
            }
        }
        catch { $violations.Add(("G1 派生域表不可解析：{0}" -f $_.Exception.Message)) }
    }
}

# G1 代表件集合（基线名单 ∪ 产物清单 glob）
$representatives = [System.Collections.Generic.List[string]]::new()
foreach ($m in @($baseline.Members.Value)) { if (-not [string]::IsNullOrWhiteSpace([string]$m)) { $representatives.Add([string]$m) } }
if (-not [string]::IsNullOrWhiteSpace($artifactRoot) -and (Test-Path -LiteralPath $artifactRoot -PathType Container)) {
    foreach ($g in @($baseline.MemberGlobs.Value)) {
        foreach ($hit in @(Get-ChildItem -LiteralPath $artifactRoot -Filter $g -File -ErrorAction SilentlyContinue)) {
            if (-not $representatives.Contains($hit.Name)) { $representatives.Add($hit.Name) }
        }
    }
}
if ($representatives.Count -lt $minReps) {
    $violations.Add(('G1 代表件数 {0} < 基线下限 {1}（判据无标的 ⇒ 假绿）' -f $representatives.Count, $minReps))
}


# G2 在位 ∧ G3 同源（就地态 ⇒ NotApplicable）
$sameRoot = (-not [string]::IsNullOrWhiteSpace($faceRoot) -and -not [string]::IsNullOrWhiteSpace($artifactRoot) -and
    [string]::Equals($faceRoot, $artifactRoot, [StringComparison]::OrdinalIgnoreCase))
foreach ($name in @($representatives)) {
    # 代表件按「装载面根 → 上游产物根 → 本域产物根」定位（共享核心件不在插件产物根内）。
    $facePath = ''
    foreach ($r in @(@($faceRoot) + @($producerRoots) + @($artifactRoot))) {
        if ([string]::IsNullOrWhiteSpace($r)) { continue }
        $candidate = Join-Path $r $name
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $facePath = $candidate; break }
    }
    $artifactPath = ''
    foreach ($r in @(@($artifactRoot) + @($producerRoots))) {
        if ([string]::IsNullOrWhiteSpace($r)) { continue }
        $candidate = Join-Path $r $name
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $artifactPath = $candidate; break }
    }
    $sameFile = ($facePath -and $artifactPath -and [string]::Equals($facePath, $artifactPath, [StringComparison]::OrdinalIgnoreCase))
    $faceFp = Get-FaceFingerprint $facePath
    $artifactFp = Get-FaceFingerprint $artifactPath
    if (-not $faceFp) { $violations.Add(("G2 装载面缺代表件：{0}" -f $name)); $report.Add([pscustomobject]@{ Name = $name; Ok = $false; State = 'Missing' }); continue }
    if (-not $artifactFp) { $violations.Add(("G2 产物面缺代表件：{0}（未构建或产物根不符）" -f $name)); $report.Add([pscustomobject]@{ Name = $name; Ok = $false; State = 'NoArtifact' }); continue }
    if ($sameRoot -or $sameFile) {
        # 就地态：装载面与产物是同一批文件 ⇒ 同源判据无区分力，记 NotApplicable（不计绿）。
        $report.Add([pscustomobject]@{ Name = $name; Ok = $null; State = 'NotApplicable' })
        continue
    }
    $aligned = Test-FaceAligned $faceFp $artifactFp
    if (-not $aligned) { $violations.Add(("G3 跨代：{0} 装载面 {1} ≠ 产物 {2}" -f $name, $faceFp.Substring(0, 12), $artifactFp.Substring(0, 12))) }
    $report.Add([pscustomobject]@{ Name = $name; Ok = $aligned; State = $(if ($aligned) { 'Aligned' } else { 'CrossGeneration' }) })
}

# G4 正/负对照（同一判据函数；防空转）
$g4ok = (Test-FaceAligned 'abc' 'abc') -and (-not (Test-FaceAligned 'abc' 'abd'))
if (-not $g4ok) { $violations.Add('G4 对齐判据空转（同内容未命中或异内容命中）') }

# G7 宿主自述 ∧ G9 越界可见化
$attestationState = 'pending'
if (-not [string]::IsNullOrWhiteSpace($attestationRelative)) {
    $attestationPath = Join-Path $repo $attestationRelative
    $doc = $null
    if (Test-Path -LiteralPath $attestationPath -PathType Leaf) {
        try { $doc = Get-Content -LiteralPath $attestationPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $doc = $null }
        if ($null -eq $doc -or (@('attestation-v1', 'attestation-v2') -notcontains [string]$doc.schema)) {
            $attestationState = 'unparsable'
            if ($attestationRequired) { $violations.Add(('G7 attestation 不可解析（Unavailable）：{0}' -f $attestationRelative)) }
        }
        else { $attestationState = 'ok' }
    }
    elseif ($attestationRequired) {
        $attestationState = 'missing'
        $violations.Add(('G7 attestation 缺失（Unavailable，不是 ⊥）：{0}' -f $attestationRelative))
    }

    if ($attestationState -eq 'ok') {
        $loaded = $doc.loaded
        $loadedNames = @()
        if ($null -ne $loaded) { $loadedNames = @($loaded.PSObject.Properties | ForEach-Object { [string]$_.Name }) }
        if ($loadedNames.Count -eq 0) { $violations.Add('G7 attestation.loaded 为空（自述无标的）') }
        foreach ($n in $loadedNames) {
            $declared = [string]$loaded.$n
            $actual = Get-FaceFingerprint (Join-Path $artifactRoot $n)
            if (-not $actual) { $report.Add([pscustomobject]@{ Name = $n; Ok = $null; State = 'OutOfScope' }); continue }
            if (-not (Test-FaceAligned $declared $actual)) {
                $short = [string]$declared
                if ($short.Length -gt 12) { $short = $short.Substring(0, 12) }
                $violations.Add(("G7 自述与产物不符：{0} loaded={1} artifacts={2}" -f $n, $short, $actual.Substring(0, 12)))
            }
        }
        $receiptPath = Join-Path $repo ([string]$baseline.ReceiptRelative.Value)
        if (-not (Test-Path -LiteralPath $receiptPath -PathType Leaf)) {
            $violations.Add('G7 构建回执缺失（buildId 无可对账面）')
        }
        else {
            $receipt = $null
            try { $receipt = Get-Content -LiteralPath $receiptPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $receipt = $null }
            if ($null -eq $receipt -or [string]::IsNullOrWhiteSpace([string]$receipt.buildId)) {
                $violations.Add('G7 构建回执不可解析或缺 buildId')
            }
            elseif ([string]$doc.buildId -ne [string]$receipt.buildId) {
                $violations.Add(('G7 buildId 不符：attestation={0} receipt={1}' -f $doc.buildId, $receipt.buildId))
            }
        }

        # ---- G10/G11 代清单对账（D1）：这一代是谁 + 装载面 ⊆ 代清单 ----
        # 判据载体 = generation.json（构建收尾单写）∪ attestation 自述；缺失一律可见化，
        # 档位 = 基线 GenerationIdentityRequired（shadow=false / enforce=true），禁脚本内隐式开关。
        $generationState = 'pending'
        $recordedGenerationId = ''
        if ([string]::IsNullOrWhiteSpace($generationRelative)) {
            $generationState = 'undeclared'
            $violations.Add('G10 基线未声明代清单位（GenerationRelative）⇒ 代身份不可判')
        }
        else {
            $generationPath = Join-Path $repo $generationRelative
            $generationDoc = $null
            if (Test-Path -LiteralPath $generationPath -PathType Leaf) {
                try { $generationDoc = Get-Content -LiteralPath $generationPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $generationDoc = $null }
            }
            if ($null -eq $generationDoc) {
                $generationState = 'missing'
                if ($generationRequired) { $violations.Add(('G10 代清单缺失（Unavailable）：{0}' -f $generationRelative)) }
            }
            else {
                $declaredGenerationId = [string]$generationDoc.generationId
                $degraded = $false
                if ($null -ne $generationDoc.PSObject.Properties['degraded']) { $degraded = [bool]$generationDoc.degraded }
                $collisionCount = 0
                if ($null -ne $generationDoc.PSObject.Properties['collisions']) { $collisionCount = @($generationDoc.collisions).Count }
                $recordedGenerationId = ''
                if ($null -ne $doc.PSObject.Properties['generationId']) { $recordedGenerationId = [string]$doc.generationId }
                $recorded = $false
                if ($null -ne $doc.PSObject.Properties['generationRecorded']) { $recorded = [bool]$doc.generationRecorded }

                if (-not $recorded -or [string]::IsNullOrWhiteSpace($recordedGenerationId)) {
                    $generationState = 'unrecorded'
                    if ($generationRequired) { $violations.Add('G10 自述未记录代身份（attestation 缺 generationId/generationRecorded）') }
                }
                elseif ([string]::IsNullOrWhiteSpace($declaredGenerationId)) {
                    $generationState = 'undeclared'
                    if ($generationRequired) { $violations.Add('G10 代清单缺 generationId（代身份不可判）') }
                }
                elseif ($recordedGenerationId -ne $declaredGenerationId) {
                    $generationState = 'mismatch'
                    if ($generationRequired) {
                        $violations.Add(('G10 代不一致：attestation={0} generation={1}' -f `
                                $recordedGenerationId.Substring(0, [Math]::Min(12, $recordedGenerationId.Length)), `
                                $declaredGenerationId.Substring(0, [Math]::Min(12, $declaredGenerationId.Length))))
                    }
                }
                else { $generationState = 'aligned' }

                if ($generationState -eq 'aligned') {
                    # G11：装载面 ⊆ 代清单（同名不同 sha 即越代）；未登记名字只可见化（OutOfScope），不冒充违规。
                    $expected = @{}
                    foreach ($a in @($generationDoc.assemblies)) {
                        if ($null -eq $a) { continue }
                        $n = [string]$a.name; $s = [string]$a.sha256
                        if (-not [string]::IsNullOrWhiteSpace($n) -and -not [string]::IsNullOrWhiteSpace($s)) { $expected[$n] = $s }
                    }
                    $mismatchNames = @()
                    if ($null -ne $doc.PSObject.Properties['mismatches'] -and @($doc.mismatches).Count -gt 0) {
                        $mismatchNames = @($doc.mismatches | ForEach-Object { [string]$_.name })
                    }
                    else {
                        $mismatchNames = @($expected.Keys | Where-Object {
                                $null -ne $doc.loaded.PSObject.Properties[$_] -and
                                [string]$doc.loaded.$_ -ne [string]$expected[$_]
                            })
                    }
                    $unrecordedCount = 0
                    if ($null -ne $doc.PSObject.Properties['unrecorded']) { $unrecordedCount = @($doc.unrecorded).Count }
                    Write-Host (("  [代身份] generationId={0} state={1} assemblies={2} mismatches={3} unrecorded={4} collisions={5} degraded={6}") -f `
                            $(if ($declaredGenerationId) { $declaredGenerationId.Substring(0, [Math]::Min(12, $declaredGenerationId.Length)) } else { '-' }), `
                            $generationState, $expected.Count, @($mismatchNames).Count, $unrecordedCount, $collisionCount, $degraded.ToString().ToLowerInvariant()) -ForegroundColor Gray
                    if ($degraded) {
                        Write-Host '  [可见化] generation.json degraded=true：存在缺代/记录缺失/复制件漂移（逐条见 reasons/collisions）。' -ForegroundColor Yellow
                    }
                    foreach ($n in @($mismatchNames | Select-Object -First 20)) {
                        if ($generationRequired) { $violations.Add(('G11 装载面越代：{0}（自述 ≠ 代清单）' -f $n)) }
                        else { Write-Host (('  [可见化] G11 shadow：{0} 自述 ≠ 代清单' -f $n)) -ForegroundColor DarkYellow }
                    }
                }
                else {
                    Write-Host (('  [代身份] state={0}（generation={1} attestation={2}）' -f $generationState, $generationRelative, $recordedGenerationId)) -ForegroundColor DarkYellow
                }
            }
        }
    }
}
else {
    $violations.Add(('G1 装载面 {0} 未声明 attestation 位（自述无从对账）' -f $faceId))
}

# 代清单可见化（自述缺失时也要能回答「这一代是谁」是否可判；本行不产生违规）。
$generationFaceState = 'undeclared'
$generationFaceSummary = ''
if (-not [string]::IsNullOrWhiteSpace($generationRelative)) {
    $generationFacePath = Join-Path $repo $generationRelative
    $generationFaceState = 'missing'
    if (Test-Path -LiteralPath $generationFacePath -PathType Leaf) {
        try {
            $generationFaceDoc = Get-Content -LiteralPath $generationFacePath -Raw -Encoding UTF8 | ConvertFrom-Json
            $generationFaceState = if ([bool]$generationFaceDoc.degraded) { 'degraded' } else { 'ok' }
            $generationFaceSummary = (' id={0} roots={1} assemblies={2} collisions={3}' -f
                ([string]$generationFaceDoc.generationId), @($generationFaceDoc.roots).Count,
                @($generationFaceDoc.assemblies).Count, @($generationFaceDoc.collisions).Count)
        }
        catch { $generationFaceState = 'unparsable' }
    }
}
Write-Host (("  代清单: {0}{1}（required={2}）") -f $generationFaceState, $generationFaceSummary, $generationRequired.ToString().ToLowerInvariant())

foreach ($r in $report) {
    $mark = if ($null -eq $r.Ok) { 'UND' } elseif ($r.Ok) { 'OK ' } else { 'BAD' }
    Write-Host ("  [{0}] {1} ({2})" -f $mark, $r.Name, $r.State)
}
# 零样本可见化（P1-3）：判据无适用样本时不得冒充「已生效」（vacuous 记真实，不判红——升级 exit 须产品裁决）。
$applicableCount = @($report | Where-Object { $null -ne $_.Ok }).Count
$notApplicableCount = @($report | Where-Object { $null -eq $_.Ok }).Count
# 三态显式化（D7）：适用件=0 ⇒ NotApplicable（判据无标的），禁与「通过」混写。
$applicableState = if ($applicableCount -eq 0) { 'NotApplicable' } else { 'Applicable' }
# vacuous 是 applicable-state 的兼容别名（DUP-3）：同一事实只算一次，语义出口以 applicable-state 为准。
$vacuous = ($applicableState -eq 'NotApplicable')
Write-Host ("  applicable-state: {0}（适用件={1}/{2}）" -f $applicableState, $applicableCount, $report.Count)
Write-Host ("  装载面: {0} | 产物面: {1} | 就地态={2}" -f $faceRoot, $artifactRoot, $sameRoot)
Write-Host ("  attestation: {0} | 代表件: {1} | 适用件: {2} | 不适用: {3} | vacuous: {4}（dep：以 applicable-state 为准） | 违规命中: {5}" -f $attestationState, $report.Count, $applicableCount, $notApplicableCount, $vacuous.ToString().ToLowerInvariant(), $violations.Count)
if ($vacuous) {
    Write-Host '  [可见化] vacuous=true：生效面判据本次无适用样本（就地态/未声明），不得据此宣称「已生效」。' -ForegroundColor Yellow
}
if ($violations.Count -gt 0) {
    Write-Host '--- 违规清单 ---'
    $violations | ForEach-Object { Write-Host ("  [违规] {0}" -f $_) }
}

if ($Check -and $violations.Count -gt 0) {
    Write-Host '校验失败：世代面不成立（装载/产物/自述三代不一致）—— 任务未完成（禁报「已修复」）。'
    exit 1
}
exit 0
