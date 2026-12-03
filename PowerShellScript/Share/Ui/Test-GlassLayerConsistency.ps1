#requires -Version 5.1
<#
.SYNOPSIS
    玻璃三层一致性（意图 / 容量 / 兑现）—— GL1..GL5。

.DESCRIPTION
    三层各自已有单源，但彼此没有对拍：
      · 意图 = Config\ui\appearance.ushar 的 surface_setting_glass_intent（none|surfaces|all）
               ⊕ 档级 values.glass 覆盖 ⊕ glass_exceptions 例外表；
      · 容量 = SurfaceCapabilityContract.ProjectCapacities 的声明投影
               （跨档 decor 并 ∧ 结构上限 ∧ 例外槽去 backdrop）；
      · 兑现 = SurfaceGlassLookTable.FromCaps 的 DeliveryCell（declared: / assumed:<file:line>）
               ⊕ SurfaceGlassSpec 在同一 Clamp 点产出的 DeliveryViews。

    本件把三层锁在一起，判五类漂移：
      GL1 意图 ↔ 容量：意图为玻璃但容量不含 backdrop = 意图落空；
                       容量含 backdrop 但意图明确排除 = 容量多余。
                       合法情形用**可枚举白名单**表达（结构例外表 / 本档 intent=none / 已登记例外）。
      GL2 容量 ↔ 兑现：容量含 backdrop 的槽，其兑现格必须有 Source+Evidence；
                       assumed 证据必须指向存在且行号有效的源码位置；
                       承接 backdrop 的载体必须至少有一条真出 blur 的算路；
                       本档材质层栈必须真有 backdrop 层。
      GL3 assumed 格数只减不增：输出 html·css / winforms·cpu / winforms·engine 三数，
                       与基线对拍（GateRuntime.Test-BaselineNoIncrease）。
      GL4 声明 ↔ 产物：产物 fingerprint 必须与自身 body 自洽（防手改），
                       且 appearance.ushar 的玻璃相关面必须逐字等于 surface.generated.json。
      GL5 词表归属：本门复用的判定码必须同时存在于 SurfaceReasonCode 词表与
                       surface.degrade-reasons.registry.json；缺失的候选码只列「待登记」，
                       禁自拼第二套字面量。

    fail-closed：任何一个输入读不到、解析不出、参数缺失 ⇒ 红并写明原因；
                 不存在「读不到就跳过然后报绿」。

    只读：不构建、不跑测试、不启动程序、不写 git。仅 -NegativeControl 会写系统临时目录
         （复制件），不触碰仓库文件。

.PARAMETER Root
    仓库根；缺省由脚本路径推导。

.PARAMETER Check
    门禁模式：有违规 ⇒ 退出码 1。

.PARAMETER NegativeControl
    负向验证：在系统临时目录复制并制造五类漂移，确认每类都判红；跑完删除临时目录。

.PARAMETER DeclarationPath / ProductPath / BaselinePath / ContractPath / LookTablePath / SpecPath / ReasonPath / RegistryPath
    只读入口覆盖（缺省 = 仓库内路径；供负向验证与手工漂移复核使用）。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$ShowDetail,
    [switch]$NegativeControl,
    [string]$DeclarationPath = '',
    [string]$ProductPath = '',
    [string]$BaselinePath = '',
    [string]$ContractPath = '',
    [string]$LookTablePath = '',
    [string]$SpecPath = '',
    [string]$ReasonPath = '',
    [string]$RegistryPath = '',
    [string]$ComputeEnumPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = & (Join-Path ([regex]::Match($PSScriptRoot, '^(.+?)\\(?:Frame|Projects|Environment)\\').Groups[1].Value) 'Frame\PowerShellScript\Baselines\Initialize-GateModule.ps1')
$ctx = New-GateContext -ScriptRoot $PSScriptRoot -Root $Root -Check:$Check -Key 'GlassLayerConsistency'
$Root = $ctx.Root
$violations = $ctx.Violations

Write-GateHeader '玻璃三层一致性（意图 / 容量 / 兑现）'

# ============================================================================
# 通用工具
# ============================================================================

function New-OrdinalSet {
    return New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
}

function New-OrdinalMap {
    return New-Object 'System.Collections.Hashtable' ([StringComparer]::Ordinal)
}

function Get-BalancedBlock {
    param([string]$Text, [int]$BraceStart)
    if ($BraceStart -lt 0 -or $BraceStart -ge $Text.Length) { return $null }
    $depth = 0
    for ($i = $BraceStart; $i -lt $Text.Length; $i++) {
        $ch = $Text[$i]
        if ($ch -eq '{') { $depth++ }
        elseif ($ch -eq '}') {
            $depth--
            if ($depth -eq 0) { return $Text.Substring($BraceStart, $i - $BraceStart + 1) }
        }
    }
    return $null
}

function Get-CodeBlockAfter {
    param([string]$Text, [string]$Signature)
    $idx = $Text.IndexOf($Signature, [StringComparison]::Ordinal)
    if ($idx -lt 0) { return $null }
    $brace = $Text.IndexOf('{', $idx)
    if ($brace -lt 0) { return $null }
    return Get-BalancedBlock -Text $Text -BraceStart $brace
}

# 属性式声明：`X { get; } = new[] { ... }` —— 先跳过访问器块，再取初始化块
function Get-InitializerBlock {
    param([string]$Text, [string]$Signature)
    $idx = $Text.IndexOf($Signature, [StringComparison]::Ordinal)
    if ($idx -lt 0) { return $null }
    $eq = $Text.IndexOf('=', $idx)
    if ($eq -lt 0) { return $null }
    $brace = $Text.IndexOf('{', $eq)
    if ($brace -lt 0) { return $null }
    return Get-BalancedBlock -Text $Text -BraceStart $brace
}

function ConvertTo-OrderedStringMap {
    param($Node)
    $map = [ordered]@{}
    if ($null -eq $Node) { return , $map }
    foreach ($prop in $Node.PSObject.Properties) { $map[[string]$prop.Name] = [string]$prop.Value }
    return , $map
}

function Test-MapEqual {
    param($Left, $Right, [string]$Label, [System.Collections.Generic.List[string]]$Diffs)
    $leftKeys = @($Left.Keys)
    $rightKeys = @($Right.Keys)
    foreach ($k in $leftKeys) {
        if (-not $Right.Contains($k)) { $Diffs.Add("$Label 缺键 '$k'（声明='$($Left[$k])'）"); continue }
        if ([string]$Right[$k] -ne [string]$Left[$k]) { $Diffs.Add("$Label '$k' 声明='$($Left[$k])' 产物='$($Right[$k])'") }
    }
    foreach ($k in $rightKeys) {
        if (-not $Left.Contains($k)) { $Diffs.Add("$Label 产物多键 '$k'='$($Right[$k])'（声明未写）") }
    }
}

# 声明面解析（.ushar：记录头 + 标量 + 行内 map）
function Read-UharRecords {
    param([string]$Path)
    $records = New-Object System.Collections.Generic.List[object]
    $lines = [IO.File]::ReadAllLines($Path)
    $current = $null
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $trim = $line.Trim()
        if ($trim.Length -eq 0 -or $trim.StartsWith('#')) { continue }

        $header = [regex]::Match($trim, '^\[Record\]\s+(?<id>[^:\s]+)\s*:\s*table=(?<table>[A-Za-z]+)\s*\|\s*key=(?<key>[A-Za-z0-9_]+)')
        if ($header.Success) {
            if ($null -ne $current) { $records.Add($current) }
            $current = [pscustomobject]@{
                Id      = $header.Groups['id'].Value
                Table   = $header.Groups['table'].Value
                Key     = $header.Groups['key'].Value
                Line    = $i + 1
                Scalars = [ordered]@{}
                Maps    = [ordered]@{}
            }
            continue
        }

        if ($null -eq $current) { continue }

        $scalar = [regex]::Match($trim, '^(?<k>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*"(?<v>[^"]*)"\s*$')
        if ($scalar.Success) {
            $current.Scalars[$scalar.Groups['k'].Value] = $scalar.Groups['v'].Value
            continue
        }

        $inlineMap = [regex]::Match($trim, '^(?<k>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*\{(?<body>.*)\}\s*$')
        if ($inlineMap.Success) {
            $map = [ordered]@{}
            foreach ($pair in [regex]::Matches($inlineMap.Groups['body'].Value, '(?<kk>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*"(?<vv>[^"]*)"')) {
                $map[$pair.Groups['kk'].Value] = $pair.Groups['vv'].Value
            }
            $current.Maps[$inlineMap.Groups['k'].Value] = $map
        }
    }

    if ($null -ne $current) { $records.Add($current) }
    return , $records
}

function Get-MapValue {
    param($Map, [string]$Key, [string]$Default = '')
    if ($null -eq $Map) { return $Default }
    if ($Map -is [System.Collections.IDictionary]) {
        if ($Map.Contains($Key)) { return [string]$Map[$Key] }
        return $Default
    }
    return $Default
}

# ============================================================================
# 输入装载（fail-closed）
# ============================================================================

$inputs = [ordered]@{
    Declaration = if ($DeclarationPath) { $DeclarationPath } else { Join-Path $Root 'Config\ui\appearance.ushar' }
    Product     = if ($ProductPath) { $ProductPath } else { Join-Path $Root 'Config\ui\surface.generated.json' }
    Baseline    = if ($BaselinePath) { $BaselinePath } else { Join-Path $PSScriptRoot 'glass-consistency.baseline.json' }
    Contract    = if ($ContractPath) { $ContractPath } else { Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceCapabilityContract.cs' }
    LookTable   = if ($LookTablePath) { $LookTablePath } else { Join-Path $Root 'Frame\CsharpPrj\Plate\Surface\SurfaceGlassLookTable.cs' }
    Spec        = if ($SpecPath) { $SpecPath } else { Join-Path $Root 'Frame\CsharpPrj\Plate\Surface\SurfaceGlassSpec.cs' }
    Reason      = if ($ReasonPath) { $ReasonPath } else { Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\Contracts\SurfaceReason.cs' }
    Registry    = if ($RegistryPath) { $RegistryPath } else { Join-Path $Root 'Environment\CentralTest\Tools\Gate\Registry\surface.degrade-reasons.registry.json' }
    ComputeEnum = if ($ComputeEnumPath) { $ComputeEnumPath } else { Join-Path $Root 'Frame\CsharpPrj\UiVocabulary\UiVocabulary.cs' }
}

function ConvertTo-RelativeForDisplay {
    param([string]$Root, [string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return '(空)' }
    try {
        $full = [IO.Path]::GetFullPath($Path)
        $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
        if ($full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) {
            return $full.Substring($rootFull.Length).Replace('\', '/')
        }
        return $full
    }
    catch { return $Path }
}

Write-Host "声明：$(ConvertTo-RelativeForDisplay -Root $Root -Path $inputs.Declaration)" -ForegroundColor Gray
Write-Host "产物：$(ConvertTo-RelativeForDisplay -Root $Root -Path $inputs.Product)" -ForegroundColor Gray
Write-Host "基线：$(ConvertTo-RelativeForDisplay -Root $Root -Path $inputs.Baseline)" -ForegroundColor Gray

$texts = New-OrdinalMap
$readErrors = New-Object System.Collections.Generic.List[string]
foreach ($key in @($inputs.Keys)) {
    $path = [string]$inputs[$key]
    if ([string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -LiteralPath $path -PathType Leaf)) {
        $readErrors.Add("输入缺失（$key）：$path")
        continue
    }
    try { $texts[$key] = [IO.File]::ReadAllText($path) }
    catch { $readErrors.Add("输入不可读（$key）：$path（$($_.Exception.Message)）") }
}

foreach ($message in $readErrors) {
    # GL0 由 Invoke-GlassJudgments 统一登记（此处只用于提示装载面）
    Write-Host "输入装载失败：$message" -ForegroundColor Yellow
}

# ============================================================================
# 主体：五类判定（供正常跑与负向验证复用）
# ============================================================================

function Invoke-GlassJudgments {
    param(
        [hashtable]$Texts,
        [hashtable]$Paths,
        [System.Collections.Generic.List[string]]$ReadErrors,
        [string]$RepoRoot,
        [switch]$Quiet
    )

    $localViolations = New-Object System.Collections.Generic.List[string]
    $lines = New-Object System.Collections.Generic.List[string]
    $actual = [ordered]@{}
    $state = [pscustomobject]@{
        CapacityBackdropSlots = @()
        IntentGlassSlots      = @()
        AssumedCounts         = [ordered]@{}
        DeclaredCells         = 0
        AssumedCells          = 0
        UnsupportedCells      = 0
        PendingCodes          = @()
        ExistingCodes         = @()
        VocabSize             = 0
        RegistrySize          = 0
    }

    foreach ($message in $ReadErrors) {
        $localViolations.Add("[GL0] $message（code: program-unavailable；不可判定 ≠ 通过）")
    }

    $needed = {
        param([string]$Key)
        if (-not $Texts.ContainsKey($Key)) {
            return $false
        }
        return $true
    }

    $detail = {
        param([string]$Message)
        $lines.Add($Message)
    }

    # ---------------- 声明模型 ----------------
    $settings = New-OrdinalMap
    $materials = New-OrdinalMap
    $profiles = New-OrdinalMap
    $carriers = New-OrdinalMap
    $tokens = New-OrdinalMap
    $layerPrimitive = New-OrdinalMap

    if (& $needed 'Declaration') {
        $records = Read-UharRecords -Path $Paths.Declaration
        foreach ($record in $records) {
            switch ($record.Table) {
                'SurfaceSetting' { $settings[$record.Key] = [string]$record.Scalars['value'] }
                'SurfaceMaterial' {
                    $materials[$record.Key] = [pscustomobject]@{
                        Name     = [string]$record.Scalars['name']
                        Fallback = [string]$record.Scalars['fallback']
                        Decor    = [string]$record.Scalars['decor']
                        Overlap  = [string]$record.Scalars['overlap']
                        DecorKey = $record.Scalars.Contains('decor')
                        Layers   = if ($record.Maps.Contains('layers')) { $record.Maps['layers'] } else { [ordered]@{} }
                        Line     = $record.Line
                    }
                }
                'SurfaceProfile' {
                    $profiles[$record.Key] = [pscustomobject]@{
                        Name      = [string]$record.Scalars['name']
                        Extends   = [string]$record.Scalars['extends']
                        Requires  = [string]$record.Scalars['requires']
                        Values    = if ($record.Maps.Contains('values')) { $record.Maps['values'] } else { [ordered]@{} }
                        Materials = if ($record.Maps.Contains('materials')) { $record.Maps['materials'] } else { [ordered]@{} }
                        Line      = $record.Line
                    }
                }
                'SurfaceCarrier' {
                    $carriers[$record.Key] = [pscustomobject]@{
                        Id      = [string]$record.Scalars['id']
                        Dialect = [string]$record.Scalars['dialect']
                        Caps    = if ($record.Maps.Contains('caps')) { $record.Maps['caps'] } else { [ordered]@{} }
                        Line    = $record.Line
                    }
                }
                'SurfaceToken' {
                    $tokens[$record.Key] = [pscustomobject]@{
                        Name   = [string]$record.Scalars['name']
                        Value  = [string]$record.Scalars['value']
                        Tiers  = if ($record.Maps.Contains('tiers')) { $record.Maps['tiers'] } else { [ordered]@{} }
                        Line   = $record.Line
                    }
                }
                'SurfaceLayer' { $layerPrimitive[$record.Key] = [string]$record.Scalars['primitive'] }
            }
        }
        if ($records.Count -eq 0) {
            $localViolations.Add('[GL0] appearance.ushar 未解析出任何 [Record]（code: program-unavailable；不可判定）')
        }
    }

    # ---------------- C# 词表（结构槽 / 叶子槽 / 例外） ----------------
    $structuralSlots = @()
    $leafSlots = @()
    $structuralExceptions = New-OrdinalMap

    if (& $needed 'Contract') {
        $contractText = $Texts['Contract']
        # 槽名常量表（SurfaceSlotNames）：契约书写引用常量，本门必须解析出同一拼写，否则词表会静默少一项。
        $slotNamesPath = Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceSlotNames.cs'
        if (-not (Test-Path -LiteralPath $slotNamesPath)) {
            $slotNamesPath = Join-Path $Root 'Frame\CsharpPrj\Modules\Frameworks\SurfaceDeclare\Surface\Model\SurfaceSlotNames.cs'
        }
        $slotNames = New-OrdinalMap
        if (Test-Path -LiteralPath $slotNamesPath) {
            $slotNamesText = Get-Content -LiteralPath $slotNamesPath -Raw
            foreach ($m in [regex]::Matches($slotNamesText, 'public const string (?<n>[A-Za-z_]\w*)\s*=\s*"(?<v>[a-z_]+)"')) {
                $slotNames[$m.Groups['n'].Value] = $m.Groups['v'].Value
            }
        }

        # 常量解析（唯一实现）：行内出现 SurfaceSlotNames.X ⇒ 经常量表还原拼写；解析不出即 GL0（不可判定 ≠ 通过）。
        $resolveSlotConstants = {
            param([string]$Block)
            $resolved = @()
            foreach ($declLine in ($Block -split "`n")) {
                $marker = 'SurfaceSlotNames.'
                $at = $declLine.IndexOf($marker, [StringComparison]::Ordinal)
                while ($at -ge 0) {
                    $tail = $declLine.Substring($at + $marker.Length)
                    $end = $tail.IndexOfAny([char[]]@(')', ',', ' ', "`t"))
                    if ($end -lt 0) { $end = $tail.Length }
                    $constName = $tail.Substring(0, $end)
                    $slot = [string]$slotNames[$constName]
                    if ([string]::IsNullOrEmpty($slot)) {
                        $localViolations.Add("[GL0] 槽名常量解析不出：SurfaceSlotNames.$constName（code: program-unavailable；不可判定）")
                    }
                    else {
                        $resolved += $slot
                    }

                    $at = $declLine.IndexOf($marker, $at + $marker.Length, [StringComparison]::Ordinal)
                }
            }

            return @($resolved)
        }

        # 单一真源（D1）：槽结构事实 = 声明产物 SurfaceSlots.g.cs 的 SurfaceSlotDeclaration 列表。
        # 契约里的 StructuralSlots / LeafSlots / BackdropStructuralExceptions 都是它的投影，不再解析契约内的初始化块。
        $generatedSlotsPath = Join-Path $Root 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceSlots.g.cs'
        if (Test-Path -LiteralPath $generatedSlotsPath) {
            $generatedText = Get-Content -LiteralPath $generatedSlotsPath -Raw
            foreach ($m in [regex]::Matches($generatedText, 'new SurfaceSlotDeclaration\(\s*(?:SurfaceSlotNames\.(?<const>\w+)|"(?<slot>[a-z_]+)")\s*,\s*"[^"]*"\s*,\s*"(?<backdrop>[a-z-]+)"\s*,\s*"(?<reason>[^"]*)"\s*\)')) {
                $slot = if ($m.Groups['const'].Success) { [string]$slotNames[$m.Groups['const'].Value] } else { $m.Groups['slot'].Value }
                if ([string]::IsNullOrEmpty($slot)) {
                    $localViolations.Add("[GL0] 槽名常量解析不出：SurfaceSlotNames.$($m.Groups['const'].Value)（code: program-unavailable；不可判定）")
                    continue
                }
                $backdrop = $m.Groups['backdrop'].Value
                if ($backdrop -eq 'structural') {
                    $structuralSlots += $slot
                }
                else {
                    if ($leafSlots -notcontains $slot) { $leafSlots += $slot }
                    if ($backdrop -eq 'no-backdrop') { $structuralExceptions[$slot] = $m.Groups['reason'].Value }
                }
            }

            $structuralSlots = @($structuralSlots | Sort-Object -Unique)
            $leafSlots = @($leafSlots | Sort-Object -Unique)
        }
        else {
            $localViolations.Add('[GL0] 槽结构产物缺失：SurfaceSlots.g.cs（先 Generate-UiBundle.ps1 -Apply；不可判定）')
        }
        if ($structuralSlots.Count -eq 0 -or $leafSlots.Count -eq 0 -or $structuralExceptions.Count -eq 0) {
            $localViolations.Add('[GL0] SurfaceCapabilityContract 的槽词表/例外表未解析出（code: program-unavailable；不可判定）')
        }
        elseif (Test-Path -LiteralPath $inputs.Baseline) {
            # 词表计数棘轮：基线声明期望条数，低于基线即判红（防「常量解析静默少一项」）。
            # 口径: 解析器改造/契约改名只允许让计数持平或上升；下降 ⇒ 词表缩水。
            try {
                $expectedBaseline = (Get-Content -LiteralPath $inputs.Baseline -Raw | ConvertFrom-Json)
                if ($expectedBaseline.PSObject.Properties.Name -contains 'expectedSlots') {
                    $expectedSlots = $expectedBaseline.expectedSlots
                    foreach ($pair in @(
                            @{ Label = '结构槽'; Actual = $structuralSlots.Count; Expected = [int]$expectedSlots.structural },
                            @{ Label = '叶子槽'; Actual = $leafSlots.Count; Expected = [int]$expectedSlots.leaf },
                            @{ Label = '结构例外'; Actual = $structuralExceptions.Count; Expected = [int]$expectedSlots.exceptions })) {
                        if ($pair.Actual -lt $pair.Expected) {
                            $localViolations.Add(("[GL1] 词表缩水：{0} 实际={1} 基线={2}（code: contract-slot-vocabulary-drift）" -f $pair.Label, $pair.Actual, $pair.Expected))
                        }
                    }
                }
            }
            catch {
                $localViolations.Add('[GL0] 基线不是合法 JSON（code: program-unavailable）：' + $_.Exception.Message)
            }
        }
        $lines.Add(("[GL1] 词表解析：结构槽={0} 叶子槽={1} 结构例外={2}" -f $structuralSlots.Count, $leafSlots.Count, $structuralExceptions.Count))
    }

    # ---------------- 光学项词表（特征序 + 机器词） ----------------
    $featureOrder = @()
    $featureToken = New-OrdinalMap
    if (& $needed 'Spec') {
        $specText = $Texts['Spec']
        # 特征序与机器词必须从登记表派生（新增光学项只登记、不改词表）。
        if ($specText -notmatch 'public static readonly SurfaceGlassFeature\[\] Ordered\s*=\s*BuildOrdered\(\)') {
            $localViolations.Add('[GL0] SurfaceGlassFeature.Ordered 未从登记表派生（code: program-unavailable）')
        }
        elseif ($specText -notmatch '(?s)BuildOrdered\(\).*?SurfaceGlassParameterRegistry\.All') {
            $localViolations.Add('[GL0] SurfaceGlassFeature.BuildOrdered 未遍历 SurfaceGlassParameterRegistry.All')
        }
        if ($specText -notmatch 'SurfaceGlassParameterRegistry\.CapabilityTokenOf\(feature\)') {
            $localViolations.Add('[GL0] SurfaceGlassFeature.TokenOf 未委托到登记表（code: program-unavailable）')
        }
        if ($specText -match 'SurfaceGlassFeature\.(Blur|Refract|Dispersion|Fresnel)\s*=>\s*"') {
            $localViolations.Add('[GL0] SurfaceGlassFeature.TokenOf 仍有手写词表（第二份映射）')
        }

        # 兑现视图必须与档位钳制同点产出（同一 Clamp 构造点），且单写者
        if ($specText -notmatch 'DeliveryViews\s*=\s*DeliveryViewsOf\(table,\s*tier[^)]*\)') {
            $localViolations.Add('[GL2] SurfaceGlassSpec 的 Clamp 构造点未产出 DeliveryViews（档位与兑现分叉）')
        }
        $viewCtorCount = @([regex]::Matches($specText, 'new SurfaceGlassDeliveryView\(')).Count
        if ($viewCtorCount -ne 1) {
            $localViolations.Add("[GL2] SurfaceGlassDeliveryView 构造点 $viewCtorCount 处（单写者应恰为 1 处）")
        }
        $viewsOfBlock = Get-CodeBlockAfter -Text $specText -Signature 'private static IReadOnlyList<SurfaceGlassDeliveryView> DeliveryViewsOf'
        $viewsUseComputes = $viewsOfBlock -and ($viewsOfBlock -match 'SurfaceGlassDeliveryTable\.Computes')
        $viewsReadTable = ($specText -match '\.CellOf\(')
        if (-not $viewsUseComputes -or -not $viewsReadTable) {
            $localViolations.Add('[GL2] DeliveryViewsOf 未按 SurfaceGlassDeliveryTable.Computes 逐路径读兑现表（第二真值/漏路径）')
        }
    }

    # ---------------- 兑现表兜底常量（从 C# 解析，不另写一份） ----------------
    $prefixes = New-OrdinalMap
    $assumedEvidence = New-OrdinalMap
    $assumedState = New-OrdinalMap
    if (& $needed 'LookTable') {
        $lookText = $Texts['LookTable']
        # 特征序/机器词从登记表解析（Spec 侧已无字面量表）。
        $registryPattern = '(?s)new\s+SurfaceGlassParameter\(\s*SurfaceGlassFeature\.(?<f>\w+)\s*,\s*"(?<decl>[^"]+)"\s*,\s*"(?<cap>[^"]+)"'
        foreach ($m in [regex]::Matches($lookText, $registryPattern)) {
            $featureOrder += $m.Groups['f'].Value
            $featureToken[$m.Groups['f'].Value] = $m.Groups['cap'].Value
        }
        $prefixBlock = Get-CodeBlockAfter -Text $lookText -Signature 'private static string[] PrefixesOf'
        if ($prefixBlock) {
            foreach ($m in [regex]::Matches($prefixBlock, 'SurfaceGlassCompute\.(?<c>\w+)\s*=>\s*new\[\]\s*\{(?<items>[^}]*)\}')) {
                $compute = $m.Groups['c'].Value
                $items = @([regex]::Matches($m.Groups['items'].Value, '"(?<s>[^"]*)"') | ForEach-Object { $_.Groups['s'].Value })
                $prefixes[$compute] = $items
            }

            # `_ =>` 兜底臂 = 枚举里唯一没被显式列出的成员（禁按名字猜）
            $defaultArm = [regex]::Match($prefixBlock, '_\s*=>\s*new\[\]\s*\{(?<items>[^}]*)\}')
            if ($defaultArm.Success -and $prefixes.Count -gt 0) {
                # 兑现路径枚举已迁入 Ui.Vocabulary（SurfaceGlassCompute 仅为 global alias）；
                # 先从新位置解析，仍兼容旧位置，避免枚举搬家后门禁误判「未解析」。
                $enumText = if ($texts.ContainsKey('ComputeEnum')) { [string]$texts['ComputeEnum'] } else { '' }
                $enumBlock = Get-CodeBlockAfter -Text $enumText -Signature 'public enum UiGlassCompute'
                if (-not $enumBlock) {
                    $enumBlock = Get-CodeBlockAfter -Text $lookText -Signature 'public enum SurfaceGlassCompute'
                }
                $memberNames = @()
                if ($enumBlock) {
                    $memberNames = @([regex]::Matches($enumBlock, '(?m)^\s*(?<n>[A-Za-z_]\w*)\s*=') | ForEach-Object { $_.Groups['n'].Value })
                }
                $unlisted = @($memberNames | Where-Object { -not $prefixes.Contains($_) })
                if ($unlisted.Count -eq 1) {
                    $items = @([regex]::Matches($defaultArm.Groups['items'].Value, '"(?<s>[^"]*)"') | ForEach-Object { $_.Groups['s'].Value })
                    $prefixes[$unlisted[0]] = $items
                }
                else {
                    $localViolations.Add('[GL2] PrefixesOf 的 `_ =>` 兜底臂无法唯一归到 SurfaceGlassCompute 成员（枚举未解析或候选不唯一）')
                }
            }
        }

        $assumedBlock = Get-CodeBlockAfter -Text $lookText -Signature 'private static SurfaceGlassDeliveryCell Assumed'
        if ($assumedBlock) {
            $assumedBlock = [regex]::Replace($assumedBlock, '(?m)^\s*//.*$', '')
            $engEv = [regex]::Match($assumedBlock, 'SurfaceGlassCompute\.Engine\s*=>\s*"(?<v>assumed:[^"]+)"')
            $cssEv = [regex]::Match($assumedBlock, 'SurfaceGlassCompute\.Css\s*=>\s*"(?<v>assumed:[^"]+)"')
            $cpuEv = [regex]::Match($assumedBlock, '_\s*=>\s*parameter\.DeliversOnCpu\s*\?\s*"(?<blur>assumed:[^"]+)"\s*:\s*"(?<other>assumed:[^"]+)"')
            if ($engEv.Success -and $cssEv.Success -and $cpuEv.Success) {
                $assumedEvidence['Engine'] = $engEv.Groups['v'].Value
                $assumedEvidence['Css'] = $cssEv.Groups['v'].Value
                $assumedEvidence['CpuBlur'] = $cpuEv.Groups['blur'].Value
                $assumedEvidence['CpuOther'] = $cpuEv.Groups['other'].Value
            }

            # 状态：引擎恒兑现；CPU/CSS 由登记表的 DeliversOnCpu 决定（不再按 Blur 名字硬编码）。
            $stateSt = [regex]::Match($assumedBlock, 'compute\s*==\s*SurfaceGlassCompute\.Engine\s*\|\|\s*parameter\.DeliversOnCpu\s*\?\s*SurfaceGlassDeliveryState\.(?<n>\w+)\s*:\s*SurfaceGlassDeliveryState\.(?<o>\w+)')
            if ($stateSt.Success) {
                $assumedState['Engine'] = $stateSt.Groups['n'].Value
                $assumedState['CssBlur'] = $stateSt.Groups['n'].Value
                $assumedState['CssOther'] = $stateSt.Groups['o'].Value
                $assumedState['CpuBlur'] = $stateSt.Groups['n'].Value
                $assumedState['CpuOther'] = $stateSt.Groups['o'].Value
            }
        }

        if ($prefixes.Count -lt 3 -or $assumedEvidence.Count -lt 4 -or $assumedState.Count -lt 5) {
            $localViolations.Add('[GL2] 兑现表兜底常量未从 SurfaceGlassLookTable.cs 解析出（code: program-unavailable；不可判定，禁按缺省补齐）')
        }

        # FromCaps 必须铺满 3 算路 × 4 项（否则 CellOf 的「未登记格」兜底会被真实触发）
        $fromCapsBlock = Get-CodeBlockAfter -Text $lookText -Signature 'public static SurfaceGlassDeliveryTable FromCaps'
        if (-not $fromCapsBlock -or $fromCapsBlock -notmatch 'foreach\s*\(\s*var compute in Computes\s*\)' -or $fromCapsBlock -notmatch 'SurfaceGlassFeatureText\.Ordered') {
            $localViolations.Add('[GL2] FromCaps 未遍历 Computes × SurfaceGlassFeatureText.Ordered（兑现表不完整）')
        }
        $lines.Add(("[GL2] 兑现常量解析：prefixes={0} evidence={1} state={2} features={3} tokens={4}" -f `
            $prefixes.Count, $assumedEvidence.Count, $assumedState.Count, $featureOrder.Count, $featureToken.Count))
    }

    # ---------------- 产物模型 ----------------
    $product = $null
    if (& $needed 'Product') {
        try {
            $product = $Texts['Product'] | ConvertFrom-Json
        }
        catch {
            $localViolations.Add("[GL0] surface.generated.json 不是合法 JSON（code: program-unavailable）：$($_.Exception.Message)")
        }
        if ($null -ne $product) {
            if ([string]$product.schema -ne 'surface-v1') {
                $localViolations.Add("[GL0] 产物哨兵不是 surface-v1（实际 '$($product.schema)'）")
            }
            if (-not $product.PSObject.Properties.Name.Contains('appearance')) {
                $localViolations.Add('[GL0] 产物缺 appearance 段（code: program-unavailable）')
            }
        }
    }

    # ---------------- 容量投影（复刻 SurfaceCapabilityContract.ProjectCapacities） ----------------
    function Get-EffectiveProfile {
        param($ProfileName)
        if (-not $profiles.Contains($ProfileName)) { return $null }
        $chain = New-Object System.Collections.Generic.List[object]
        $visited = New-OrdinalSet
        $current = $profiles[$ProfileName]
        while ($null -ne $current -and $visited.Add([string]$current.Name)) {
            $chain.Add($current)
            if ($current.Extends -and $profiles.Contains($current.Extends)) { $current = $profiles[$current.Extends] }
            else { $current = $null }
        }
        $mat = [ordered]@{}
        $values = [ordered]@{}
        for ($i = $chain.Count - 1; $i -ge 0; $i--) {
            foreach ($k in @($chain[$i].Materials.Keys)) { $mat[$k] = [string]$chain[$i].Materials[$k] }
            foreach ($k in @($chain[$i].Values.Keys)) { $values[$k] = [string]$chain[$i].Values[$k] }
        }
        return [pscustomobject]@{ Name = $ProfileName; Materials = $mat; Values = $values }
    }

    function Get-DecorSet {
        param([string]$Decor)
        $known = @('pagefield', 'chrome', 'ring', 'edgeband', 'texture', 'backdrop')
        $set = New-OrdinalSet
        foreach ($part in $Decor.Split(',')) {
            $word = $part.Trim().ToLowerInvariant()
            if ($word.Length -eq 0) { continue }
            if ($known -contains $word) { [void]$set.Add($word) }
        }
        return , $set
    }

    $capacity = New-OrdinalMap
    foreach ($slot in $structuralSlots) { $capacity[$slot] = New-OrdinalSet }

    $declaredProfiles = @($profiles.Keys)
    foreach ($profileName in $declaredProfiles) {
        $effective = Get-EffectiveProfile -ProfileName $profileName
        if ($null -eq $effective) { continue }
        foreach ($slot in @($effective.Materials.Keys)) {
            $materialId = [string]$effective.Materials[$slot]
            if (-not $materials.Contains($materialId)) { continue }
            $decor = Get-DecorSet -Decor $materials[$materialId].Decor
            if ($structuralExceptions.Contains($slot)) {
                if ($decor.Contains('backdrop')) {
                    $localViolations.Add("[GL1] 例外槽声明了 backdrop：slot=$slot profile=$profileName material=$materialId reason=$($structuralExceptions[$slot])（code: contract-slot-not-glass）")
                }
                [void]$decor.Remove('backdrop')
            }
            if ($capacity.Contains($slot)) {
                foreach ($bit in $decor) { [void]$capacity[$slot].Add($bit) }
            }
        }
    }

    $capacityBackdrop = @($structuralSlots | Where-Object { $capacity[$_].Contains('backdrop') })
    $state.CapacityBackdropSlots = $capacityBackdrop
    $actual['capacity.backdrop.slots'] = $capacityBackdrop.Count

    if ($declaredProfiles.Count -gt 0 -and $structuralSlots.Count -gt 0) {
        & $detail ("[GL1] 容量含 backdrop 的结构槽（声明投影）：{0}" -f ($(if ($capacityBackdrop.Count -gt 0) { $capacityBackdrop -join ',' } else { '(none)' })))
        & $detail ('[GL1] 白名单 L-struct（结构例外，永远不算「意图落空」）：' + (($structuralExceptions.Keys | Sort-Object | ForEach-Object { "$_=$($structuralExceptions[$_])" }) -join ' | '))
    }

    # ---------------- GL1 意图 ↔ 容量 ----------------
    if (-not $Texts.ContainsKey('Contract') -or $structuralSlots.Count -eq 0) {
        $localViolations.Add('[GL1] 槽词表不可用，意图↔容量不可判定（不可判定 ≠ 通过）')
    }
    $activeProfile = [string](Get-MapValue -Map $settings -Key 'active_profile')
    if ($activeProfile.Length -eq 0) {
        $localViolations.Add('[GL1] 声明缺 active_profile（code: contract-slot-not-glass；意图无法定档）')
    }
    else {
        $globalIntent = [string](Get-MapValue -Map $settings -Key 'glass_intent')
        $ownIntent = ''
        if ($profiles.Contains($activeProfile) -and $profiles[$activeProfile].Values.Contains('glass')) {
            $ownIntent = [string]$profiles[$activeProfile].Values['glass']
        }
        $intentWord = if (-not [string]::IsNullOrWhiteSpace($ownIntent)) { $ownIntent } else { $globalIntent }
        $intentWord = $intentWord.Trim().ToLowerInvariant()
        $intentMode = switch ($intentWord) {
            'none' { 'none' }
            'surfaces' { 'surfaces' }
            'all' { 'all' }
            default { 'invalid' }
        }
        if ([string]::IsNullOrWhiteSpace($globalIntent)) {
            $localViolations.Add('[GL1] 声明缺 glass_intent（code: contract-slot-not-glass；意图恒 false 属 fail-closed）')
        }
        elseif ($intentMode -eq 'invalid') {
            $localViolations.Add("[GL1] glass_intent 取值非法：'$intentWord'（词表 none|surfaces|all）")
        }

        # 意图例外表（两表互斥域；非法条目不生效）
        $intentExceptions = New-OrdinalMap
        $exceptionText = [string](Get-MapValue -Map $settings -Key 'glass_exceptions')
        if (-not [string]::IsNullOrWhiteSpace($exceptionText)) {
            foreach ($part in $exceptionText.Split(',', ';')) {
                if ([string]::IsNullOrWhiteSpace($part)) { continue }
                $pair = $part.Split('=', 2)
                $slot = $pair[0].Trim()
                $reason = if ($pair.Length -eq 2) { $pair[1].Trim() } else { '' }
                if (-not ($structuralSlots -contains $slot) -and -not ($leafSlots -contains $slot)) {
                    $localViolations.Add("[GL1] 意图例外表出现未注册槽：'$slot'（code: contract-slot-not-glass；不生效）")
                    continue
                }
                if ($structuralExceptions.Contains($slot)) {
                    $localViolations.Add("[GL1] 意图例外表与结构例外表重叠：$slot（code: contract-slot-not-glass；不生效）")
                    continue
                }
                if (-not $capacity.Contains($slot) -or -not $capacity[$slot].Contains('backdrop')) {
                    $localViolations.Add("[GL1] 意图例外表覆盖了容量装不下 backdrop 的槽：$slot（code: contract-slot-not-glass；不生效）")
                    continue
                }
                if (@('stroke-only', 'state-variant', 'platform-native') -notcontains $reason) {
                    $localViolations.Add("[GL1] 意图例外理由未登记：$slot=$reason（code: contract-slot-not-glass；不生效）")
                    continue
                }
                $intentExceptions[$slot] = $reason
            }
        }

        $effectiveActive = Get-EffectiveProfile -ProfileName $activeProfile
        if ($null -eq $effectiveActive) {
            $localViolations.Add("[GL1] active_profile '$activeProfile' 未声明（code: contract-slot-not-glass）")
        }
        else {
            $slotsToCheck = @($effectiveActive.Materials.Keys)
            $intentGlass = New-Object System.Collections.Generic.List[string]
            foreach ($slot in $slotsToCheck) {
                $accepts = $capacity.Contains($slot) -and $capacity[$slot].Contains('backdrop')
                $isIntent = ($intentMode -ne 'none') -and ($intentMode -ne 'invalid') `
                    -and (-not $intentExceptions.Contains($slot)) `
                    -and (($intentMode -eq 'all') -or $accepts)
                if (-not $isIntent) { continue }
                $intentGlass.Add($slot)

                # GL1a 意图落空：意图为玻璃，但容量不含 backdrop
                if (-not $accepts) {
                    if ($structuralExceptions.Contains($slot)) {
                        continue  # 白名单 L-struct：结构上限约束，合法
                    }
                    $localViolations.Add("[GL1] 意图落空：slot=$slot 被判玻璃（mode=$intentMode），但容量投影不含 backdrop（code: contract-declared-not-delivered）")
                }
            }
            $state.IntentGlassSlots = @($intentGlass)
            $actual['intent.glass.slots'] = $intentGlass.Count

            # GL1b 容量多余：容量含 backdrop，但本档意图明确排除
            foreach ($slot in $capacityBackdrop) {
                if ($intentGlass -contains $slot) { continue }
                if ($intentMode -eq 'none') { continue }           # 白名单 L-profile-off：全局/本档关掉不算「多余」
                if ($intentExceptions.Contains($slot)) { continue } # 白名单 L-exception：已登记理由的例外
                $localViolations.Add("[GL1] 容量多余：slot=$slot 容量含 backdrop，但本档意图明确排除（mode=$intentMode）（code: contract-consumed-not-declared）")
            }

            & $detail ("[GL1] 生效档={0} 意图模式={1}（全局='{2}' 本档覆盖='{3}'）｜意图玻璃槽={4}｜已登记例外={5}" -f `
                $activeProfile, $intentMode, $globalIntent, $ownIntent, `
                $(if ($intentGlass.Count -gt 0) { $intentGlass -join ',' } else { '(none)' }), `
                $(if ($intentExceptions.Count -gt 0) { ($intentExceptions.Keys | ForEach-Object { "$_=$($intentExceptions[$_])" }) -join ',' } else { '(none)' }))
        }
    }

    # ---------------- GL2 容量 ↔ 兑现 ----------------
    $deliveryReady = ($prefixes.Count -ge 3) -and ($assumedEvidence.Count -ge 4) -and ($assumedState.Count -ge 5) -and ($featureOrder.Count -gt 0) -and ($featureToken.Count -ge $featureOrder.Count)

    function Get-ComputeListForDialect {
        param([string]$Dialect, $BaselineMap, [System.Collections.Generic.List[string]]$Out)
        if ($null -eq $BaselineMap -or -not $BaselineMap.Contains($Dialect)) {
            $Out.Add("[GL2] 载体方言 '$Dialect' 未在基线 computeByDialect 登记（code: program-unavailable；不可判定，禁按方言猜算路）")
            return @()
        }
        return @($BaselineMap[$Dialect])
    }

    $baselineMap = New-OrdinalMap
    $assumedCeiling = New-OrdinalMap
    if (& $needed 'Baseline') {
        try {
            $baselineJson = $Texts['Baseline'] | ConvertFrom-Json
            if ($baselineJson.PSObject.Properties.Name.Contains('computeByDialect')) {
                foreach ($prop in $baselineJson.computeByDialect.PSObject.Properties) {
                    $baselineMap[$prop.Name] = @($prop.Value)
                }
            }
            if ($baselineJson.PSObject.Properties.Name.Contains('assumedCells')) {
                foreach ($prop in $baselineJson.assumedCells.PSObject.Properties) {
                    $assumedCeiling[$prop.Name] = [int]$prop.Value
                }
            }
            if ($baselineMap.Count -eq 0) {
                $localViolations.Add('[GL0] 基线缺 computeByDialect（code: program-unavailable；不可判定）')
            }
            if ($assumedCeiling.Count -eq 0) {
                $localViolations.Add('[GL3] 基线缺 assumedCells（code: program-unavailable；不可判定，禁把缺失当 0）')
            }
        }
        catch {
            $localViolations.Add("[GL0] 基线不是合法 JSON（code: program-unavailable）：$($_.Exception.Message)")
        }
    }

    if ($deliveryReady -and $carriers.Count -gt 0) {
        $declaredTotal = 0
        $assumedTotal = 0
        $unsupportedTotal = 0

        function Resolve-AssumedEvidence {
            param([string]$Evidence, [string]$RepoRoot)
            $m = [regex]::Match($Evidence, '^assumed:(?<p>.+):(?<a>\d+)-(?<b>\d+)$')
            if (-not $m.Success) { return "证据不是 assumed:<file>:<start>-<end>：'$Evidence'" }
            $rel = $m.Groups['p'].Value.Replace('/', '\')
            $file = Join-Path $RepoRoot $rel
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return "证据路径不存在：$rel" }
            try { $lineCount = @([IO.File]::ReadAllLines($file)).Count }
            catch { return "证据路径不可读：$rel（$($_.Exception.Message)）" }
            $start = [int]$m.Groups['a'].Value
            $end = [int]$m.Groups['b'].Value
            if ($start -lt 1 -or $end -lt $start -or $end -gt $lineCount) {
                return "证据行号越界：$rel`:$start-$end（实际 $lineCount 行）"
            }
            return $null
        }

        function Get-CellFromCaps {
            param($Caps, [string]$Compute, [string]$FeatureToken)
            $prefixList = @($prefixes[$Compute])
            foreach ($prefix in $prefixList) {
                $key = if ($prefix.Length -eq 0) { $FeatureToken } else { $prefix + $FeatureToken }
                if ($Caps.Contains($key) -and -not [string]::IsNullOrWhiteSpace([string]$Caps[$key])) {
                    $word = ([string]$Caps[$key]).Trim()
                    $stateWord = switch ($word.ToLowerInvariant()) {
                        'supported' { 'Native' }
                        'emulated' { 'Emulated' }
                        default { 'Unsupported' }
                    }
                    return [pscustomobject]@{
                        State    = $stateWord
                        Source   = 'Declared'
                        Evidence = "declared:$key=$word"
                        Word     = $word
                    }
                }
            }

            $evidence = ''
            $stateWord = 'Unsupported'
            if ($Compute -eq 'Engine') {
                $evidence = $assumedEvidence['Engine']; $stateWord = $assumedState['Engine']
            }
            elseif ($Compute -eq 'Css') {
                $evidence = $assumedEvidence['Css']
                $stateWord = if ($FeatureToken -eq 'blur') { $assumedState['CssBlur'] } else { $assumedState['CssOther'] }
            }
            else {
                if ($FeatureToken -eq 'blur') { $evidence = $assumedEvidence['CpuBlur']; $stateWord = $assumedState['CpuBlur'] }
                else { $evidence = $assumedEvidence['CpuOther']; $stateWord = $assumedState['CpuOther'] }
            }
            return [pscustomobject]@{ State = $stateWord; Source = 'Assumed'; Evidence = $evidence; Word = '' }
        }

        foreach ($carrierName in @($carriers.Keys)) {
            $carrier = $carriers[$carrierName]
            $usedComputes = @()
            $dialectErrors = New-Object System.Collections.Generic.List[string]
            $usedComputes = @(Get-ComputeListForDialect -Dialect $carrier.Dialect -BaselineMap $baselineMap -Out $dialectErrors)
            foreach ($e in $dialectErrors) { $localViolations.Add($e) }

            foreach ($compute in @('Cpu', 'Engine', 'Css')) {
                $computeWord = $compute.ToLowerInvariant()
                $row = New-Object System.Collections.Generic.List[string]
                $used = $usedComputes -contains $computeWord
                $assumedInRow = 0
                foreach ($feature in $featureOrder) {
                    $token = $featureToken[$feature]
                    $cell = Get-CellFromCaps -Caps $carrier.Caps -Compute $compute -FeatureToken $token

                    # GL2.1 每格必须有来源标注
                    if ([string]::IsNullOrWhiteSpace($cell.Evidence)) {
                        $localViolations.Add("[GL2] 兑现格缺 Evidence：carrier=$carrierName compute=$computeWord feature=$token（code: 待登记 glass-delivery-cell-provenance-missing）")
                    }
                    elseif ($cell.Source -eq 'Declared') {
                        $shape = [regex]::Match($cell.Evidence, '^declared:(?<k>[A-Za-z_]+)=(?<w>[A-Za-z-]+)$')
                        if (-not $shape.Success) {
                            $localViolations.Add("[GL2] declared 证据形状非法：carrier=$carrierName compute=$computeWord feature=$token evidence='$($cell.Evidence)'")
                        }
                        else {
                            $expectedKey = $null
                            foreach ($prefix in @($prefixes[$compute])) {
                                $candidate = if ($prefix.Length -eq 0) { $token } else { $prefix + $token }
                                if ($carrier.Caps.Contains($candidate)) { $expectedKey = $candidate; break }
                            }
                            if ($null -ne $expectedKey -and $shape.Groups['k'].Value -ne $expectedKey) {
                                $localViolations.Add("[GL2] declared 证据键与声明键不一致：$carrierName/$computeWord/$token 证据=$($shape.Groups['k'].Value) 声明=$expectedKey")
                            }
                        }
                    }
                    else {
                        $problem = Resolve-AssumedEvidence -Evidence $cell.Evidence -RepoRoot $RepoRoot
                        if ($null -ne $problem) {
                            $localViolations.Add("[GL2] assumed 证据不可核对：carrier=$carrierName compute=$computeWord feature=$token $problem（code: 待登记 glass-delivery-cell-provenance-missing）")
                        }
                    }

                    if ($cell.Source -eq 'Declared') { $declaredTotal++ } else { $assumedTotal++ }
                    if ($cell.State -eq 'Unsupported') { $unsupportedTotal++ }
                    if ($used -and $cell.Source -eq 'Assumed') { $assumedInRow++ }

                    $mark = ''
                    if ($used) { $mark = '*' } else { $mark = ' ' }
                    $short = switch ($cell.State) { 'Native' { 'N' } 'Emulated' { 'E' } default { 'U' } }
                    $row.Add(("{0}{1}({2})={3}" -f $mark, $token, $short, $(if ($cell.Source -eq 'Declared') { $cell.Evidence } else { 'assumed' })))
                }
                if ($used) {
                    $state.AssumedCounts["$carrierName/$computeWord"] = $assumedInRow
                }
                & $detail ("[GL2] {0,-9} {1,-6} {2}" -f $carrierName, $computeWord, ($row -join ' '))
            }
        }

        # GL2.3 承接 backdrop 的载体必须至少有一条真出 blur 的算路
        foreach ($carrierName in @($carriers.Keys)) {
            $carrier = $carriers[$carrierName]
            if (-not $carrier.Caps.Contains('backdrop')) { continue }
            $admission = ([string]$carrier.Caps['backdrop']).Trim().ToLowerInvariant()
            if ($admission -ne 'supported' -and $admission -ne 'emulated') { continue }
            $usedComputes = @()
            $dialectErrors = New-Object System.Collections.Generic.List[string]
            $usedComputes = @(Get-ComputeListForDialect -Dialect $carrier.Dialect -BaselineMap $baselineMap -Out $dialectErrors)
            $blurDelivered = $false
            foreach ($computeWord in $usedComputes) {
                $compute = switch ($computeWord) { 'cpu' { 'Cpu' } 'engine' { 'Engine' } 'css' { 'Css' } default { $null } }
                if ($null -eq $compute) { continue }
                $cell = Get-CellFromCaps -Caps $carrier.Caps -Compute $compute -FeatureToken 'blur'
                if ($cell.State -ne 'Unsupported') { $blurDelivered = $true }
            }
            if ($usedComputes.Count -gt 0 -and -not $blurDelivered) {
                $localViolations.Add("[GL2] 载体承接 backdrop（$admission）但没有任何算路产出 blur：carrier=$carrierName（code: carrier-unmet:backdrop）")
            }
        }

        # GL2.4 容量含 backdrop 的槽，本档材质层栈必须真有 backdrop 层
        if ($null -ne $activeProfile -and $activeProfile.Length -gt 0 -and $capacityBackdrop.Count -gt 0) {
            $effectiveActive = Get-EffectiveProfile -ProfileName $activeProfile
            if ($null -ne $effectiveActive) {
                foreach ($slot in $capacityBackdrop) {
                    if (-not $effectiveActive.Materials.Contains($slot)) { continue }
                    $materialId = [string]$effectiveActive.Materials[$slot]
                    if (-not $materials.Contains($materialId)) { continue }
                    $layers = $materials[$materialId].Layers
                    $hasBackdropLayer = $false
                    foreach ($role in @($layers.Keys)) {
                        $layerName = [string]$layers[$role]
                        if ($layerPrimitive.Contains($layerName) -and $layerPrimitive[$layerName] -eq 'backdrop') { $hasBackdropLayer = $true }
                    }
                    if (-not $hasBackdropLayer) {
                        $localViolations.Add("[GL2] 容量承诺 backdrop 但本档层栈没有 primitive=backdrop 层：slot=$slot profile=$activeProfile material=$materialId（code: contract-declared-not-delivered）")
                    }
                }
            }
        }

        $actual['delivery.cells.declared'] = $declaredTotal
        $actual['delivery.cells.assumed'] = $assumedTotal
        $actual['delivery.cells.unsupported'] = $unsupportedTotal
        & $detail ("[GL2] 兑现格合计：declared={0} assumed={1} unsupported={2}（* = 该载体实际使用的算路）" -f $declaredTotal, $assumedTotal, $unsupportedTotal)
    }
    elseif (-not $deliveryReady) {
        $localViolations.Add('[GL2] 兑现表未就绪（词表/兜底常量缺失）；不可判定 ≠ 通过')
    }

    # ---------------- GL3 assumed 格数只减不增 ----------------
    if ($assumedCeiling.Count -gt 0 -and $state.AssumedCounts.Count -gt 0) {
        $counts = @{}
        foreach ($k in @($state.AssumedCounts.Keys)) { $counts[$k] = [int]$state.AssumedCounts[$k] }
        $baselines = @{}
        foreach ($k in @($assumedCeiling.Keys)) { $baselines[$k] = [int]$assumedCeiling[$k] }

        $ratchet = Test-BaselineNoIncrease -Counts $counts -Baselines $baselines -Label '[GL3]'
        foreach ($v in @($ratchet)) { $localViolations.Add($v) }

        $parts = New-Object System.Collections.Generic.List[string]
        foreach ($k in @($counts.Keys | Sort-Object)) {
            $ceiling = if ($baselines.ContainsKey($k)) { [string]$baselines[$k] } else { '未登记' }
            $parts.Add("$k=$($counts[$k])（基线 $ceiling）")
            $actual["assumed.$k"] = $counts[$k]
        }
        & $detail ("[GL3] assumed 格数（只减不增）：{0}" -f ($parts -join '｜'))
    }
    else {
        if (-not $Texts.ContainsKey('Baseline') -or $assumedCeiling.Count -eq 0) {
            $localViolations.Add('[GL3] 基线不可用，assumed 只减不增不可判定（code: program-unavailable；不可判定 ≠ 通过）')
        }
        if ($state.AssumedCounts.Count -eq 0) {
            $localViolations.Add('[GL3] 三数未产出（无已登记算路），不可判定 ≠ 通过')
        }
    }

    # ---------------- GL4 声明 ↔ 产物 ----------------
    if ($null -ne $product -and $product.PSObject.Properties.Name.Contains('appearance')) {
        $appearance = $product.appearance
        $diffs = New-Object System.Collections.Generic.List[string]

        # GL4a fingerprint 自洽（手改产物）—— 复用生成器/运行期同一 canonicalizer（Usharp.Bundle canonical-hash），
        # 本门不再私拷一套 ToJsonString+SHA256 口径（第三份实现已删）。
        $productPath = [string]$Paths['Product']
        # 工具定位单源 = Baselines\Ui\GeneratorFace.psd1（禁手写 Bundle 路径）。
        $canonicalDll = $null
        try {
            Import-Module (Join-Path $RepoRoot 'Frame\PowerShellScript\Baselines\Ui\GeneratorFace.psm1') -Force -DisableNameChecking
            $faceEntry = @(Get-GeneratorFace -RepoRoot $RepoRoot) | Where-Object { [string]$_.Id -eq 'usharp-bundle' } | Select-Object -First 1
            if ($null -ne $faceEntry) { $canonicalDll = Join-Path $RepoRoot ([string]$faceEntry.Binary) }
        }
        catch { $canonicalDll = $null }
        if ([string]::IsNullOrWhiteSpace($canonicalDll) -or -not (Test-Path -LiteralPath $canonicalDll -PathType Leaf)) {
            $localViolations.Add('[GL4] canonicalizer 不可用（Usharp.Bundle 未构建；code: 待登记 glass-declaration-product-drift；不可判定 ≠ 通过）')
        }
        elseif ([string]::IsNullOrWhiteSpace($productPath) -or -not (Test-Path -LiteralPath $productPath -PathType Leaf)) {
            $localViolations.Add('[GL4] 产物路径缺失，指纹自洽不可判定（不可判定 ≠ 通过）')
        }
        else {
            $canonicalOutput = & dotnet $canonicalDll canonical-hash $productPath 2>&1
            $canonicalExit = $LASTEXITCODE
            $canonicalText = ($canonicalOutput | Out-String).Trim()
            $canonicalMatch = if ($canonicalExit -eq 0) {
                [regex]::Match($canonicalText, 'fingerprint=(?<h>[0-9a-f]+)\s+declared=(?<d>[0-9a-f]*)\s+consistent=(?<c>true|false)')
            } else { $null }

            if ($canonicalExit -ne 0) {
                $localViolations.Add("[GL4] 产物 canonical 重算失败（code: 待登记 glass-declaration-product-drift；exit=$canonicalExit）：$canonicalText")
            }
            elseif ($null -eq $canonicalMatch -or -not $canonicalMatch.Success) {
                $localViolations.Add("[GL4] canonical 输出不可解析：$canonicalText")
            }
            else {
                $actual['product.fingerprint'] = $canonicalMatch.Groups['h'].Value
                if ($canonicalMatch.Groups['c'].Value -ne 'true') {
                    $diffs.Add("fingerprint 与 body 不自洽（产物被手改而未重生成）：stored=$($canonicalMatch.Groups['d'].Value) recalc=$($canonicalMatch.Groups['h'].Value)")
                }
            }
        }

        # GL4b appearance.ushar 玻璃相关面 ↔ 产物
        $productSettings = ConvertTo-OrderedStringMap -Node $appearance.settings
        foreach ($key in @('glass_intent', 'glass_exceptions', 'active_profile')) {
            $declared = [string](Get-MapValue -Map $settings -Key $key)
            if (-not $productSettings.Contains($key)) { $diffs.Add("settings 缺键 '$key'（声明='$declared'）") }
            elseif ([string]$productSettings[$key] -ne $declared) { $diffs.Add("settings '$key' 声明='$declared' 产物='$($productSettings[$key])'") }
        }

        $productProfiles = $appearance.profiles
        foreach ($name in @($profiles.Keys)) {
            $declared = $profiles[$name]
            $nodeProfile = $null
            if ($null -ne $productProfiles -and $productProfiles.PSObject.Properties.Name.Contains($name)) { $nodeProfile = $productProfiles.$name }
            if ($null -eq $nodeProfile) { $diffs.Add("profiles 缺记录 '$name'"); continue }
            if ([string]$nodeProfile.extends -ne $declared.Extends) { $diffs.Add("profiles.$name.extends 声明='$($declared.Extends)' 产物='$($nodeProfile.extends)'") }
            if ([string]$nodeProfile.requires -ne $declared.Requires) { $diffs.Add("profiles.$name.requires 声明='$($declared.Requires)' 产物='$($nodeProfile.requires)'") }
            Test-MapEqual -Left $declared.Values -Right (ConvertTo-OrderedStringMap -Node $nodeProfile.values) -Label "profiles.$name.values" -Diffs $diffs
            Test-MapEqual -Left $declared.Materials -Right (ConvertTo-OrderedStringMap -Node $nodeProfile.materials) -Label "profiles.$name.materials" -Diffs $diffs
        }
        if ($null -ne $productProfiles) {
            foreach ($name in @($productProfiles.PSObject.Properties.Name)) {
                if (-not $profiles.Contains($name)) { $diffs.Add("profiles 产物多记录 '$name'（声明未写）") }
            }
        }

        $productMaterials = $appearance.materials
        foreach ($name in @($materials.Keys)) {
            $declared = $materials[$name]
            $nodeMaterial = $null
            if ($null -ne $productMaterials -and $productMaterials.PSObject.Properties.Name.Contains($name)) { $nodeMaterial = $productMaterials.$name }
            if ($null -eq $nodeMaterial) { $diffs.Add("materials 缺记录 '$name'"); continue }
            if ([string]$nodeMaterial.decor -ne $declared.Decor) { $diffs.Add("materials.$name.decor 声明='$($declared.Decor)' 产物='$($nodeMaterial.decor)'") }
            if ([string]$nodeMaterial.fallback -ne $declared.Fallback) { $diffs.Add("materials.$name.fallback 声明='$($declared.Fallback)' 产物='$($nodeMaterial.fallback)'") }
            # overlap 缺省语义 = stack（生成器源码同口径：缺键 ⇒ 消费侧按 stack 运行）。
            # 产物缺键且声明为 stack 不算漂移；只有显式 penetrate 等非默认值缺键才红。
            $declaredOverlap = if ([string]::IsNullOrWhiteSpace($declared.Overlap)) { 'stack' } else { $declared.Overlap }
            $productOverlap = if ($nodeMaterial.PSObject.Properties.Name.Contains('overlap')) { [string]$nodeMaterial.overlap } else { 'stack' }
            if ($productOverlap -ne $declaredOverlap) { $diffs.Add("materials.$name.overlap 声明='$declaredOverlap' 产物='$productOverlap'") }
            $declaredFlag = if ($nodeMaterial.PSObject.Properties.Name.Contains('decor_declared')) {
                [bool]$nodeMaterial.decor_declared
            }
            else {
                ([string]$nodeMaterial.decor).Length -gt 0
            }
            if ($declared.DecorKey -ne $declaredFlag) { $diffs.Add("materials.$name.decor_declared 声明有 decor 键=$($declared.DecorKey) 产物=$declaredFlag") }
            Test-MapEqual -Left $declared.Layers -Right (ConvertTo-OrderedStringMap -Node $nodeMaterial.layers) -Label "materials.$name.layers" -Diffs $diffs
        }
        if ($null -ne $productMaterials) {
            foreach ($name in @($productMaterials.PSObject.Properties.Name)) {
                if (-not $materials.Contains($name)) { $diffs.Add("materials 产物多记录 '$name'（声明未写）") }
            }
        }

        $productTokens = $appearance.tokens
        foreach ($name in @($tokens.Keys)) {
            if ($name -notmatch '^glass_') { continue }
            $declared = $tokens[$name]
            $nodeToken = $null
            if ($null -ne $productTokens -and $productTokens.PSObject.Properties.Name.Contains($name)) { $nodeToken = $productTokens.$name }
            if ($null -eq $nodeToken) { $diffs.Add("tokens 缺记录 '$name'"); continue }
            if ([string]$nodeToken.default -ne $declared.Value) { $diffs.Add("tokens.$name.default 声明='$($declared.Value)' 产物='$($nodeToken.default)'") }
            $expectedTiers = [ordered]@{}
            foreach ($k in @($declared.Tiers.Keys)) { $expectedTiers[$k] = [string]$declared.Tiers[$k] }
            $actualTiers = [ordered]@{}
            foreach ($prop in $nodeToken.PSObject.Properties) {
                if ($prop.Name -eq 'default') { continue }
                $actualTiers[$prop.Name] = [string]$prop.Value
            }
            Test-MapEqual -Left $expectedTiers -Right $actualTiers -Label "tokens.$name.tiers" -Diffs $diffs
        }

        $productCarriers = $appearance.carriers
        foreach ($name in @($carriers.Keys)) {
            $declared = $carriers[$name]
            $nodeCarrier = $null
            if ($null -ne $productCarriers -and $productCarriers.PSObject.Properties.Name.Contains($name)) { $nodeCarrier = $productCarriers.$name }
            if ($null -eq $nodeCarrier) { $diffs.Add("carriers 缺记录 '$name'"); continue }
            if ([string]$nodeCarrier.id -ne $declared.Id) { $diffs.Add("carriers.$name.id 声明='$($declared.Id)' 产物='$($nodeCarrier.id)'") }
            if ([string]$nodeCarrier.dialect -ne $declared.Dialect) { $diffs.Add("carriers.$name.dialect 声明='$($declared.Dialect)' 产物='$($nodeCarrier.dialect)'") }
            Test-MapEqual -Left $declared.Caps -Right (ConvertTo-OrderedStringMap -Node $nodeCarrier.caps) -Label "carriers.$name.caps" -Diffs $diffs
        }
        if ($null -ne $productCarriers) {
            foreach ($name in @($productCarriers.PSObject.Properties.Name)) {
                if (-not $carriers.Contains($name)) { $diffs.Add("carriers 产物多记录 '$name'（声明未写）") }
            }
        }

        foreach ($d in $diffs) {
            $localViolations.Add("[GL4] 声明与产物不一致：$d（code: 待登记 glass-declaration-product-drift）")
        }
        $actual['parity.diffs'] = $diffs.Count
        & $detail ("[GL4] 玻璃面声明↔产物 差异 {0} 条（settings/profiles/materials/glass_* tokens/carriers）" -f $diffs.Count)
    }
    elseif ($null -eq $product) {
        $localViolations.Add('[GL4] 产物不可用；声明↔产物对拍不可判定（不可判定 ≠ 通过）')
    }

    # ---------------- GL5 词表归属 ----------------
    $vocabulary = New-OrdinalSet
    $registryKeys = New-OrdinalSet
    $expectedMinimum = 0

    if (& $needed 'Reason') {
        foreach ($m in [regex]::Matches($Texts['Reason'], 'SurfaceReason\.(?<n>\w+)\s*=>\s*"(?<c>[^"]+)"')) {
            [void]$vocabulary.Add($m.Groups['c'].Value)
        }
    }
    if (& $needed 'Registry') {
        try {
            $registry = $Texts['Registry'] | ConvertFrom-Json
            foreach ($carrier in @($registry.carriers)) {
                if ([string]$carrier.id -ne 'surface.degrade-reasons') { continue }
                if ($carrier.PSObject.Properties.Name.Contains('scope') -and $carrier.scope.PSObject.Properties.Name.Contains('expectedMinimum')) {
                    $expectedMinimum = [int]$carrier.scope.expectedMinimum
                }
                foreach ($key in @($carrier.requiredKeys)) { [void]$registryKeys.Add([string]$key) }
            }
        }
        catch {
            $localViolations.Add("[GL5] 词表登记不是合法 JSON（code: program-unavailable）：$($_.Exception.Message)")
        }
    }

    $state.VocabSize = $vocabulary.Count
    $state.RegistrySize = $registryKeys.Count
    $actual['vocabulary.codes'] = $vocabulary.Count
    $actual['registry.keys'] = $registryKeys.Count

    if ($vocabulary.Count -gt 0 -and $registryKeys.Count -gt 0) {
        if ($expectedMinimum -gt 0 -and $vocabulary.Count -lt $expectedMinimum) {
            $localViolations.Add("[GL5] SurfaceReasonCode 词表只有 $($vocabulary.Count) 条，低于登记下限 $expectedMinimum（词表被整体缩小）")
        }
        foreach ($code in @($registryKeys | Sort-Object)) {
            if (-not $vocabulary.Contains($code)) {
                $localViolations.Add("[GL5] 登记表有而 SurfaceReasonCode 无：$code（两套词表分叉）")
            }
        }
        foreach ($code in @($vocabulary | Sort-Object)) {
            if (-not $registryKeys.Contains($code)) {
                $localViolations.Add("[GL5] SurfaceReasonCode 有而登记表无：$code（新码未登记）")
            }
        }

        # 本门复用的既有码（新判定码一律从这里取；取不到就列入待登记，禁自拼）
        $existingMap = [ordered]@{
            'GL0'  = 'program-unavailable'
            'GL1a' = 'contract-declared-not-delivered'
            'GL1b' = 'contract-consumed-not-declared'
        }
        foreach ($id in @($existingMap.Keys)) {
            $code = [string]$existingMap[$id]
            if (-not $vocabulary.Contains($code)) {
                $localViolations.Add("[GL5] $id 复用的判定码 '$code' 不在 SurfaceReasonCode 词表中")
            }
            if (-not $registryKeys.Contains($code)) {
                $localViolations.Add("[GL5] $id 复用的判定码 '$code' 不在 surface.degrade-reasons 登记表中")
            }
        }
        $state.ExistingCodes = @($existingMap.Values)
        $state.PendingCodes = @(
            'glass-delivery-cell-provenance-missing',
            'glass-delivery-assumed-cell-growth',
            'glass-declaration-product-drift',
            'glass-gate-code-undeclared'
        )
        & $detail ("[GL5] 词表 SurfaceReasonCode={0} 登记表 requiredKeys={1}（下限 {2}）｜本门复用既有码：{3}" -f `
            $vocabulary.Count, $registryKeys.Count, $expectedMinimum, ($existingMap.Values -join ','))
        & $detail ('[GL5] 待登记（本门**不**当作已注册码发射）：' + ($state.PendingCodes -join ' | '))
    }
    else {
        $localViolations.Add('[GL5] 词表或登记表不可用；归属判定不可判定（不可判定 ≠ 通过）')
    }

    return [pscustomobject]@{
        Violations = $localViolations
        Lines      = $lines
        Actual     = $actual
        State      = $state
    }
}

# System.Text.Json 默认转义的最小复刻（仅 ASCII 可打印串；产物含其它字符时 GL4 fail-closed）
function ConvertTo-JsonCompact {
    param($Value)
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [string]) {
        $sb = New-Object System.Text.StringBuilder
        foreach ($ch in $Value.ToCharArray()) {
            $code = [int]$ch
            if ($ch -eq '"') { [void]$sb.Append('\"') }
            elseif ($ch -eq '\') { [void]$sb.Append('\\') }
            elseif ($code -lt 0x20 -or $code -gt 0x7e) { [void]$sb.Append(('\u{0:x4}' -f $code)) }
            elseif ($ch -eq '<' -or $ch -eq '>' -or $ch -eq '&' -or $ch -eq "'") { [void]$sb.Append(('\u{0:x4}' -f $code)) }
            else { [void]$sb.Append($ch) }
        }
        return '"' + $sb.ToString() + '"'
    }
    if ($Value -is [bool]) { return $(if ($Value) { 'true' } else { 'false' }) }
    if ($Value -is [array]) {
        $parts = New-Object System.Collections.Generic.List[string]
        foreach ($item in $Value) { $parts.Add((ConvertTo-JsonCompact -Value $item)) }
        return '[' + ($parts -join ',') + ']'
    }
    if ($Value -is [System.Management.Automation.PSCustomObject]) {
        $parts = New-Object System.Collections.Generic.List[string]
        foreach ($prop in $Value.PSObject.Properties) {
            $parts.Add((ConvertTo-JsonCompact -Value $prop.Name) + ':' + (ConvertTo-JsonCompact -Value $prop.Value))
        }
        return '{' + ($parts -join ',') + '}'
    }
    return [string]$Value
}

# ============================================================================
# 负向验证（临时目录；不触碰仓库文件）
# ============================================================================

function Invoke-NegativeControl {
    param([string]$RepoRoot, [hashtable]$Texts)

    $cases = New-Object System.Collections.Generic.List[object]
    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('glass-gate-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

    try {
        # GL1：意图改 all ⇒ 结构槽容量不含 backdrop ⇒ 意图落空
        $declMut = Join-Path $tempRoot 'appearance.ushar'
        $declText = [IO.File]::ReadAllText($inputs.Declaration)
        $mutated = [regex]::Replace($declText, '(key=glass_intent[\s\S]*?value = ")surfaces(")', '${1}all${2}')
        if ($mutated -eq $declText) { throw 'GL1 负向样本构造失败（未命中 glass_intent 的 surfaces 值）' }
        [IO.File]::WriteAllText($declMut, $mutated)
        $cases.Add([pscustomobject]@{ Id = 'GL1'; Declaration = $declMut })

        # GL2：把兑现兜底证据指向不存在的源码位置 ⇒ 来源不可核对
        $lookMut = Join-Path $tempRoot 'SurfaceGlassLookTable.cs'
        $lookText = [IO.File]::ReadAllText($inputs.LookTable)
        $mutated = [regex]::Replace($lookText, '"assumed:Frame/CsharpPrj/Share/Frameworks/SurfacePaint/SurfacePaintEngine\.cs:320-345"', '"assumed:Frame/NoSuch/GlassEvidence.cs:1-2"')
        if ($mutated -eq $lookText) { throw 'GL2 负向样本构造失败（未命中 CPU 非 blur 证据）' }
        [IO.File]::WriteAllText($lookMut, $mutated)
        $cases.Add([pscustomobject]@{ Id = 'GL2'; LookTable = $lookMut })

        # GL3：基线 assumed 格数调低 ⇒ 只减不增被违反
        $baseMut = Join-Path $tempRoot 'baseline.json'
        $baseText = [IO.File]::ReadAllText($inputs.Baseline)
        $mutated = [regex]::Replace($baseText, '("winforms/cpu"\s*:\s*)\d+', '${1}1')
        if ($mutated -eq $baseText) { throw 'GL3 负向样本构造失败（未命中 winforms/cpu 计数）' }
        [IO.File]::WriteAllText($baseMut, $mutated)
        $cases.Add([pscustomobject]@{ Id = 'GL3'; Baseline = $baseMut })

        # GL4：产物 glass_intent 改 all ⇒ 与声明 surfaces 不一致
        $prodMut = Join-Path $tempRoot 'surface.generated.json'
        $prodText = [IO.File]::ReadAllText($inputs.Product)
        $mutated = [regex]::Replace($prodText, '("glass_intent"\s*:\s*")surfaces(")', '${1}all${2}')
        if ($mutated -eq $prodText) { throw 'GL4 负向样本构造失败（未命中产物 glass_intent 值）' }
        [IO.File]::WriteAllText($prodMut, $mutated)
        $cases.Add([pscustomobject]@{ Id = 'GL4'; Product = $prodMut })

        # GL5：删除一个被复用的码 ⇒ 词表/登记分叉
        $reasonMut = Join-Path $tempRoot 'SurfaceReason.cs'
        $reasonText = [IO.File]::ReadAllText($inputs.Reason)
        $mutated = [regex]::Replace($reasonText, '(?m)^\s*SurfaceReason\.PlanProgramUnavailable\s*=>\s*"program-unavailable",\s*$', '')
        if ($mutated -eq $reasonText) { throw 'GL5 负向样本构造失败（未命中 program-unavailable 映射）' }
        [IO.File]::WriteAllText($reasonMut, $mutated)
        $cases.Add([pscustomobject]@{ Id = 'GL5'; Reason = $reasonMut })

        $results = New-Object System.Collections.Generic.List[string]
        $failed = 0
        foreach ($case in $cases) {
            $probe = @{
                Declaration = $inputs.Declaration
                Product     = $inputs.Product
                Baseline    = $inputs.Baseline
                Contract    = $inputs.Contract
                LookTable   = $inputs.LookTable
                Spec        = $inputs.Spec
                Reason      = $inputs.Reason
                Registry    = $inputs.Registry
            }
            foreach ($prop in $case.PSObject.Properties) {
                if ($prop.Name -eq 'Id') { continue }
                $probe[$prop.Name] = [string]$prop.Value
            }

            $probeTexts = New-OrdinalMap
            foreach ($key in $probe.Keys) {
                if (Test-Path -LiteralPath $probe[$key] -PathType Leaf) { $probeTexts[$key] = [IO.File]::ReadAllText($probe[$key]) }
            }
            $probeErrors = New-Object System.Collections.Generic.List[string]
            foreach ($key in $probe.Keys) {
                if (-not $probeTexts.ContainsKey($key)) { $probeErrors.Add("输入缺失（$key）：$($probe[$key])") }
            }

            $result = Invoke-GlassJudgments -Texts $probeTexts -Paths $probe -ReadErrors $probeErrors -RepoRoot $RepoRoot -Quiet:$true
            $hit = @($result.Violations | Where-Object { $_.StartsWith("[$($case.Id)]", [StringComparison]::Ordinal) })
            if ($hit.Count -gt 0) {
                $results.Add("  NC $($case.Id)：PASS（判红 $($hit.Count) 条，样本 '$($hit[0])'）")
            }
            else {
                $failed++
                $results.Add("  NC $($case.Id)：FAIL（制造了漂移但未判红）")
            }
        }

        foreach ($line in $results) { Write-Host $line -ForegroundColor $(if ($line -like '*FAIL*') { 'Yellow' } else { 'Gray' }) }
        if ($failed -gt 0) {
            Add-GateViolation -Id 'GL-NC' -Message "负向验证 $failed 例未判红（门禁对漂移不敏感）" -Violations $violations
        }
    }
    finally {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ============================================================================
# 主流程
# ============================================================================

$result = Invoke-GlassJudgments -Texts $texts -Paths $inputs -ReadErrors $readErrors -RepoRoot $Root

foreach ($line in $result.Lines) { Write-Host $line -ForegroundColor Gray }
foreach ($v in $result.Violations) { $violations.Add($v) }

# 便于机器读取的三数
$assumedKeys = @('html/css', 'winforms/cpu', 'winforms/engine')
$assumedSummary = foreach ($k in $assumedKeys) {
    if ($result.State.AssumedCounts.Contains($k)) { "$k=$($result.State.AssumedCounts[$k])" } else { "$k=（未产出）" }
}
Write-Host ("[GL3] 三数：{0}" -f ($assumedSummary -join '｜')) -ForegroundColor Cyan

if ($NegativeControl) {
    Write-Host ''
    Write-Host '负向验证（临时副本，不触碰仓库文件）' -ForegroundColor Cyan
    Invoke-NegativeControl -RepoRoot $Root -Texts $texts
}

$repro = "pwsh -NoProfile -File `"$PSScriptRoot\Test-GlassLayerConsistency.ps1`" -Root `"$Root`"" + $(if ($Check) { ' -Check' } else { '' })
$artifact = 'Docs/analysis/2026/11/14/2026-11-14-全局玻璃模式实施/12-三层一致性门禁.md'

if ($ShowDetail) {
    Write-Host ''
    Write-Host '判据摘要' -ForegroundColor Cyan
    Write-Host '  GL1 意图↔容量：意图玻璃槽 ⇒ 容量必须含 backdrop（结构例外表为可枚举白名单）' -ForegroundColor Gray
    Write-Host '  GL2 容量↔兑现：每格必须有 declared:/assumed: 来源；assumed 必须可定位到源码行' -ForegroundColor Gray
    Write-Host '  GL3 assumed 格数：只减不增（基线 = Share\Ui\glass-consistency.baseline.json）' -ForegroundColor Gray
    Write-Host '  GL4 声明↔产物：fingerprint 自洽 + 玻璃面逐字对拍' -ForegroundColor Gray
    Write-Host '  GL5 词表归属：复用 SurfaceReasonCode；缺码只列待登记' -ForegroundColor Gray
}

Write-GateVerdict -Violations $violations -Check:$Check -Key 'GlassLayerConsistency' `
    -Actual $result.Actual `
    -Hint 'GL1 意图↔容量 / GL2 容量↔兑现 / GL3 assumed 只减不增 / GL4 声明↔产物 / GL5 词表归属' `
    -Repro $repro -Artifact $artifact
