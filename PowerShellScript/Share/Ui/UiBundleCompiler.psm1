#requires -Version 7.0
<#
.SYNOPSIS
    UI 声明单源编译器（唯一入口 → 唯一产物 → 唯一基线）。

.DESCRIPTION
    职责边界（三件产出，无第四件）：
      Config\ui\ui.entry.ushar        → 解析 include / pipeline / knownMissing 指令（唯一手写入口）
      Config\ui\dist\ui.generated.json → ui-declaration-v2 聚合产物（带内容指纹）
      Config\ui\dist\ui.baseline.json  → 门禁基线投影（从同一指纹生成，只降不升）

    「稳定」判据 = 产物文本逐字节可复算：指纹只吃「入口 + 各分节」的内容 SHA256，
    与生成时间 / 机器 / 文件 mtime 无关（禁 mtime / 执行者叙述作指纹载体）。

.NOTES
    唯一实现纪律：本模块是 include 解析、指纹合成、产物序列化的**唯一**实现；
    生成器 Generate-UiBundle.ps1、盘点器 Get-UiInventory.ps1、门禁 Check-UiBundleSingle.ps1
    都只调用本模块，不复制解析逻辑（Strategy.SingleImplementation）。
#>

Set-StrictMode -Version Latest

$script:EntryRelativePath = 'Config\ui\ui.entry.ushar'
$script:GeneratedRelativePath = 'Config\ui\dist\ui.generated.json'
$script:BaselineRelativePath = 'Config\ui\dist\ui.baseline.json'
$script:InventoryRelativePath = 'Config\ui\dist\ui.inventory.json'
$script:SlotsCsRelativePath = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceSlots.g.cs'
$script:SlotNamesCsRelativePath = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceSlotNames.cs'
$script:SchemaGenerated = 'ui-declaration-v2'
$script:SchemaBaseline = 'ui-baseline-v1'
$script:SchemaInventory = 'ui-inventory-v1'
$script:GeneratorId = 'ui-bundle-compiler/1'

# 运行期表（M2/M3/M4 的重构对象）：盘点面只做「符号出现次数」的结构计数，不做语义判定。
$script:RuntimeTables = @(
    @{ Symbol = 'SurfaceNodeMatrix'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceNodeMatrix.cs'; Role = 'slots.matrix-source' }
    @{ Symbol = 'SurfaceSlotNames'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceSlotNames.cs'; Role = 'slots.name-source' }
    @{ Symbol = 'SurfaceRolePolicy'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceRolePolicy.cs'; Role = 'slots.role-policy' }
    @{ Symbol = 'SurfacePlanBundle'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfacePlanBundle.cs'; Role = 'slots.role-plan-source' }
    @{ Symbol = 'SurfaceResolver'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Resolution\SurfaceResolver.cs'; Role = 'slots.derived-source' }
    @{ Symbol = 'SurfaceCapabilityContract'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceDeclare\Surface\Model\SurfaceCapabilityContract.cs'; Role = 'carriers.caps-source' }
    @{ Symbol = 'SurfaceGlassLookTable'; Path = 'Frame\CsharpPrj\Plate\Surface\SurfaceGlassLookTable.cs'; Role = 'materials.optics-source' }
    @{ Symbol = 'SurfaceMaterialFace'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceMaterialFace.cs'; Role = 'materials.face-source' }
    @{ Symbol = 'SurfaceCompositionRoot'; Path = 'Frame\CsharpPrj\Share\Frameworks\SurfacePaint\SurfaceVolume\SurfaceCompositionRoot.cs'; Role = 'pipeline.mode-source' }
)

# ── 声明面注册（DF1/DF2/DF6）──
# 单源 = Baselines\Declarations\DeclarationFaces.psd1：faceId → 算法 id；角色闭词表；运行角色永不参与指纹。
$script:DeclarationFaceRegistryPath = 'Frame\PowerShellScript\Baselines\Declarations\DeclarationFaces.psd1'
$script:DeclarationFaceRegistry = $null

function Get-UiDeclarationFaceRegistry {
    <#
    .SYNOPSIS
        读取声明面注册表（单源；禁在调用点手写 faceId/algorithmId/角色词）。
    #>
    if ($null -ne $script:DeclarationFaceRegistry) { return $script:DeclarationFaceRegistry }

    $path = Join-Path (Get-UiRepoRoot -Start $PSScriptRoot) $script:DeclarationFaceRegistryPath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw ("declaration-face-registry-missing: {0}（禁以空表静默降级）" -f $path)
    }

    $script:DeclarationFaceRegistry = Import-PowerShellDataFile -LiteralPath $path
    return $script:DeclarationFaceRegistry
}

function Get-UiFreshnessVerdictWord {
    <#
    .SYNOPSIS
        判定词单源（Baselines\Ui\FreshnessVerdict.psd1）：原因码 → 受控判定词。
    #>
    param([Parameter(Mandatory)][string]$ReasonCode)

    $path = Join-Path (Get-UiRepoRoot -Start $PSScriptRoot) 'Frame\PowerShellScript\Baselines\Ui\FreshnessVerdict.psd1'
    $table = Import-PowerShellDataFile -LiteralPath $path
    $map = $table.ReasonCodes
    if (-not $map.ContainsKey($ReasonCode)) {
        throw ("freshness-reason-code-unregistered: {0}（单源 = {1}）" -f $ReasonCode, $path)
    }

    return [string]$map[$ReasonCode]
}

function Get-UiFreshnessStateWord {
    <#
    .SYNOPSIS
        判定词单源（FreshnessVerdict.psd1）：按状态名取受控词（存在性校验，禁手写字面量）。
    #>
    param([Parameter(Mandatory)][string]$Name)

    $path = Join-Path (Get-UiRepoRoot -Start $PSScriptRoot) 'Frame\PowerShellScript\Baselines\Ui\FreshnessVerdict.psd1'
    $table = Import-PowerShellDataFile -LiteralPath $path
    $word = @($table.States | Where-Object { [string]$_ -eq $Name })
    if ($word.Count -ne 1) {
        throw ("freshness-state-unregistered: {0}（单源 = {1}）" -f $Name, $path)
    }

    return [string]$word[0]
}

function Get-UiRecordDiagnosticSummary {
    <#
    .SYNOPSIS
        汇总生成记录中的诊断条目；错误数与“有警告的条目数”分开，不把 warning 数当错误。
    #>
    param([AllowNull()]$Record)

    if ($null -eq $Record -or $null -eq $Record.PSObject.Properties['toolDiagnostics']) {
        return [pscustomobject]@{ ErrorCount = 0; WarningCount = 0; State = 'not-recorded'; Entries = @() }
    }

    $errorCount = 0
    $warningCount = 0
    $entries = @($Record.toolDiagnostics)
    foreach ($entry in $entries) {
        if ($null -eq $entry) { continue }
        $errors = 0
        if ($null -ne $entry.PSObject.Properties['errors']) { [void][int]::TryParse([string]$entry.errors, [ref]$errors) }
        if ($errors -gt 0) { $errorCount += $errors; continue }
        $warnings = 0
        if ($null -ne $entry.PSObject.Properties['warnings']) { [void][int]::TryParse([string]$entry.warnings, [ref]$warnings) }
        if ($warnings -gt 0) { $warningCount++ }
    }
    $state = if ($errorCount -gt 0) { 'errors' } elseif ($warningCount -gt 0) { 'warnings' } else { 'clean' }
    return [pscustomobject]@{
        ErrorCount   = $errorCount
        WarningCount = $warningCount
        State        = $state
        Entries      = $entries
    }
}

function Get-UiVerificationStatus {
    <#
    .SYNOPSIS
        分离“产物可复算且新鲜”与“生成器诊断干净”；非 enforce 诊断不改变构建退出语义。
    #>
    param(
        [AllowEmptyCollection()][object[]]$Drift = @(),
        [AllowEmptyCollection()][object[]]$Unavailable = @(),
        [AllowEmptyCollection()][object[]]$Warnings = @(),
        [int]$ErrorDiagnosticCount = 0,
        [int]$WarningDiagnosticCount = 0
    )

    $driftCount = @($Drift).Count
    $unavailableCount = @($Unavailable).Count
    $outputFresh = ($driftCount -eq 0 -and $unavailableCount -eq 0)
    $outputAvailable = ($unavailableCount -eq 0)
    $diagnosticsClean = ($ErrorDiagnosticCount -eq 0)
    $diagnosticState = if ($ErrorDiagnosticCount -gt 0) { 'errors' }
        elseif ($WarningDiagnosticCount -gt 0 -or @($Warnings).Count -gt 0) { 'warnings' }
        else { 'clean' }
    $outputWord = if ($outputFresh) { 'Fresh' } elseif ($outputAvailable) { 'Stale' } else { 'Unrecorded' }
    $diagnosticWord = if ($diagnosticState -eq 'errors') { "errors($ErrorDiagnosticCount)" }
        elseif ($diagnosticState -eq 'warnings') { "warnings($(if ($WarningDiagnosticCount -gt 0) { $WarningDiagnosticCount } else { @($Warnings).Count }))" }
        else { 'clean' }

    return [pscustomobject]@{
        OutputFresh          = $outputFresh
        OutputAvailable      = $outputAvailable
        DiagnosticsClean     = $diagnosticsClean
        DiagnosticState      = $diagnosticState
        ErrorDiagnosticCount = $ErrorDiagnosticCount
        WarningDiagnosticCount = $WarningDiagnosticCount
        Summary              = ("outputs={0}; diagnostics={1}" -f $outputWord, $diagnosticWord)
    }
}

function Resolve-UiFingerprintConfigPath {
    <#
    .SYNOPSIS
        解析「期望指纹」配置落点（DF3）：<DataRoot>\UI\ui.bundle.fingerprint.json。
    .DESCRIPTION
        DataRoot 优先级：显式 -DataRoot → WF_DATA_ROOT → <repo>\Data（与 Frame 独立运行口径一致）。
        Frame 不 import Projects；构建层负责用 DataRoot.psm1 解析后传入。
    #>
    param([string]$Root = '', [string]$DataRoot = '')

    if ([string]::IsNullOrWhiteSpace($Root)) { $Root = Get-UiRepoRoot -Start $PSScriptRoot }
    $resolvedDataRoot = if (-not [string]::IsNullOrWhiteSpace($DataRoot)) {
        $DataRoot
    }
    elseif (-not [string]::IsNullOrWhiteSpace($env:WF_DATA_ROOT)) {
        $env:WF_DATA_ROOT
    }
    else {
        Join-Path $Root 'Data'
    }

    $registry = Get-UiDeclarationFaceRegistry
    $relative = [string]$registry.Faces['ui.bundle'].ExpectedConfig
    if ([string]::IsNullOrWhiteSpace($relative)) {
        throw 'ui.bundle 未登记 ExpectedConfig（DF3 落点不可判）'
    }

    $relative = ($relative -replace '/', '\') -replace '^Data\\', ''
    return [IO.Path]::GetFullPath((Join-Path $resolvedDataRoot $relative))
}

function Test-UiRuntimeRole {
    <#
    .SYNOPSIS
        角色是否为运行角色（DF2：运行角色永不参与指纹）。
    #>
    param([AllowEmptyCollection()][string[]]$Roles = @())

    $runtimeRoles = @((Get-UiDeclarationFaceRegistry).Roles.Runtime)
    return @($Roles | Where-Object { $runtimeRoles -contains $_ }).Count -gt 0
}

function Get-UiFingerprintFromPairs {
    <#
    .SYNOPSIS
        path-sha256 口径复算（唯一 PS 实现；一致性向量直接调用本函数）。
    .DESCRIPTION
        SHA256(join("\n", sortOrdinal("path|digest"* )))；entry 行与分节行同一口径。
        分节过滤（运行角色 / optional 缺失）由调用方完成，本函数不解释角色。
    #>
    param(
        [Parameter(Mandatory)][string]$EntryPath,
        [Parameter(Mandatory)][AllowEmptyString()][string]$EntryDigest,
        [AllowEmptyCollection()][object[]]$Sections = @()
    )

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add(('{0}|{1}' -f ($EntryPath -replace '\\', '/'), $EntryDigest))
    foreach ($section in $Sections) {
        $lines.Add(('{0}|{1}' -f ([string]$section.Path -replace '\\', '/'), [string]$section.Digest))
    }

    $payload = (($lines | Sort-Object -CaseSensitive) -join "`n")
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Get-UiRepoRoot {
    <#
    .SYNOPSIS
        向上定位仓库根（同时含 Frame\ 与 Projects\ 的目录；与深度无关）。
    #>
    param([string]$Start = '')

    $probe = if ([string]::IsNullOrWhiteSpace($Start)) { $PSScriptRoot } else { $Start }
    while (-not [string]::IsNullOrWhiteSpace($probe)) {
        if ((Test-Path -LiteralPath (Join-Path $probe 'Frame')) -and (Test-Path -LiteralPath (Join-Path $probe 'Projects'))) {
            return $probe.TrimEnd([char[]]@('\', '/'))
        }
        $parent = Split-Path -Parent $probe
        if ($parent -eq $probe) { break }
        $probe = $parent
    }
    throw "UiBundleCompiler 未定位仓库根（起点：$Start；期望同时含 Frame\ 与 Projects\ 的目录）"
}

function Get-UiFileSha256 {
    <#
    .SYNOPSIS
        内容指纹（SHA256，小写 hex）。载体 = 文件字节，非 mtime。
    #>
    param([Parameter(Mandatory)][string]$Path)

    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try { return ([System.BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
        finally { $sha.Dispose() }
    }
    finally { $stream.Dispose() }
}

function ConvertFrom-UiDirectiveArgs {
    <#
    .SYNOPSIS
        解析指令尾的 key=value 串（值可加引号含空格）。返回有序字典。
    #>
    param([string]$Text)

    $result = [ordered]@{}
    if ([string]::IsNullOrWhiteSpace($Text)) { return $result }

    foreach ($m in [regex]::Matches($Text, '(?<key>[A-Za-z][\w.-]*)=(?:"(?<quoted>[^"]*)"|(?<plain>[^\s]+))')) {
        $value = if ($m.Groups['quoted'].Success) { $m.Groups['quoted'].Value } else { $m.Groups['plain'].Value }
        $result[$m.Groups['key'].Value] = $value
    }
    return $result
}

function Read-UiEntryManifest {
    <#
    .SYNOPSIS
        读取唯一入口并解析为清单（不读分节内容；只做存在性与指令解析）。

    .OUTPUTS
        pscustomobject：Root / EntryPath / EntryRelativePath / EntrySha256 / Bundle /
        IncludeOrder / Includes[] / Pipeline / KnownMissing[] / Errors[]
    #>
    param([string]$Root = '')

    if ([string]::IsNullOrWhiteSpace($Root)) { $Root = Get-UiRepoRoot }
    $Root = $Root.TrimEnd([char[]]@('\', '/'))
    $entryPath = Join-Path $Root $script:EntryRelativePath

    $manifest = [pscustomobject]@{
        Root              = $Root
        EntryPath         = $entryPath
        EntryRelativePath = $script:EntryRelativePath
        EntrySha256       = ''
        Bundle            = $false
        IncludeOrder      = 'declared'
        Includes          = @()
        Slots             = @()
        SurfaceSlots      = @()
        ContainerSlots    = @()
        Pipeline          = [ordered]@{}
        KnownMissing      = @()
        Errors            = @()
    }

    $errors = [System.Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $entryPath)) {
        $errors.Add("[UB1] 唯一入口缺失：$($script:EntryRelativePath)")
        $manifest.Errors = $errors.ToArray()
        return $manifest
    }

    $manifest.EntrySha256 = Get-UiFileSha256 -Path $entryPath
    $text = [System.IO.File]::ReadAllText($entryPath)
    $includes = [System.Collections.Generic.List[object]]::new()
    $slotRows = [System.Collections.Generic.List[object]]::new()
    $surfaceSlotRows = [System.Collections.Generic.List[object]]::new()
    $containerSlotRows = [System.Collections.Generic.List[object]]::new()
    $knownMissing = [System.Collections.Generic.List[object]]::new()
    $pipeline = [ordered]@{}
    $bundleCount = 0

    foreach ($line in ($text -split "\r?\n")) {
        $m = [regex]::Match($line, '^\s*#\s*@(?<kind>[A-Za-z]+)\b(?<rest>.*)$')
        if (-not $m.Success) { continue }

        $kind = $m.Groups['kind'].Value
        $args = ConvertFrom-UiDirectiveArgs -Text $m.Groups['rest'].Value

        switch ($kind) {
            'bundle' {
                $bundleCount++
                if ($args.Contains('include-order')) { $manifest.IncludeOrder = $args['include-order'] }
            }
            'include' {
                if (-not $args.Contains('path') -or [string]::IsNullOrWhiteSpace([string]$args['path'])) {
                    $errors.Add('[UB2] @include 缺 path 键（指令不可判）')
                    continue
                }
                $rel = ([string]$args['path']).Trim().Replace('/', '\')
                $abs = Join-Path $Root $rel
                $roles = @()
                if ($args.Contains('roles') -and -not [string]::IsNullOrWhiteSpace([string]$args['roles'])) {
                    $roles = @(([string]$args['roles']).Split(',', [System.StringSplitOptions]::RemoveEmptyEntries) | ForEach-Object { $_.Trim() })
                }
                $optional = ($args.Contains('optional') -and ([string]$args['optional'] -in @('true', '1', 'yes')))
                $knownCompat = if ($args.Contains('known-compat')) { [string]$args['known-compat'] } else { '' }
                $exists = Test-Path -LiteralPath $abs

                # DF2 纯度：角色决定身份（禁由 optional / known-compat 猜测「这个文件算不算声明」）。
                $registry = Get-UiDeclarationFaceRegistry
                $declarationRoles = @($registry.Roles.Declaration)
                $runtimeRoles = @($registry.Roles.Runtime)
                $unknownRoles = @($roles | Where-Object { ($declarationRoles -notcontains $_) -and ($runtimeRoles -notcontains $_) })
                if ($unknownRoles.Count -gt 0) {
                    $errors.Add(("[I1] 角色词未登记：{0} → {1}（闭词表单源 = {2}）" -f $rel, ($unknownRoles -join ','), $script:DeclarationFaceRegistryPath))
                }

                $runtimeHits = @($roles | Where-Object { $runtimeRoles -contains $_ })
                $declarationHits = @($roles | Where-Object { $declarationRoles -contains $_ })
                $isRuntime = ($runtimeHits.Count -gt 0)
                $relNorm = ($rel -replace '\\', '/')
                if ($isRuntime -and $declarationHits.Count -gt 0) {
                    $errors.Add(("[I1] 分节同时标注声明角色与运行角色：{0}（声明面与运行域必须分离）" -f $relNorm))
                }
                if (-not $isRuntime -and $relNorm -like 'Data/*') {
                    $errors.Add(("[I1] ANTI-DECLARATION-IMPURITY：运行根文件登记为声明分节：{0}（须标运行角色 userState|telemetry|session，或移出入口）" -f $relNorm))
                }

                if (-not $exists -and -not $optional) {
                    $errors.Add("[UB2] include 缺失（非 optional）：$rel")
                }

                $includes.Add([pscustomobject]@{
                        Path        = $rel
                        Absolute    = $abs
                        Roles       = $roles
                        Optional    = $optional
                        KnownCompat = $knownCompat
                        Exists      = $exists
                        IsRuntime   = $isRuntime
                        Sha256      = if ($exists) { Get-UiFileSha256 -Path $abs } else { '' }
                        Bytes       = if ($exists) { (Get-Item -LiteralPath $abs).Length } else { 0 }
                    })
            }
            'pipeline' {
                foreach ($key in $args.Keys) { $pipeline[$key] = $args[$key] }
            }
            'slot' {
                $slotName = if ($args.Contains('slot')) { [string]$args['slot'] } else { '' }
                if ([string]::IsNullOrWhiteSpace($slotName)) { $errors.Add('[UB8] @slot 缺 slot 键（矩阵行不可判）'); continue }
                $slotRows.Add([pscustomobject]@{
                        Slot    = $slotName
                        Tier    = if ($args.Contains('tier')) { [string]$args['tier'] } else { 'any' }
                        Role    = if ($args.Contains('role')) { [string]$args['role'] } else { '' }
                        Edge    = if ($args.Contains('edge')) { [string]$args['edge'] } else { '' }
                        Render  = if ($args.Contains('render')) { [string]$args['render'] } else { '' }
                        Surface = if ($args.Contains('surface')) { [string]$args['surface'] } else { '' }
                    })
            }
            'surfaceSlot' {
                # 槽结构事实（唯一来源）：membership / 容量 / backdrop 判定 / 理由；缺键即生成失败。
                $sSlot = if ($args.Contains('slot')) { [string]$args['slot'] } else { '' }
                $sCapacity = if ($args.Contains('capacity')) { [string]$args['capacity'] } else { '' }
                $sBackdrop = if ($args.Contains('backdrop')) { [string]$args['backdrop'] } else { '' }
                $sReason = if ($args.Contains('reason')) { [string]$args['reason'] } else { '' }
                if ([string]::IsNullOrWhiteSpace($sSlot) -or [string]::IsNullOrWhiteSpace($sCapacity) -or [string]::IsNullOrWhiteSpace($sBackdrop)) {
                    $errors.Add('[UB10] @surfaceSlot 缺 slot/capacity/backdrop 键（槽结构事实不可判）')
                    continue
                }
                if ($sBackdrop -notin @('structural', 'glass-leaf', 'no-backdrop')) {
                    $errors.Add("[UB10] @surfaceSlot backdrop 非法：$sSlot/$sBackdrop（须 structural|glass-leaf|no-backdrop）")
                    continue
                }
                $surfaceSlotRows.Add([pscustomobject]@{
                        Slot     = $sSlot
                        Capacity = $sCapacity
                        Backdrop = $sBackdrop
                        Reason   = $sReason
                    })
            }
            'containerSlot' {
                $csSlot = if ($args.Contains('slot')) { [string]$args['slot'] } else { '' }
                $csMaterial = if ($args.Contains('material')) { [string]$args['material'] } else { '' }
                if ([string]::IsNullOrWhiteSpace($csSlot) -or [string]::IsNullOrWhiteSpace($csMaterial)) {
                    $errors.Add('[UB9] @containerSlot 缺 slot/material 键（派生槽不可判）')
                    continue
                }
                $containerSlotRows.Add([pscustomobject]@{ Slot = $csSlot; Material = $csMaterial })
            }
            'knownMissing' {
                $knownMissing.Add([pscustomobject]@{
                        Fact   = if ($args.Contains('fact')) { [string]$args['fact'] } else { '' }
                        Reason = if ($args.Contains('reason')) { [string]$args['reason'] } else { '' }
                        Gate   = if ($args.Contains('gate')) { [string]$args['gate'] } else { 'pending' }
                    })
            }
            default { }
        }
    }

    if ($bundleCount -eq 0) { $errors.Add('[UB1] 入口缺 @bundle entry 标记（唯一入口不可判）') }
    if ($bundleCount -gt 1) { $errors.Add("[UB1] 入口含 $bundleCount 个 @bundle 标记（同一文件重复声明）") }
    if ($includes.Count -eq 0) { $errors.Add('[UB6] 入口未登记任何分节（解析面坍缩 = 假绿）') }
    if ($pipeline.Count -eq 0) { $errors.Add('[UB7] 入口未声明 @pipeline（呈现模型无裁决输入）') }
    if ($slotRows.Count -eq 0) { $errors.Add('[UB8] 入口未登记任何 @slot 行（槽矩阵无标的）') }
    if ($containerSlotRows.Count -eq 0) { $errors.Add('[UB9] 入口未登记任何 @containerSlot 行（派生槽无标的）') }
    foreach ($row in $slotRows) {
        if ([string]::IsNullOrWhiteSpace($row.Role) -or [string]::IsNullOrWhiteSpace($row.Edge) -or [string]::IsNullOrWhiteSpace($row.Render)) {
            $errors.Add("[UB8] @slot 行不完整（role/edge/render 须全给）：$($row.Slot)|$($row.Tier)")
        }
        if ($row.Surface -notin @('surface', 'image', 'property', 'none')) {
            $errors.Add("[UB8] @slot surface 非法或缺省：$($row.Slot)|$($row.Tier)/'$($row.Surface)'（须 surface|image|property|none）")
        }
    }

    if ($surfaceSlotRows.Count -eq 0) { $errors.Add('[UB10] 入口未登记任何 @surfaceSlot 行（槽结构事实无标的）') }
    $slotNames = @($slotRows | ForEach-Object { [string]$_.Slot } | Sort-Object -Unique)
    $surfaceNames = @($surfaceSlotRows | ForEach-Object { [string]$_.Slot })
    foreach ($name in ($surfaceNames | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })) {
        $errors.Add("[UB10] @surfaceSlot 槽重复：$name（同一槽只能有一条结构事实）")
    }
    foreach ($name in $slotNames) {
        if ($surfaceNames -notcontains $name) { $errors.Add("[UB10] @slot 槽缺 @surfaceSlot 结构事实：$name") }
    }
    foreach ($name in $surfaceNames) {
        if ($slotNames -notcontains $name) { $errors.Add("[UB10] @surfaceSlot 指向未登记槽：$name") }
    }

    $manifest.Bundle = ($bundleCount -eq 1)
    $manifest.Includes = $includes.ToArray()
    $manifest.Slots = $slotRows.ToArray()
    $manifest.SurfaceSlots = $surfaceSlotRows.ToArray()
    $manifest.ContainerSlots = $containerSlotRows.ToArray()
    $manifest.Pipeline = $pipeline
    $manifest.KnownMissing = $knownMissing.ToArray()
    $manifest.Errors = $errors.ToArray()
    return $manifest
}

function Get-UiBundleFingerprint {
    <#
    .SYNOPSIS
        ui.bundle 声明指纹（DF1/DF2/DF6）：entry + 声明分节，ordinal 排序后 SHA256。

    .DESCRIPTION
        参与面 = entry + 声明分节（roles ∌ runtimeRoles ∧ ¬(optional ∧ ¬exists)）。
        运行角色分节永不参与（DF2）；非 optional 缺失分节以 'missing' 参与（删一条声明 ⇒ 指纹必变）。
        本函数是 path-sha256 的唯一 PS 实现；一致性向量经 Get-UiFingerprintFromPairs 对拍。
    #>
    param(
        [Parameter(Mandatory)]$Manifest,
        [string]$AlgorithmId = ''
    )

    $registry = Get-UiDeclarationFaceRegistry
    $declaredAlgorithm = [string]$registry.Faces['ui.bundle'].AlgorithmId
    if ([string]::IsNullOrWhiteSpace($AlgorithmId)) { $AlgorithmId = $declaredAlgorithm }
    if ($AlgorithmId -ne 'decl-face.path-sha256.v1' -or $declaredAlgorithm -ne $AlgorithmId) {
        throw ("ui-bundle-fingerprint-algorithm-mismatch: 请求 '{0}' / 注册 '{1}'（PS 侧实现 = decl-face.path-sha256.v1）" -f $AlgorithmId, $declaredAlgorithm)
    }

    $sections = [System.Collections.Generic.List[object]]::new()
    foreach ($inc in $Manifest.Includes) {
        $isRuntime = ($null -ne $inc.PSObject.Properties['IsRuntime']) -and [bool]$inc.IsRuntime
        if ($isRuntime) { continue }
        if ($inc.Optional -and -not $inc.Exists) { continue }
        $sections.Add([pscustomobject]@{
                Path   = [string]$inc.Path
                Digest = if ($inc.Exists) { [string]$inc.Sha256 } else { 'missing' }
            })
    }

    return Get-UiFingerprintFromPairs -EntryPath $Manifest.EntryRelativePath -EntryDigest $Manifest.EntrySha256 -Sections $sections.ToArray()
}

function Get-UiDeclaredFacts {
    <#
    .SYNOPSIS
        从分节文本抽取结构事实（record 表 / 角色→槽 / 令牌名）。纯正则，不解释语义。

    .DESCRIPTION
        载体 = 声明文本本身（结构事实），不读 C#、不读执行者叙述。
    #>
    param([Parameter(Mandatory)]$Manifest)

    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($inc in ($Manifest.Includes | Where-Object { $_.Exists -and $_.Path -like '*.ushar' })) {
        $text = [System.IO.File]::ReadAllText($inc.Absolute)
        $pattern = '\[Record\]\s+\w+\s*:\s*table=(?<table>\w+)\s*\|\s*key=(?<key>[^\r\n]+)[ \t]*(?:\r?\n[ \t]+name\s*=\s*"(?<name>[^"]*)")?[ \t]*(?:\r?\n[ \t]+value\s*=\s*"(?<value>[^"]*)")?'
        foreach ($m in [regex]::Matches($text, $pattern)) {
            $records.Add([pscustomobject]@{
                    Table = $m.Groups['table'].Value
                    Key   = $m.Groups['key'].Value.Trim()
                    Name  = if ($m.Groups['name'].Success) { $m.Groups['name'].Value } else { '' }
                    Value = if ($m.Groups['value'].Success) { $m.Groups['value'].Value } else { '' }
                    File  = ($inc.Path -replace '\\', '/')
                })
        }
    }

    $roleSlots = [ordered]@{}
    foreach ($r in $records) {
        if ($r.Key -match '^role_(?<role>[A-Za-z0-9_]+)_slot$' -and -not [string]::IsNullOrWhiteSpace($r.Value)) {
            $roleSlots[$Matches['role']] = $r.Value
        }
    }

    return [pscustomobject]@{
        Records   = $records.ToArray()
        RoleSlots = $roleSlots
        Tokens    = @($records | Where-Object { $_.Table -eq 'SurfaceToken' } | ForEach-Object { $_.Name } | Sort-Object -Unique)
        Materials = @($records | Where-Object { $_.Table -eq 'SurfaceMaterial' } | ForEach-Object { $_.Name } | Sort-Object -Unique)
        Profiles  = @($records | Where-Object { $_.Table -eq 'SurfaceProfile' } | ForEach-Object { $_.Name } | Sort-Object -Unique)
        Carriers  = @($records | Where-Object { $_.Table -eq 'SurfaceCarrier' } | ForEach-Object { $_.Name } | Sort-Object -Unique)
    }
}

function New-UiGeneratedArtifact {
    <#
    .SYNOPSIS
        产出 ui-declaration-v2 文本（compact JSON，稳定序）。

    .OUTPUTS
        pscustomobject：Text / Fingerprint / Counts / Facts
    #>
    param([Parameter(Mandatory)]$Manifest)

    $facts = Get-UiDeclaredFacts -Manifest $Manifest
    $algorithmId = [string](Get-UiDeclarationFaceRegistry).Faces['ui.bundle'].AlgorithmId
    $fingerprint = Get-UiBundleFingerprint -Manifest $Manifest -AlgorithmId $algorithmId

    $includeRows = @($Manifest.Includes | ForEach-Object {
            [ordered]@{
                path        = ($_.Path -replace '\\', '/')
                roles       = @($_.Roles)
                sha256      = $_.Sha256
                bytes       = [int]$_.Bytes
                optional    = [bool]$_.Optional
                knownCompat = if ([string]::IsNullOrWhiteSpace($_.KnownCompat)) { $null } else { $_.KnownCompat }
            }
        })

    # 两个集合语义分离（ERR-2）：
    #   slots          = @slot 行实际用到的材质槽去重（= slotRows.slot 去重）
    #   roleSlotValues = 角色 → 槽表的值域去重（旧 derived.slots 的语义，改名保留）
    $slotList = @($facts.RoleSlots.Values | Sort-Object -Unique)
    $includeBytes = 0
    foreach ($inc in $Manifest.Includes) { if ($inc.Exists) { $includeBytes += [int]$inc.Bytes } }

    $expandedSlotRows = [System.Collections.Generic.List[object]]::new()
    foreach ($row in $Manifest.Slots) {
        if ([string]$row.Tier -eq 'any') {
            $expandedSlotRows.Add([ordered]@{ slot = $row.Slot; tier = 'root'; role = $row.Role; edge = $row.Edge; render = $row.Render; surface = $row.Surface })
            $expandedSlotRows.Add([ordered]@{ slot = $row.Slot; tier = 'nested'; role = $row.Role; edge = $row.Edge; render = $row.Render; surface = $row.Surface })
        }
        else {
            $expandedSlotRows.Add([ordered]@{ slot = $row.Slot; tier = $row.Tier; role = $row.Role; edge = $row.Edge; render = $row.Render; surface = $row.Surface })
        }
    }

    # 槽清单（= 声明 @slot 实际覆盖的材质槽去重；含 tier 展开后仍按槽去重）。
    $slotValues = @($expandedSlotRows | ForEach-Object { [string]$_.slot } | Sort-Object -Unique)

    $artifact = [ordered]@{
        schema           = $script:SchemaGenerated
        generator        = $script:GeneratorId
        generatedFrom    = ($script:EntryRelativePath -replace '\\', '/')
        entryFingerprint = $Manifest.EntrySha256
        algorithmId      = $algorithmId
        fingerprint      = $fingerprint
        fingerprintScope = 'entry + 声明分节（roles ∩ runtimeRoles 不参与；optional 缺失不参与；path|sha256，ordinal 排序）'
        bundle           = [ordered]@{ includeOrder = $Manifest.IncludeOrder; includes = $includeRows }
        pipeline         = $Manifest.Pipeline
        derived          = [ordered]@{
            roleSlots      = $facts.RoleSlots
            slots          = $slotValues
            roleSlotValues = $slotList
            slotRows       = @($expandedSlotRows)
            surfaceSlots   = @($Manifest.SurfaceSlots)
            tokens    = $facts.Tokens
            materials = $facts.Materials
            profiles  = $facts.Profiles
            carriers  = $facts.Carriers
        }
        counts           = [ordered]@{
            includes  = $includeRows.Count
            bytes     = $includeBytes
            slotRows       = @($Manifest.Slots).Count
            slots          = $slotValues.Count
            surfaceSlots   = @($Manifest.SurfaceSlots).Count
            roleSlotValues = $slotList.Count
            tokens    = $facts.Tokens.Count
            materials = $facts.Materials.Count
            profiles  = $facts.Profiles.Count
            carriers  = $facts.Carriers.Count
            records   = $facts.Records.Count
        }
        knownMissing     = @($Manifest.KnownMissing | ForEach-Object { [ordered]@{ fact = $_.Fact; reason = $_.Reason; gate = $_.Gate } })
    }

    return [pscustomobject]@{
        Text        = ($artifact | ConvertTo-Json -Depth 20 -Compress)
        Fingerprint = $fingerprint
        AlgorithmId = $algorithmId
        Counts      = $artifact.counts
        SlotValues  = $slotValues
        RoleSlotValues = $slotList
        Facts       = $facts
    }
}

function New-SurfaceSlotsArtifact {
    <#
    .SYNOPSIS
        产出门 SurfaceSlots.g.cs（槽矩阵唯一来源 = 入口 @slot 行；tier=any 展开为 root+nested）。
    #>
    param(
        [Parameter(Mandatory)]$Manifest,
        [Parameter(Mandatory)]$Generated
    )

    $lines = [System.Collections.Generic.List[string]]::new()

    # 槽名拼写单源：声明里的槽名必须能落到 SurfaceSlotNames 常量（否则生成期失败，禁静默造第二份拼写）。
    $constByValue = @{}
    $slotNamesFile = Join-Path $Manifest.Root $script:SlotNamesCsRelativePath
    if (Test-Path -LiteralPath $slotNamesFile) {
        foreach ($m in [regex]::Matches([System.IO.File]::ReadAllText($slotNamesFile), 'public\s+const\s+string\s+(?<name>\w+)\s*=\s*"(?<val>[^"]+)"')) {
            $constByValue[$m.Groups['val'].Value] = $m.Groups['name'].Value
        }
    }
    $missingConstants = [System.Collections.Generic.List[string]]::new()
    $resolveSlotExpr = {
        param([string]$Value)
        if ($constByValue.ContainsKey($Value)) { return 'SurfaceSlotNames.' + $constByValue[$Value] }
        $missingConstants.Add($Value)
        return '"' + $Value + '"'
    }

    $lines.Add('#nullable enable')
    $lines.Add('')
    $lines.Add('// <auto-generated>')
    $lines.Add('//   由 Frame\PowerShellScript\Share\Ui\UiBundleCompiler.psm1 生成（唯一入口 = Config\ui\ui.entry.ushar）。')
    $lines.Add('//   禁止手改：产物漂移由门禁 UiBundleSingle(UB3) / SurfaceNodeMatrix(NM6) 判红。')
    $lines.Add('// </auto-generated>')
    $lines.Add('')
    $lines.Add('using System;')
    $lines.Add('using System.Collections.Generic;')
    $lines.Add('')
    $lines.Add('namespace Share.Conversation.Rendering.Surface;')
    $lines.Add('')
    $lines.Add('/// <summary>槽矩阵行（声明 @slot 的直投影；tier=any 已展开为 root/nested 两行）。</summary>')
    $lines.Add('public sealed record SurfaceSlotRow(string Slot, string Tier, string Role, string EdgeOwner, string RenderOwner, string Surface);')
    $lines.Add('')
    $lines.Add('/// <summary>槽结构事实（声明 @surfaceSlot 的直投影：membership / 容量 / backdrop 判定 / 理由）。</summary>')
    $lines.Add('public sealed record SurfaceSlotDeclaration(string Slot, string Capacity, string Backdrop, string Reason);')
    $lines.Add('')
    $lines.Add('/// <summary>槽矩阵声明产物（唯一来源 = ui.entry.ushar 的 @slot 行）。</summary>')
    $lines.Add('public static class SurfaceSlotsGenerated')
    $lines.Add('{')
    $lines.Add('    /// <summary>产物 schema。</summary>')
    $lines.Add('    public const string Schema = "surface-slots-v2";')
    $lines.Add('')
    $lines.Add('    /// <summary>唯一入口（相对仓库根）。</summary>')
    $lines.Add('    public const string GeneratedFrom = "Config/ui/ui.entry.ushar";')
    $lines.Add('')
    $lines.Add('    /// <summary>矩阵行（root/nested 已展开）。</summary>')
    $lines.Add('    public static readonly IReadOnlyList<SurfaceSlotRow> Rows = new SurfaceSlotRow[]')
    $lines.Add('    {')

    $expanded = [System.Collections.Generic.List[object]]::new()
    foreach ($row in $Manifest.Slots) {
        if ([string]$row.Tier -eq 'any') {
            $expanded.Add([pscustomobject]@{ Slot = $row.Slot; Tier = 'root'; Role = $row.Role; Edge = $row.Edge; Render = $row.Render; Surface = $row.Surface })
            $expanded.Add([pscustomobject]@{ Slot = $row.Slot; Tier = 'nested'; Role = $row.Role; Edge = $row.Edge; Render = $row.Render; Surface = $row.Surface })
        }
        else {
            $expanded.Add($row)
        }
    }
    foreach ($row in $expanded) {
        $slotExpr = & $resolveSlotExpr $row.Slot
        $lines.Add(('        new SurfaceSlotRow({0}, "{1}", "{2}", "{3}", "{4}", "{5}"),' -f $slotExpr, $row.Tier, $row.Role, $row.Edge, $row.Render, $row.Surface))
    }

    $lines.Add('    };')
    $lines.Add('')
    $lines.Add('    /// <summary>槽结构事实（capacity/backdrop/reason 的唯一来源）。</summary>')
    $lines.Add('    public static readonly IReadOnlyList<SurfaceSlotDeclaration> Declarations = new SurfaceSlotDeclaration[]')
    $lines.Add('    {')
    $capacityWords = @('all', 'none', 'backdrop', 'ring', 'chrome', 'edgeband', 'texture', 'pagefield')
    foreach ($decl in $Manifest.SurfaceSlots) {
        $declExpr = & $resolveSlotExpr $decl.Slot
        $capacity = ([string]$decl.Capacity).ToLowerInvariant()
        if ($capacity -notin @('all', 'none')) {
            foreach ($word in ($capacity -split '[|,]' | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
                if ($capacityWords -notcontains $word) {
                    throw ("ui-surface-capacity-word: 槽 '$($decl.Slot)' 的 capacity 词非法 '$word'（须 all|none|backdrop|ring|chrome|edgeband|texture|pagefield）")
                }
            }
        }
        if ([string]$decl.Backdrop -notin @('structural', 'glass-leaf', 'no-backdrop')) {
            throw ("ui-surface-backdrop-word: 槽 '$($decl.Slot)' 的 backdrop 非法 '$($decl.Backdrop)'（须 structural|glass-leaf|no-backdrop）")
        }
        $lines.Add(('        new SurfaceSlotDeclaration({0}, "{1}", "{2}", "{3}"),' -f $declExpr, $capacity, $decl.Backdrop, $decl.Reason))
    }
    $lines.Add('    };')
    $lines.Add('')
    $lines.Add('    /// <summary>角色 → 材质槽（声明 surface_setting_role_*_slot 的直投影）。</summary>')
    $lines.Add('    public static readonly IReadOnlyDictionary<string, string> RoleSlots = new Dictionary<string, string>(StringComparer.Ordinal)')
    $lines.Add('    {')
    foreach ($role in ($Generated.Facts.RoleSlots.Keys | Sort-Object -CaseSensitive)) {
        $lines.Add(('        ["{0}"] = "{1}",' -f $role, $Generated.Facts.RoleSlots[$role]))
    }
    $lines.Add('    };')
    $lines.Add('')
    $lines.Add('    /// <summary>容器槽 → 材质槽（SurfaceResolver.DerivedSlots 的唯一来源；@stream = IsStream 容器）。</summary>')
    $lines.Add('    public static readonly IReadOnlyDictionary<string, string> ContainerSlots = new Dictionary<string, string>(StringComparer.Ordinal)')
    $lines.Add('    {')
    foreach ($row in $Manifest.ContainerSlots) {
        $materialExpr = & $resolveSlotExpr $row.Material
        $lines.Add(('        ["{0}"] = {1},' -f $row.Slot, $materialExpr))
    }
    $lines.Add('    };')
    $lines.Add('}')

    if ($missingConstants.Count -gt 0) {
        throw ("ui-slots-missing-constant: 声明中的槽名在 SurfaceSlotNames 无常量 —— {0}（先在常量表登记，禁造第二份拼写）" -f (($missingConstants | Sort-Object -Unique) -join ','))
    }

    return [pscustomobject]@{ Text = ($lines -join "`r`n"); RowCount = $expanded.Count }
}

function New-UiBaselineArtifact {
    <#
    .SYNOPSIS
        产出 ui-baseline-v1 文本：门禁只读本投影，不再手写路径/令牌/计数。
    #>
    param(
        [Parameter(Mandatory)]$Manifest,
        [Parameter(Mandatory)]$Generated
    )

    $slotList = @($Generated.Facts.RoleSlots.Values | Sort-Object -Unique)
    $slotValues = @($Generated.SlotValues)

    $baseline = [ordered]@{
        schema      = $script:SchemaBaseline
        generatedFrom = ($script:GeneratedRelativePath -replace '\\', '/')
        ratchet     = [ordered]@{
            includes  = [int]$Generated.Counts.includes
            bytes     = [int]$Generated.Counts.bytes
            slotRows  = [int]$Generated.Counts.slotRows
            slots     = [int]$Generated.Counts.slots
            tokens    = [int]$Generated.Counts.tokens
            materials = [int]$Generated.Counts.materials
            profiles  = [int]$Generated.Counts.profiles
            carriers  = [int]$Generated.Counts.carriers
        }
        paths                    = @($Manifest.Includes | ForEach-Object { ($_.Path -replace '\\', '/') })
        slots                    = $slotValues
        roleSlotValues           = $slotList
        roleSlots                = $Generated.Facts.RoleSlots
        tokens                   = @($Generated.Facts.Tokens)
        knownMissing             = @($Manifest.KnownMissing | ForEach-Object { [ordered]@{ fact = $_.Fact; reason = $_.Reason; gate = $_.Gate } })
    }

    return [pscustomobject]@{ Text = ($baseline | ConvertTo-Json -Depth 20 -Compress) }
}

function New-UiInventoryArtifact {
    <#
    .SYNOPSIS
        M0 盘点：手写源 + 生成物 + 运行期表（符号出现次数）+ 门禁基线清单。

    .DESCRIPTION
        计数载体 = 文件文本内符号出现次数（bounded：只扫显式文件清单，无递归枚举）。
        输出用于「批前 → 批后」对账：每批只允许按清单减。
    #>
    param([Parameter(Mandatory)]$Manifest)

    $sources = @($Manifest.Includes | ForEach-Object {
            [ordered]@{
                path   = ($_.Path -replace '\\', '/')
                roles  = @($_.Roles)
                sha256 = $_.Sha256
                bytes  = [int]$_.Bytes
                exists = [bool]$_.Exists
            }
        })

    $sourceBytes = 0
    foreach ($inc in $Manifest.Includes) { if ($inc.Exists) { $sourceBytes += [int]$inc.Bytes } }

    $artifacts = @(
        [ordered]@{ path = 'Config/ui/surface.generated.json'; generator = 'Generate-RenderDeclarations.ps1 -Target surface'; consumer = 'SurfaceDeclarationLoader' }
        [ordered]@{ path = 'Projects/Plug/Agent/Config/ui/ui.generated.json'; generator = 'Generate-RenderDeclarations.ps1 -Target uiprogram'; consumer = 'surface token 源' }
        [ordered]@{ path = 'Projects/Plug/Agent/Config/ui/surface-map.generated.json'; generator = 'Generate-RenderDeclarations.ps1 -Target surfacemap'; consumer = '载体映射' }
        [ordered]@{ path = 'Projects/Plug/Agent/Config/ui/ui-regions.json'; generator = 'Generate-UiDeclaration.ps1'; consumer = 'ViewCompiler / 门禁' }
        [ordered]@{ path = 'Projects/Plug/Agent/src/Agent.Ui/Ui/Views/Declaration/GeneratedUiDeclaration.g.cs'; generator = 'Generate-UiDeclarationCs.ps1'; consumer = '强类型常量' }
        [ordered]@{ path = 'Config/ui/dist/ui.generated.json'; generator = 'Generate-UiBundle.ps1'; consumer = 'UiDeclarationLoader（M1 起）' }
        [ordered]@{ path = 'Config/ui/dist/ui.baseline.json'; generator = 'Generate-UiBundle.ps1'; consumer = '门禁基线（M6 起）' }
    )

    $runtimeTables = @()
    foreach ($t in $script:RuntimeTables) {
        $abs = Join-Path $Manifest.Root $t.Path
        $exists = Test-Path -LiteralPath $abs
        $hits = 0
        $lines = 0
        if ($exists) {
            $text = [System.IO.File]::ReadAllText($abs)
            $hits = ([regex]::Matches($text, [regex]::Escape($t.Symbol))).Count
            $lines = ($text -split "\r?\n").Count
        }
        $runtimeTables += [ordered]@{
            symbol = $t.Symbol
            path   = ($t.Path -replace '\\', '/')
            role   = $t.Role
            exists = $exists
            hits   = $hits
            lines  = $lines
        }
    }

    $baselines = @(
        'Frame/PowerShellScript/Baselines/Meta/UiBudget.psd1'
        'Frame/PowerShellScript/Baselines/Agent/UiText.psd1'
        'Frame/PowerShellScript/Baselines/Agent/UiTextTemplateDebt.psd1'
        'Frame/PowerShellScript/Baselines/Agent/UiEmptyOutlet.psd1'
        'Frame/PowerShellScript/Baselines/Agent/UiRegionKind.psd1'
        'Frame/PowerShellScript/Baselines/Agent/UiTemplateOwnership.psd1'
        'Frame/PowerShellScript/Baselines/Process/UiSingleEntry.psd1'
        'Frame/PowerShellScript/Baselines/Ui/UiAcceptance.psd1'
        'Frame/PowerShellScript/Baselines/Declarations/TemplateContract.psd1'
    ) | ForEach-Object {
        $abs = Join-Path $Manifest.Root ($_ -replace '/', '\')
        [ordered]@{ path = $_; exists = (Test-Path -LiteralPath $abs) }
    }

    $inventory = [ordered]@{
        schema            = $script:SchemaInventory
        generator         = $script:GeneratorId
        entry             = ($Manifest.EntryRelativePath -replace '\\', '/')
        entryFingerprint  = $Manifest.EntrySha256
        algorithmId       = [string](Get-UiDeclarationFaceRegistry).Faces['ui.bundle'].AlgorithmId
        bundleFingerprint = Get-UiBundleFingerprint -Manifest $Manifest
        sources           = $sources
        artifacts         = $artifacts
        runtimeTables     = $runtimeTables
        baselines         = $baselines
        counts            = [ordered]@{
            sources          = $sources.Count
            sourceBytes      = $sourceBytes
            artifacts        = $artifacts.Count
            runtimeTables    = $runtimeTables.Count
            runtimeTableMiss = @($runtimeTables | Where-Object { -not $_.exists }).Count
            baselines        = $baselines.Count
            baselineMiss     = @($baselines | Where-Object { -not $_.exists }).Count
        }
        knownMissing      = @($Manifest.KnownMissing | ForEach-Object { [ordered]@{ fact = $_.Fact; reason = $_.Reason; gate = $_.Gate } })
    }

    return [pscustomobject]@{ Text = ($inventory | ConvertTo-Json -Depth 20 -Compress); Counts = $inventory.counts }
}

function Test-UiBundleDrift {
    <#
    .SYNOPSIS
        复算产物并与磁盘逐字节比对（手改产物 ⇒ 红；漂移门同源）。
    #>
    param([Parameter(Mandatory)]$Manifest)

    $generated = New-UiGeneratedArtifact -Manifest $Manifest
    $baseline = New-UiBaselineArtifact -Manifest $Manifest -Generated $generated
    $slotsCs = New-SurfaceSlotsArtifact -Manifest $Manifest -Generated $generated
    $generatedPath = Join-Path $Manifest.Root $script:GeneratedRelativePath
    $baselinePath = Join-Path $Manifest.Root $script:BaselineRelativePath
    $slotsCsPath = Join-Path $Manifest.Root $script:SlotsCsRelativePath

    $ok = $true
    $reasons = [System.Collections.Generic.List[string]]::new()

    foreach ($pair in @(
            @{ Path = $generatedPath; Expected = $generated.Text; Label = 'ui.generated.json' }
            @{ Path = $baselinePath; Expected = $baseline.Text; Label = 'ui.baseline.json' }
            @{ Path = $slotsCsPath; Expected = $slotsCs.Text; Label = 'SurfaceSlots.g.cs' }
        )) {
        if (-not (Test-Path -LiteralPath $pair.Path)) {
            $ok = $false
            $reasons.Add("[UB3] 产物缺失：$($pair.Label)（先 -Apply）")
            continue
        }
        $actual = [System.IO.File]::ReadAllText($pair.Path)
        if ($actual -ne $pair.Expected) {
            $ok = $false
            $reasons.Add("[UB3] 产物漂移：$($pair.Label)（磁盘 ≠ 复算；禁手改产物）")
        }
    }

    if ($Manifest.Errors.Count -gt 0) {
        $ok = $false
        foreach ($e in $Manifest.Errors) { $reasons.Add($e) }
    }

    return [pscustomobject]@{ Ok = $ok; Reasons = $reasons.ToArray(); Generated = $generated; Baseline = $baseline }
}

function New-UiFingerprintConfigArtifact {
    <#
    .SYNOPSIS
        期望指纹配置（DF3）：<DataRoot>\UI\ui.bundle.fingerprint.json 的内容（DF1 投影，零新计算）。
    .DESCRIPTION
        sections = 声明分节（参与指纹）；externalRefs = 运行分节（只登记 path/roles/exists，不参与指纹）。
    #>
    param(
        [Parameter(Mandatory)]$Manifest,
        [Parameter(Mandatory)]$Generated
    )

    $sections = [System.Collections.Generic.List[object]]::new()
    $externalRefs = [System.Collections.Generic.List[object]]::new()
    foreach ($inc in $Manifest.Includes) {
        $isRuntime = ($null -ne $inc.PSObject.Properties['IsRuntime']) -and [bool]$inc.IsRuntime
        $path = ([string]$inc.Path -replace '\\', '/')
        if ($isRuntime) {
            $externalRefs.Add([ordered]@{
                    path   = $path
                    roles  = @($inc.Roles)
                    exists = [bool]$inc.Exists
                    note   = '运行态；仅登记，不参与指纹（DF2）'
                })
            continue
        }
        if ($inc.Optional -and -not $inc.Exists) { continue }
        $sections.Add([ordered]@{
                path     = $path
                roles    = @($inc.Roles)
                optional = [bool]$inc.Optional
                exists   = [bool]$inc.Exists
                digest   = if ($inc.Exists) { [string]$inc.Sha256 } else { 'missing' }
                bytes    = [int]$inc.Bytes
            })
    }

    $orderedSections = @($sections | Sort-Object -Property { [string]$_.path } -CaseSensitive)
    $orderedRefs = @($externalRefs | Sort-Object -Property { [string]$_.path } -CaseSensitive)

    $document = [ordered]@{
        schema       = 'declaration-face-fingerprint-v1'
        faceId       = 'ui.bundle'
        algorithmId  = [string]$Generated.AlgorithmId
        generatedFrom = ([string]$Manifest.EntryRelativePath -replace '\\', '/')
        fingerprint  = [string]$Generated.Fingerprint
        scope        = 'entry + declaration sections（roles ∩ runtimeRoles 不参与；path|digest，ordinal 排序）'
        entry        = [ordered]@{
            path   = ([string]$Manifest.EntryRelativePath -replace '\\', '/')
            digest = [string]$Manifest.EntrySha256
        }
        sections     = $orderedSections
        externalRefs = $orderedRefs
    }

    return [pscustomobject]@{
        Text        = ($document | ConvertTo-Json -Depth 20 -Compress)
        Fingerprint = [string]$Generated.Fingerprint
    }
}

function Test-UiFingerprintConfig {
    <#
    .SYNOPSIS
        期望指纹配置对账（DF3/DF5）：缺失 = Unrecorded(config)，不一致 = Stale(config)。
    .DESCRIPTION
        只作辅助判据；权威判据仍是「从 repo 声明复算 == 产物字节」（门禁不读 Data）。
    #>
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Fingerprint
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return [pscustomobject]@{ State = 'Missing'; Actual = ''; Verdict = (Get-UiFreshnessVerdictWord -ReasonCode 'no-record') }
    }

    $actual = ''
    try {
        $document = [System.IO.File]::ReadAllText($Path) | ConvertFrom-Json
        $actual = [string]$document.fingerprint
    }
    catch {
        return [pscustomobject]@{ State = 'Invalid'; Actual = ''; Verdict = (Get-UiFreshnessVerdictWord -ReasonCode 'artifact-changed') }
    }

    if ($actual -eq $Fingerprint) {
        return [pscustomobject]@{ State = 'Match'; Actual = $actual; Verdict = (Get-UiFreshnessStateWord -Name 'Fresh') }
    }

    return [pscustomobject]@{ State = 'Mismatch'; Actual = $actual; Verdict = (Get-UiFreshnessVerdictWord -ReasonCode 'artifact-changed') }
}

function Write-UiBundleArtifacts {
    <#
    .SYNOPSIS
        写盘（唯一允许的写模式 = -Apply）：ui.generated.json + ui.baseline.json + SurfaceSlots.g.cs + 期望指纹配置。
    #>
    param(
        [Parameter(Mandatory)]$Manifest,
        [Parameter(Mandatory)]$Generated,
        [Parameter(Mandatory)]$Baseline,
        [string]$FingerprintConfigPath = ''
    )

    $slotsCs = New-SurfaceSlotsArtifact -Manifest $Manifest -Generated $Generated
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    $targets = @(
        @{ Path = (Join-Path $Manifest.Root $script:GeneratedRelativePath); Text = $Generated.Text }
        @{ Path = (Join-Path $Manifest.Root $script:BaselineRelativePath); Text = $Baseline.Text }
        @{ Path = (Join-Path $Manifest.Root $script:SlotsCsRelativePath); Text = $slotsCs.Text }
    )
    foreach ($t in $targets) {
        $dir = Split-Path -Parent $t.Path
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        [System.IO.File]::WriteAllText($t.Path, $t.Text, $utf8NoBom)
        Write-Host ("[OK] 已生成 {0}" -f $t.Path) -ForegroundColor Green
    }

    # DF3：期望指纹配置落 Data（派生值，不入声明输入面 ⇒ 不引起自激陈旧）。
    if (-not [string]::IsNullOrWhiteSpace($FingerprintConfigPath)) {
        $config = New-UiFingerprintConfigArtifact -Manifest $Manifest -Generated $Generated
        $configDir = Split-Path -Parent $FingerprintConfigPath
        if (-not (Test-Path -LiteralPath $configDir)) { New-Item -ItemType Directory -Path $configDir -Force | Out-Null }
        [System.IO.File]::WriteAllText($FingerprintConfigPath, $config.Text, $utf8NoBom)
        Write-Host ("[OK] 已生成 {0}（期望指纹配置，DF3）" -f $FingerprintConfigPath) -ForegroundColor Green
    }
}

function Write-UiInventoryArtifact {
    <#
    .SYNOPSIS
        写盘盘点产物（Config\ui\dist\ui.inventory.json）。
    #>
    param(
        [Parameter(Mandatory)]$Manifest,
        [Parameter(Mandatory)]$Inventory
    )

    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    $path = Join-Path $Manifest.Root $script:InventoryRelativePath
    $dir = Split-Path -Parent $path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($path, $Inventory.Text, $utf8NoBom)
    Write-Host ("[OK] 已生成 {0}" -f $path) -ForegroundColor Green
}

Export-ModuleMember -Function @(
    'Get-UiRepoRoot'
    'Get-UiFileSha256'
    'Get-UiDeclarationFaceRegistry'
    'Get-UiFreshnessVerdictWord'
    'Get-UiFreshnessStateWord'
    'Get-UiRecordDiagnosticSummary'
    'Get-UiVerificationStatus'
    'Resolve-UiFingerprintConfigPath'
    'Test-UiRuntimeRole'
    'Get-UiFingerprintFromPairs'
    'Read-UiEntryManifest'
    'Get-UiBundleFingerprint'
    'Get-UiDeclaredFacts'
    'New-UiGeneratedArtifact'
    'New-SurfaceSlotsArtifact'
    'New-UiBaselineArtifact'
    'New-UiInventoryArtifact'
    'New-UiFingerprintConfigArtifact'
    'Test-UiFingerprintConfig'
    'Test-UiBundleDrift'
    'Write-UiBundleArtifacts'
    'Write-UiInventoryArtifact'
)
