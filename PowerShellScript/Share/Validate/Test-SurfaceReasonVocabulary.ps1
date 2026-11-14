#requires -Version 5.1
<#
.SYNOPSIS
    SurfaceReasonCode 判定码词表对拍（发射 ⊆ 词表 ∧ 词表 ⊆ 发射）。

.DESCRIPTION
    唯一词表：Frame\CsharpPrj\Share\Frameworks\SurfacePaint.Contracts\SurfaceReason.cs
    镜像声明：Environment\CentralTest\Tools\Gate\Registry\surface.degrade-reasons.registry.json
    发射面：玻璃判定链的 7 个文件（见 $EmitterFiles）

    判据（结构事实，禁叙述）：
      C1 词表 ↔ 镜像声明：C# 的 Of() 非空码集合 == registry.json requiredKeys（逐键相等）
      C2 禁前缀自拼：发射面内不得出现「已登记参数化前缀 + ':'」的字面量（必须走 SurfaceReasonCode.*）
         例外：Plate.Surface（net10.0 零依赖，引不到 net10.0-windows 的 Contracts），只做 C3 词法校验
      C3 发射 ⊆ 词表：发射面内 Reason=/reason=/state= 的码字面量，其前缀必须已登记
      C4 词表 ⊆ 发射：每条登记码至少有一个发射点（格式化器调用 / SurfaceReason.<Member> / 引号字面量）；
         零发射 = 冗余（UNUSED-1），判红（不再有白名单）
      C5 已合并拼写不得复发：contract-carrier-unmet / contract-carrier-emulated / "pagefield=" / "tier-clamped:" 直接拼接
      C6 ModuleRule 隔离面的同码镜像：零 ProjectReference 的工程（引不到 Contracts）只能与词表同拼写，
         其字面量必须等于词表码（词法校验，不建立类型依赖）

    退出码：0 = 全绿；1 = 有违规；脚本自身异常 = 非 0（不得当作通过）。

    维护契约（谁在什么时候跑）：
      · 谁：任何改动词表文件、镜像声明、或 7 个发射面文件的提交者（自检）+ 复核者（合入前复跑）。
      · 何时：改动前后各一次；以及在 invoke-verify 前作为必跑项。
      · 失败：退出码非 0 / 无输出 / 抛异常 = 不通过（不得以「没打印 FAIL」当作通过）。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$AllowDebt
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
}

$vocabulary = Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint.Contracts\SurfaceReason.cs'
$registryJson = Join-Path $Root 'Environment\CentralTest\Tools\Gate\Registry\surface.degrade-reasons.registry.json'
$emitterFiles = @(
    'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\Hosting\SurfaceFrameComposer.cs'
    'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\Cpu\CpuSurfaceBackend.cs'
    'Frame\CsharpPrj\Share\Frameworks\SurfacePaint.Contracts\SurfaceBackdropCapture.cs'
    'Frame\CsharpPrj\Operation\FrontEndDriven\Hosting\WinForms\Paint\Carrier\Skin\SkinDecorator.Judge.cs'
    'Frame\CsharpPrj\Operation\FrontEndDriven\Hosting\WinForms\Paint\Carrier\Present\SurfaceWindowBackdropSource.cs'
    'Frame\CsharpPrj\Plate\Surface\SurfaceGlassSpec.cs'
    'Frame\CsharpPrj\Share\Frameworks\Conversation\Rendering\Surface\Model\SurfaceCapabilityContract.cs'
)
$plateExempt = 'Frame\CsharpPrj\Plate\Surface\SurfaceGlassSpec.cs'
$scanRoots = @(
    (Join-Path $Root 'Frame\CsharpPrj')
    (Join-Path $Root 'Projects')
)

foreach ($path in @($vocabulary, $registryJson) + ($emitterFiles | ForEach-Object { Join-Path $Root $_ })) {
    if (-not (Test-Path -LiteralPath $path)) { throw "判据标的缺失：$path（判据不可判）" }
}

$violations = New-Object System.Collections.Generic.List[string]
$debt = New-Object System.Collections.Generic.List[string]

# C4 的改前既有冗余白名单：本批已清零（10 条零发射码已从词表删除）。
# 只许减不许增：新增零发射码永远直接判红，不得加回本表。
$debtUnused = @()
$debtSeen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
$vocabularyText = [IO.File]::ReadAllText($vocabulary)

# ---- C1 词表 ↔ 镜像声明 ----
$memberCode = @{}
foreach ($match in [regex]::Matches($vocabularyText, 'SurfaceReason\.(\w+)\s*=>\s*"([^"]*)"')) {
    $code = $match.Groups[2].Value
    if ($code.Length -gt 0) { $memberCode[$match.Groups[1].Value] = $code }
}
$codes = @($memberCode.Values | Sort-Object -Unique)
$declared = @((Get-Content -Raw -LiteralPath $registryJson | ConvertFrom-Json).carriers[0].requiredKeys | Sort-Object -Unique)

$onlyCode = @($codes | Where-Object { $declared -notcontains $_ })
$onlyDeclared = @($declared | Where-Object { $codes -notcontains $_ })
if ($onlyCode.Count -gt 0) { $violations.Add("[C1] 词表有、镜像声明无（新增枚举值未同步 registry.json）：$($onlyCode -join ', ')") }
if ($onlyDeclared.Count -gt 0) { $violations.Add("[C1] 镜像声明有、词表无（声明已过期）：$($onlyDeclared -join ', ')") }

# ---- 参数化前缀 ----
$paramBlock = [regex]::Match(
    $vocabularyText,
    'private static readonly SurfaceReason\[\] Parameterized\s*=\s*\{(?<body>[\s\S]*?)\};').Groups['body'].Value
$paramMembers = @([regex]::Matches($paramBlock, 'SurfaceReason\.(\w+)') | ForEach-Object { $_.Groups[1].Value })
$paramPrefixes = @($paramMembers | ForEach-Object { $memberCode[$_] } | Sort-Object -Unique)

# ---- 发射面读取 ----
$emitterText = @{}
foreach ($relative in $emitterFiles) {
    $emitterText[$relative] = [IO.File]::ReadAllText((Join-Path $Root $relative))
}
$allEmitterText = ($emitterText.Values -join "`n")

# ---- C2 禁前缀自拼（Plate 例外：TFM 边界，见文件头） ----
foreach ($relative in $emitterText.Keys) {
    if ($relative -eq $plateExempt) { continue }
    $text = $emitterText[$relative]
    foreach ($prefix in $paramPrefixes) {
        $pattern = '"\s*' + [regex]::Escape($prefix) + '\s*:'
        if ([regex]::IsMatch($text, $pattern)) {
            $violations.Add("[C2] $relative 出现参数化前缀自拼：`"${prefix}:`"（改走 SurfaceReasonCode.*）")
        }
    }
}

# ---- C3 发射 ⊆ 词表（Reason=/reason=/state= 的码字面量）----
$codeLiteral = [regex]'(?m)^\s*(?:Reason|reason|state)\s*=\s*(?:[^;"\r\n]*?\?\s*)?"(?<code>[a-z][a-z0-9]*(?:-[a-z0-9]+)+(?::[^"]*)?)"'
foreach ($relative in $emitterText.Keys) {
    foreach ($match in [regex]::Matches($emitterText[$relative], $codeLiteral)) {
        $code = $match.Groups['code'].Value
        $head = ($code -split ':', 2)[0]
        if ($codes -notcontains $head) {
            $violations.Add("[C3] $relative 发射未登记码：'$code'（前缀 '$head' 不在词表）")
        }
    }
}

# ---- C4 词表 ⊆ 发射 ----
$skip = '\\(obj|bin|node_modules|\.git|dist|build|out|target|packages|crash)\\'
$scanFiles = @(Get-ChildItem -LiteralPath $scanRoots -Recurse -File -Filter '*.cs' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch $skip -and $_.FullName -ne $vocabulary })

$usedCode = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
$usedMember = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
$codeAlternation = ($codes | ForEach-Object { [regex]::Escape($_) }) -join '|'
$literalRegex = [regex]::new('["''](?<code>' + $codeAlternation + ')(?=["'':])')
$memberRegex = [regex]::new('SurfaceReason\.(?<member>\w+)')
foreach ($file in $scanFiles) {
    $fileText = [IO.File]::ReadAllText($file.FullName)
    foreach ($match in $memberRegex.Matches($fileText)) { [void]$usedMember.Add($match.Groups['member'].Value) }
    foreach ($match in $literalRegex.Matches($fileText)) { [void]$usedCode.Add($match.Groups['code'].Value) }
}

$formatterOf = @{
    SlotNotGlass                = 'SlotNotGlass'
    GlassEmulated               = 'GlassEmulated'
    CarrierUnmet                = 'CarrierUnmet'
    OpticsDegraded              = 'OpticsDegraded'
    TierClamped                 = 'TierClamped'
    TierUnavailable             = 'TierUnavailable'
    GlassLookUndeclared         = 'GlassLookUndeclared'
    BackdropStructuralException = 'BackdropStructuralException'
    Declaration                 = 'Declaration'
    SlotUnclaimed               = 'SlotUnclaimed'
    MaterialMissing             = 'MaterialMissing'
    FrameEdge                   = 'FrameEdge'
    CpuRenderFailed             = 'CpuRenderFailed'
}
foreach ($pair in $memberCode.GetEnumerator()) {
    $member = $pair.Key
    $code = $pair.Value
    $used = $false
    if ($formatterOf.ContainsKey($member)) {
        $used = $allEmitterText.Contains('SurfaceReasonCode.' + $formatterOf[$member] + '(')
    }
    if (-not $used) {
        $used = $usedMember.Contains($member)
    }
    if (-not $used) {
        $used = $usedCode.Contains($code)
    }
    if (-not $used) {
        if ($AllowDebt -and $debtUnused -contains $code) {
            [void]$debtSeen.Add($code)
            $debt.Add("[C4-DEBT] 改前既有冗余（登记零发射）：$member => '$code'")
        }
        else {
            $violations.Add("[C4] 词表登记但零发射（冗余）：$member => '$code'")
        }
    }
}
if ($AllowDebt) {
    foreach ($code in $debtUnused) {
        if (-not $debtSeen.Contains($code)) {
            $debt.Add("[C4-DEBT] 债务已消：'$code' 已有发射，请从 `$debtUnused 删除该条")
        }
    }
}

# ---- C5 已合并拼写不得复发 ----
if ([regex]::IsMatch($allEmitterText, '"contract-carrier-unmet"')) {
    $violations.Add('[C5] contract-carrier-unmet 复发（已合并为 carrier-unmet:<capability>）')
}
if ([regex]::IsMatch($allEmitterText, '"contract-carrier-emulated"')) {
    $violations.Add('[C5] contract-carrier-emulated 复发（已合并为 carrier-unmet:<capability>，观察点由 Violations/Degradations 区分）')
}
if ([regex]::IsMatch($allEmitterText, '"pagefield\s*=')) {
    $violations.Add('[C5] "pagefield=" 直接拼接复发（改走 SurfaceReasonCode.PageFieldKey/PageFieldText）')
}
foreach ($relative in $emitterText.Keys) {
    if ($relative -eq $plateExempt) { continue }
    if ([regex]::IsMatch($emitterText[$relative], '"tier-clamped\s*:')) {
        $violations.Add("[C5] $relative 出现 `"tier-clamped:`" 直接拼接（改走 SurfaceReasonCode.TierClamped）")
    }
}

# ---- C6 ModuleRule 隔离面的同码镜像（词法校验，不建立类型依赖） ----
# CapabilityResolution 的 ModuleRule = 零 ProjectReference（引不到 net10.0-windows 的 Contracts），
# 该工程里的同码字面量只能靠拼写一致；两处一旦漂移，这里判红（与 Plate 的 C3 例外同一处置口径）。
$isolatedMirrors = @(
    @{
        File   = 'Frame\CsharpPrj\Modules\Frameworks\CapabilityResolution\SurfaceTransparencyPolicy.cs'
        Const  = 'ReasonFaceUnsupported'
        Member = 'FaceUnsupported'
    }
)
foreach ($mirror in $isolatedMirrors) {
    $path = Join-Path $Root $mirror.File
    if (-not (Test-Path -LiteralPath $path)) { throw "判据标的缺失：$path（判据不可判）" }
    $mirrorText = [IO.File]::ReadAllText($path)
    $found = [regex]::Match(
        $mirrorText, 'const\s+string\s+' + [regex]::Escape($mirror.Const) + '\s*=\s*"(?<code>[^"]*)"')
    if (-not $found.Success) {
        $violations.Add("[C6] $($mirror.File) 找不到 $($mirror.Const) 的字面量定义（判据不可判）")
        continue
    }
    $expected = $memberCode[$mirror.Member]
    $actual = $found.Groups['code'].Value
    if ($actual -ne $expected) {
        $violations.Add("[C6] $($mirror.File) $($mirror.Const)='$actual' ≠ 词表 $($mirror.Member)='$expected'（同码两处漂移）")
    }
}

# ---- 输出 ----
Write-Host ("词表码 {0} 条｜参数化前缀 {1} 条｜镜像声明 {2} 条｜发射面 {3} 个文件" -f
    $codes.Count, $paramPrefixes.Count, $declared.Count, $emitterFiles.Count) -ForegroundColor Gray
foreach ($item in $debt) { Write-Host $item -ForegroundColor Yellow }
if ($violations.Count -eq 0) {
    Write-Host '[OK] 判定码词表对拍通过（发射 ⊆ 词表 ∧ 词表 ⊆ 发射）' -ForegroundColor Green
    exit 0
}

foreach ($violation in $violations) { Write-Host $violation -ForegroundColor Red }
Write-Host ("[FAIL] 违规 {0} 条" -f $violations.Count) -ForegroundColor Red
exit 1
