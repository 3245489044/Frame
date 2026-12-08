#requires -Version 7.0
<#
.SYNOPSIS
    UI 配置生成与新鲜度单入口（Config/ui 声明 → 生成物）。

.DESCRIPTION
    构建期「配置生成目标」的唯一实现：把三份配置生成链聚合成一次可判定的调用。
      · Config/ui/appearance.ushar + surface.ushar  → Config/ui/surface.generated.json
        （依赖 Projects/Card/config/ui/ui.generated.json 作 token 源，故先重生成 uiprogram）
      · Config/ui/ui.entry.ushar                    → Config/ui/dist/ui.generated.json（+ ui.baseline.json）
      · Projects/Card/config/**                     → <Declaration>/<Cfg>/config/ui-surface.generated.json
        （唯一写者 = Card.Declaration.csproj 的 GenerateVoxelDeclarations 目标：生成 + Sync 部署；
          本脚本禁直写该产物，只编排与判定）

    新鲜度判据（唯一验收出口）= 生成器复算 + 工具身份：
      -Check 先判工具身份（生成器源码内容摘要 vs 记录），再逐链调用生成器的 -Check / 临时目录复算；
      产物与复算逐字节（JSON 归一）比对；漂移即 exit 1。
      记录（ui-config-generation-v2）只承担「是否需要重生成」的触发，不对外表达红/绿。
      生成器面单源 = Baselines\Ui\GeneratorFace.psd1；判定词单源 = Baselines\Ui\FreshnessVerdict.psd1。

    壁纸校验（构建期）：page_wallpaper 令牌的所有档位值必须存在对应壁纸文件；
    设置下拉 items 必须与目录扫描清单一致（auto ∪ 目录 id ∪ off）——拼错/丢图不再静默回退程序化渐变。

    模式：
      -Check  只读复算（权威判据）；漂移或壁纸非法 ⇒ exit 1。
      -Apply  强制重生成并写记录。
      -Auto   默认。记录新鲜 ⇒ 零写入；Stale/无记录/生成器变化 ⇒ 重生成后写记录。
              生成器未就绪（冷启动）⇒ Unrecorded exit 0，不阻断首次构建。

.EXAMPLE
    pwsh Frame\PowerShellScript\Share\Ui\Invoke-UiConfigGeneration.ps1 -Check
.EXAMPLE
    pwsh Frame\PowerShellScript\Share\Ui\Invoke-UiConfigGeneration.ps1 -Apply
#>
[CmdletBinding(DefaultParameterSetName = 'Auto')]
param(
    [Parameter(ParameterSetName = 'Check')][switch]$Check,
    [Parameter(ParameterSetName = 'Apply')][switch]$Apply,
    [Parameter(ParameterSetName = 'Auto')][switch]$Auto,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    # 生成记录落点（缺省 = BuildOutput\.build-gate\ui-config.generation.<Cfg>.json，非入库）。
    [string]$RecordPath = '',
    # DataRoot（缺省 = WF_DATA_ROOT else <repo>\Data；构建层用 DataRoot.psm1 解析后传入）。
    [string]$DataRoot = ''
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
# DF3：期望指纹配置落点（Data 根；Frame 不 import Projects，解析规则见 Resolve-UiFingerprintConfigPath）。
Import-Module (Join-Path $PSScriptRoot 'UiBundleCompiler.psm1') -Force
$fingerprintConfigPath = Resolve-UiFingerprintConfigPath -Root $root -DataRoot $DataRoot
$mode = switch ($PSCmdlet.ParameterSetName) {
    'Check' { 'Check' }
    'Apply' { 'Apply' }
    default { 'Auto' }
}

if ([string]::IsNullOrWhiteSpace($RecordPath)) {
    # 按配置分账：card 产物路径含 Configuration，共用一份记录会在 Debug/Release 间来回判陈旧。
    $RecordPath = Join-Path $root ("BuildOutput\.build-gate\ui-config.generation.{0}.json" -f $Configuration)
}

$schema = 'ui-config-generation-v2'
$utf8NoBom = New-Object System.Text.UTF8Encoding $false

# ── 单源声明件（生成器面 / 判定词 / 工具诊断白名单）：本脚本只消费，禁复制 ──
$baselineUi = Join-Path $root 'Frame\PowerShellScript\Baselines\Ui'
Import-Module (Join-Path $baselineUi 'GeneratorFace.psm1') -Force -DisableNameChecking
$faceTable = Import-PowerShellDataFile -LiteralPath (Join-Path $baselineUi 'GeneratorFace.psd1')
$verdictTable = Import-PowerShellDataFile -LiteralPath (Join-Path $baselineUi 'FreshnessVerdict.psd1')
$toolDiagTable = Import-PowerShellDataFile -LiteralPath (Join-Path $baselineUi 'ToolDiagnostics.psd1')
$face = @(Get-GeneratorFace -RepoRoot $root -Configuration $Configuration)
$faceOk = @($face | Where-Object { [string]$_.State -eq 'Ok' })
$faceCard = $faceOk | Where-Object { [string]$_.Id -eq 'card-declaration' } | Select-Object -First 1
$script:ToolDiagnostics = @()

function Test-VerdictWord([string]$Word) {
    if (@($verdictTable.States) -notcontains $Word) { throw ("未登记的判定词：{0}（权威 = Baselines\Ui\FreshnessVerdict.psd1）" -f $Word) }
    return $Word
}

function Get-RepoRelative([string]$Path) {
    return ([IO.Path]::GetRelativePath($root, [IO.Path]::GetFullPath($Path))).Replace('/', '\')
}

function Get-FileDigest([string]$RelativePath) {
    $abs = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $abs -PathType Leaf)) { return 'missing' }
    $stream = [IO.File]::OpenRead($abs)
    try { return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
    finally { $stream.Dispose() }
}

function Get-TextDigest([string]$Text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Text)
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}

function ConvertTo-NormalizedJson([string]$Text) {
    return ((($Text | ConvertFrom-Json) | ConvertTo-Json -Depth 100 -Compress))
}

# ── 输入面：声明源（含 ui.entry.ushar 的 @include 清单）──
$inputList = [System.Collections.Generic.List[string]]::new()
$seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
function Add-Input([string]$RelativePath) {
    if ([string]::IsNullOrWhiteSpace($RelativePath)) { return }
    $rel = $RelativePath.Replace('/', '\').TrimStart('\')
    if ($seen.Add($rel)) { $inputList.Add($rel) }
}

$entryRel = 'Config\ui\ui.entry.ushar'
Add-Input $entryRel
$entryAbs = Join-Path $root $entryRel
if (Test-Path -LiteralPath $entryAbs -PathType Leaf) {
    foreach ($line in [IO.File]::ReadAllLines($entryAbs)) {
        $m = [regex]::Match($line, '^\s*#\s*@include\s+path=([^\s]+)')
        if ($m.Success) { Add-Input $m.Groups[1].Value }
    }
}
foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $root 'Config\ui') -Filter '*.ushar' -File -ErrorAction SilentlyContinue)) {
    Add-Input (Get-RepoRelative $f.FullName)
}

# Card 声明源（world/shader/visual/ui 全部种类；生成物本身不作输入，token 产物单独入表见下）。
$cardConfigRoot = Join-Path $root 'Projects\Card\config'
if (Test-Path -LiteralPath $cardConfigRoot -PathType Container) {
    foreach ($f in @(Get-ChildItem -LiteralPath $cardConfigRoot -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notlike '*generated.json' -and $_.Name -ne 'declaration-manifest.json' })) {
        Add-Input (Get-RepoRelative $f.FullName)
    }
}
# surface 的 token 依赖（Card uiprogram 产物）：属「中间产物」段（既非源也非最终产物），
# 内容变化同样必须让 surface 判陈旧；三段分离见 record v2 的 intermediates。

# ── 生成器面：单源 = Baselines\Ui\GeneratorFace.psd1（本脚本禁手写二进制/工程清单）──
$generatorRels = [System.Collections.Generic.List[string]]::new()
foreach ($rel in @($faceTable.GeneratorScripts)) { [void]$generatorRels.Add([string]$rel) }
foreach ($generator in $faceOk) {
    foreach ($rel in @($generator.Binaries)) {
        if (-not $generatorRels.Contains([string]$rel)) { [void]$generatorRels.Add([string]$rel) }
    }
}
# 中间产物段（既非源也非最终产物）：内容变化同样使配置判陈旧。
$intermediateRels = @('Projects\Card\config\ui\ui.generated.json')

# 生成器源码内容摘要：工具身份判据（mtime 不作判据；git checkout 会重置 mtime）。
function Get-GeneratorSourceDigest([object]$Generator) {
    $pairs = [System.Collections.Generic.List[string]]::new()
    foreach ($relRoot in @($Generator.Sources)) {
        $absRoot = Join-Path $root ([string]$relRoot)
        if (-not (Test-Path -LiteralPath $absRoot -PathType Container)) { continue }
        foreach ($file in @(Get-ChildItem -LiteralPath $absRoot -Recurse -File -ErrorAction SilentlyContinue)) {
            if (@('.cs', '.csproj', '.props', '.targets') -notcontains $file.Extension) { continue }
            if ($file.FullName -match '\\(bin|obj|BuildOutput)\\') { continue }
            $rel = Get-RepoRelative $file.FullName
            $pairs.Add(('{0}={1}' -f $rel, (Get-FileDigest $rel)))
        }
    }
    return (Get-TextDigest ((@($pairs | Sort-Object)) -join "`n"))
}

function Get-GeneratorFaceDigest {
    $files = [ordered]@{}
    # 二进制只判「在/不在」，内容摘要不作工具身份（E4）：
    #   同一份源码经两次构建（生成期自举 + 编译相位）产出的 dll 摘要本就可不同，
    #   把它当身份键 ⇒ 每轮构建后 record 恒落后 ⇒ 下次启动全量重生成（自激）；
    #   而工具「是否建成/是否该换」另有判据：生成前自举必重建（Sync-GeneratorBinaries），
    #   源码变动由 toolsrc: 段捕获，缺失由 missing 捕获。
    foreach ($rel in ($generatorRels | Sort-Object)) {
        $files[$rel] = if (Test-Path -LiteralPath (Join-Path $root ([string]$rel)) -PathType Leaf) { 'present' } else { 'missing' }
    }
    foreach ($generator in $faceOk) { $files[('toolsrc:{0}' -f $generator.Id)] = Get-GeneratorSourceDigest $generator }
    return $files
}

# ── 产物面 ──
$cardArtifactRel = "Projects\Card\BuildOutput\Declaration\$Configuration\config\ui-surface.generated.json"
$artifactRels = [System.Collections.Generic.List[string]]::new()
$artifactRels.Add('Config\ui\surface.generated.json')
$artifactRels.Add('Config\ui\dist\ui.generated.json')
$artifactRels.Add('Config\ui\dist\ui.baseline.json')
if (Test-Path -LiteralPath (Join-Path $root $cardArtifactRel) -PathType Leaf) { $artifactRels.Add($cardArtifactRel) }

function New-Snapshot {
    $inputs = [ordered]@{}
    foreach ($rel in ($inputList | Sort-Object)) { $inputs[$rel] = Get-FileDigest $rel }
    $sourceDigest = Get-TextDigest ((@($inputs.Keys | ForEach-Object { '{0}={1}' -f $_, $inputs[$_] })) -join "`n")

    $intermediates = [ordered]@{}
    foreach ($rel in ($intermediateRels | Sort-Object)) { $intermediates[$rel] = Get-FileDigest $rel }
    $intermediatesDigest = Get-TextDigest ((@($intermediates.Keys | ForEach-Object { '{0}={1}' -f $_, $intermediates[$_] })) -join "`n")

    $artifacts = [ordered]@{}
    foreach ($rel in ($artifactRels | Sort-Object)) { $artifacts[$rel] = Get-FileDigest $rel }
    $artifactsDigest = Get-TextDigest ((@($artifacts.Keys | ForEach-Object { '{0}={1}' -f $_, $artifacts[$_] })) -join "`n")

    # 生成器面 = 二进制/闭包（内容）+ 生成器源码（内容）；两者任一变化 ⇒ 工具面变化。
    $generators = Get-GeneratorFaceDigest
    $generatorsDigest = Get-TextDigest ((@($generators.Keys | ForEach-Object { '{0}={1}' -f $_, $generators[$_] })) -join "`n")

    return [pscustomobject]@{
        Inputs             = $inputs
        Intermediates      = $intermediates
        Artifacts          = $artifacts
        Generators         = $generators
        SourceDigest       = $sourceDigest
        IntermediatesDigest = $intermediatesDigest
        ArtifactsDigest    = $artifactsDigest
        GeneratorsDigest   = $generatorsDigest
    }
}

function Read-Record {
    if (-not (Test-Path -LiteralPath $RecordPath -PathType Leaf)) { return $null }
    try { $doc = Get-Content -LiteralPath $RecordPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { return $null }
    if ($null -eq $doc -or [string]$doc.schema -ne $schema) { return $null }
    return $doc
}

function Compare-Snapshot([object]$Record, [object]$Snapshot) {
    $changed = [System.Collections.Generic.List[string]]::new()
    $recordInputs = [ordered]@{}
    if ($null -ne $Record.PSObject.Properties['inputs'] -and $null -ne $Record.inputs) {
        foreach ($p in @($Record.inputs.PSObject.Properties)) { $recordInputs[$p.Name] = [string]$p.Value }
    }
    foreach ($rel in @($Snapshot.Inputs.Keys)) {
        if (-not $recordInputs.Contains($rel)) { $changed.Add(('输入新增: {0}' -f $rel)); continue }
        if ([string]$recordInputs[$rel] -ne [string]$Snapshot.Inputs[$rel]) { $changed.Add(('输入变化: {0}' -f $rel)) }
    }
    foreach ($rel in @($recordInputs.Keys)) {
        if (-not $Snapshot.Inputs.Contains($rel)) { $changed.Add(('输入移除: {0}' -f $rel)) }
    }

    $recordArtifacts = [ordered]@{}
    if ($null -ne $Record.PSObject.Properties['artifacts'] -and $null -ne $Record.artifacts) {
        foreach ($p in @($Record.artifacts.PSObject.Properties)) { $recordArtifacts[$p.Name] = [string]$p.Value }
    }
    foreach ($rel in @($Snapshot.Artifacts.Keys)) {
        $current = [string]$Snapshot.Artifacts[$rel]
        if (-not $recordArtifacts.Contains($rel)) { $changed.Add(('产物新增: {0}' -f $rel)); continue }
        if ([string]$recordArtifacts[$rel] -ne $current) {
            $why = if ($current -eq 'missing') { '产物缺失' } else { '产物变化' }
            $changed.Add(('{0}: {1}' -f $why, $rel))
        }
    }
    foreach ($rel in @($recordArtifacts.Keys)) {
        if (-not $Snapshot.Artifacts.Contains($rel)) { $changed.Add(('产物移除: {0}' -f $rel)) }
    }

    $recordIntermediates = [ordered]@{}
    if ($null -ne $Record.PSObject.Properties['intermediates'] -and $null -ne $Record.intermediates) {
        foreach ($p in @($Record.intermediates.PSObject.Properties)) { $recordIntermediates[$p.Name] = [string]$p.Value }
    }
    foreach ($rel in @($Snapshot.Intermediates.Keys)) {
        if (-not $recordIntermediates.Contains($rel)) { $changed.Add(('中间产物新增: {0}' -f $rel)); continue }
        if ([string]$recordIntermediates[$rel] -ne [string]$Snapshot.Intermediates[$rel]) { $changed.Add(('中间产物变化: {0}' -f $rel)) }
    }
    foreach ($rel in @($recordIntermediates.Keys)) {
        if (-not $Snapshot.Intermediates.Contains($rel)) { $changed.Add(('中间产物移除: {0}' -f $rel)) }
    }

    $sourceFresh = ([string]$Record.sourceDigest -eq [string]$Snapshot.SourceDigest)
    $intermediatesFresh = ([string]$Record.intermediatesDigest -eq [string]$Snapshot.IntermediatesDigest)
    $artifactsFresh = ([string]$Record.artifactsDigest -eq [string]$Snapshot.ArtifactsDigest)

    # 工具面：逐键比较（可列出变化键）；旧记录无 generators 段 ⇒ 工具身份未知 ⇒ 重生成。
    $toolChanged = [System.Collections.Generic.List[string]]::new()
    $hasGenerators = ($null -ne $Record.PSObject.Properties['generators']) -and ($null -ne $Record.generators)
    if ($hasGenerators) {
        $recordGenerators = @{}
        foreach ($p in @($Record.generators.PSObject.Properties)) { $recordGenerators[$p.Name] = [string]$p.Value }
        foreach ($rel in @($Snapshot.Generators.Keys)) {
            if (-not $recordGenerators.ContainsKey($rel)) { $toolChanged.Add([string]$rel) }
            elseif ([string]$recordGenerators[$rel] -ne [string]$Snapshot.Generators[$rel]) { $toolChanged.Add([string]$rel) }
        }
        foreach ($rel in @($recordGenerators.Keys)) {
            if (-not $Snapshot.Generators.Contains($rel)) { $toolChanged.Add([string]$rel) }
        }
    }
    else { $toolChanged.Add('generators-missing') }

    $verdict = 'Fresh'
    if (-not $sourceFresh -or -not $intermediatesFresh -or -not $artifactsFresh) { $verdict = 'Stale(config)' }
    elseif ($toolChanged.Count -gt 0) { $verdict = 'Stale(tool)' }
    if ($verdict -eq 'Stale(tool)') { $changed.Add('工具身份变化: 生成器源码或二进制已更新') }
    return [pscustomobject]@{
        Fresh   = ($verdict -eq 'Fresh')
        Verdict = (Test-VerdictWord $verdict)
        Changed = @($changed)
    }
}

function Write-Record([object]$Snapshot) {
    $dir = Split-Path -Parent $RecordPath
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $record = [ordered]@{
        schema              = $schema
        generatedUtc        = [DateTime]::UtcNow.ToString('o')
        configuration       = $Configuration
        verdict             = (Test-VerdictWord 'Fresh')
        sourceDigest        = $Snapshot.SourceDigest
        intermediatesDigest = $Snapshot.IntermediatesDigest
        artifactsDigest     = $Snapshot.ArtifactsDigest
        generatorsDigest    = $Snapshot.GeneratorsDigest
        inputs              = $Snapshot.Inputs
        intermediates       = $Snapshot.Intermediates
        artifacts           = $Snapshot.Artifacts
        generators          = $Snapshot.Generators
        toolDiagnostics     = @($script:ToolDiagnostics)
    }
    [IO.File]::WriteAllText($RecordPath, (($record | ConvertTo-Json -Depth 8) + "`n"), $utf8NoBom)
}

# ── 壁纸选择校验（构建期；唯一判据面 = Config\ui\wallpapers 目录）──
function Find-ControlItems {
    param([object]$Node, [string]$Name)

    if ($null -eq $Node) { return @() }
    if ($Node -is [string]) { return @() }
    if ($Node -is [System.Collections.IDictionary]) {
        foreach ($value in $Node.Values) {
            $found = @(Find-ControlItems -Node $value -Name $Name)
            if ($found.Count -gt 0) { return $found }
        }
        return @()
    }
    if ($Node -is [System.Collections.IEnumerable]) {
        foreach ($item in $Node) {
            $found = @(Find-ControlItems -Node $item -Name $Name)
            if ($found.Count -gt 0) { return $found }
        }
        return @()
    }
    if ($null -ne $Node.PSObject.Properties['name'] -and [string]$Node.name -eq $Name -and
        $null -ne $Node.PSObject.Properties['items']) {
        return @($Node.items)
    }
    foreach ($property in @($Node.PSObject.Properties)) {
        $found = @(Find-ControlItems -Node $property.Value -Name $Name)
        if ($found.Count -gt 0) { return $found }
    }
    return @()
}

function Test-WallpaperSelection {
    $violations = [System.Collections.Generic.List[string]]::new()
    $wallpaperDir = Join-Path $root 'Config\ui\wallpapers'
    $allowed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    if (Test-Path -LiteralPath $wallpaperDir -PathType Container) {
        foreach ($file in @(Get-ChildItem -LiteralPath $wallpaperDir -File -ErrorAction SilentlyContinue)) {
            if (@('.jpg', '.jpeg', '.png') -notcontains $file.Extension.ToLowerInvariant()) { continue }
            [void]$allowed.Add($file.BaseName)
        }
    }

    $surfacePath = Join-Path $root 'Config\ui\surface.generated.json'
    if (Test-Path -LiteralPath $surfacePath -PathType Leaf) {
        $surface = Get-Content -LiteralPath $surfacePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $token = $surface.appearance.tokens.page_wallpaper
        if ($null -ne $token) {
            foreach ($property in @($token.PSObject.Properties)) {
                $value = ([string]$property.Value).Trim()
                if ($value -eq '' -or $value -ieq 'auto' -or $value -ieq 'off') { continue }
                if (-not $allowed.Contains($value)) {
                    $violations.Add(("page_wallpaper[{0}]='{1}' 不在 Config\ui\wallpapers（构建期拒绝静默回退程序化渐变）" -f $property.Name, $value))
                }
            }
        }
    }

    # 设置下拉是第二份清单：必须与目录扫描同集合（否则「可选但无图」或「有图但不可选」）。
    $settingsPath = Join-Path $root 'Projects\Information\DrivenConfig\JsonConfig\GraphicsSettings.json'
    if ((Test-Path -LiteralPath $settingsPath -PathType Leaf) -and $allowed.Count -gt 0) {
        $settings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $items = @(Find-ControlItems -Node $settings -Name 'wallpaperCombo')
        if ($items.Count -gt 0) {
            $expected = @('auto') + @($allowed | Sort-Object) + @('off')
            foreach ($id in @($expected | Where-Object { $items -notcontains $_ })) {
                $violations.Add(("壁纸下拉缺少目录项：{0}（静态 items 与目录扫描漂移）" -f $id))
            }
            foreach ($id in @($items | Where-Object { $expected -notcontains $_ })) {
                $violations.Add(("壁纸下拉含目录外项：{0}（选中会静默回退程序化渐变）" -f $id))
            }
        }
    }
    return @($violations)
}

# ── 生成器复算（-Check 的唯一权威判据）──
function Read-ToolDiagnostics([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return @() }
    try {
        $doc = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
        return @($doc.entries)
    }
    catch { return @() }
}

function Test-ToolDiagnosticsGate([object[]]$Entries) {
    # 白名单命中 = 已知诊断；其余按 Mode 决定红（enforce）/可见化（shadow）。
    $knownSet = @($toolDiagTable.Known)
    $unknown = [System.Collections.Generic.List[object]]::new()
    $known = [System.Collections.Generic.List[object]]::new()
    foreach ($entry in @($Entries)) {
        $errors = 0
        if ($null -ne $entry.PSObject.Properties['errors']) { $errors = [int]$entry.errors }
        if ($errors -le 0) { continue }
        $key = ('{0}:{1}' -f [string]$entry.kind, $errors)
        if ($knownSet -contains $key) { $known.Add($entry) } else { $unknown.Add($entry) }
    }
    return [pscustomobject]@{
        Enforce = ([string]$toolDiagTable.Mode -eq 'enforce')
        Known   = @($known)
        Unknown = @($unknown)
    }
}

function Invoke-ArtifactRecompute {
    $drift = [System.Collections.Generic.List[string]]::new()
    $unavailable = [System.Collections.Generic.List[string]]::new()
    $warnings = [System.Collections.Generic.List[string]]::new()
    $renderScript = Join-Path $PSScriptRoot 'Generate-RenderDeclarations.ps1'
    $bundleScript = Join-Path $PSScriptRoot 'Generate-UiBundle.ps1'
    $cardExe = if ($null -ne $faceCard) { Join-Path $root ([string]$faceCard.Binary) } else { '' }

    # ① 工具身份先判：源码/二进制摘要 ≠ 记录 ⇒ Stale(tool)（禁拿旧工具去判新产物）。
    $record = Read-Record
    if ($null -ne $record) {
        if (($null -eq $record.PSObject.Properties['generators']) -or ($null -eq $record.generators)) {
            $unavailable.Add('工具身份：记录无生成器面（旧记录，重生成后建立）')
        }
        else {
            $current = Get-GeneratorFaceDigest
            foreach ($key in @($current.Keys)) {
                $recorded = ''
                $prop = $record.generators.PSObject.Properties[$key]
                if ($null -ne $prop) { $recorded = [string]$prop.Value }
                if ($recorded -ne [string]$current[$key]) {
                    # 验收判据 = 复算字节 + 诊断；工具身份只作 Auto 的重生成触发，此处可见化不判红
                    # （否则构建相位刚换的生成器会让构建后断言看到「记录落后」→ 自激假红）。
                    $warnings.Add(('工具面已更新（record 落后，Auto 将重生成）：{0}' -f $key))
                }
            }
        }
    }

    $diagPath = Join-Path ([IO.Path]::GetTempPath()) ('ui-tool-diag-' + [guid]::NewGuid().ToString('N') + '.json')
    if (-not (Test-Path -LiteralPath $renderScript -PathType Leaf)) {
        $unavailable.Add($renderScript)
    }
    else {
        foreach ($target in @('uiprogram', 'surface')) {
            & $renderScript -Check -Target $target -DiagFile $diagPath | Out-Host
            if ($LASTEXITCODE -ne 0) { $drift.Add(("渲染声明复算≠产物：{0}" -f $target)) }
        }
    }

    $diag = Test-ToolDiagnosticsGate -Entries @(Read-ToolDiagnostics -Path $diagPath)
    foreach ($entry in @($diag.Unknown)) {
        $message = ('生成器内部错误未登记：{0} errors={1}' -f [string]$entry.kind, [int]$entry.errors)
        if ($diag.Enforce) { $drift.Add('Stale(tool-diagnostics)：' + $message) } else { $warnings.Add($message) }
    }
    foreach ($entry in @($diag.Known)) {
        $warnings.Add(('已知生成器诊断：{0} errors={1}' -f [string]$entry.kind, [int]$entry.errors))
    }
    $script:ToolDiagnostics = @($diag.Known) + @($diag.Unknown)
    Remove-Item -LiteralPath $diagPath -Force -ErrorAction SilentlyContinue

    if (-not (Test-Path -LiteralPath $bundleScript -PathType Leaf)) {
        $unavailable.Add($bundleScript)
    }
    else {
        & $bundleScript -Check -FingerprintConfigPath $fingerprintConfigPath | Out-Host
        if ($LASTEXITCODE -ne 0) { $drift.Add('ui bundle 复算≠产物或期望指纹配置不一致：dist/ui.generated.json + ui.baseline.json（DF3）') }
    }

    $cardArtifact = Join-Path $root $cardArtifactRel
    if ([string]::IsNullOrWhiteSpace($cardExe) -or -not (Test-Path -LiteralPath $cardExe -PathType Leaf)) {
        # 生成器缺失：产物存在 ⇒ 不可复算（红）；产物也不存在 ⇒ 冷启动 Unrecorded。
        if (Test-Path -LiteralPath $cardArtifact -PathType Leaf) { $drift.Add(('Card 声明产物存在但生成器缺失，无法复算：{0}' -f $cardExe)) }
        else { $unavailable.Add(('card-declaration: {0}' -f $cardExe)) }
    }
    else {
        $tempDir = Join-Path ([IO.Path]::GetTempPath()) ('ui-card-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
        try {
            & dotnet $cardExe --root $cardConfigRoot --out-dir $tempDir | Out-Null
            if ($LASTEXITCODE -ne 0) { $drift.Add('Card 声明复算失败（生成器 exit≠0）') }
            else {
                $produced = Join-Path $tempDir 'ui-surface.generated.json'
                if (-not (Test-Path -LiteralPath $produced -PathType Leaf)) { $drift.Add('Card 声明复算未产出 ui-surface.generated.json') }
                elseif (-not (Test-Path -LiteralPath $cardArtifact -PathType Leaf)) { $drift.Add(('Card 声明产物缺失：{0}' -f $cardArtifactRel)) }
                elseif ((ConvertTo-NormalizedJson (Get-Content -LiteralPath $produced -Raw -Encoding UTF8)) -ne
                        (ConvertTo-NormalizedJson (Get-Content -LiteralPath $cardArtifact -Raw -Encoding UTF8))) {
                    $drift.Add(('Card 声明复算≠产物：{0}' -f $cardArtifactRel))
                }
            }
        }
        finally {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $diagnosticSummary = Get-UiRecordDiagnosticSummary -Record ([pscustomobject]@{ toolDiagnostics = @($script:ToolDiagnostics) })
    return [pscustomobject]@{
        Drift                  = @($drift)
        Unavailable            = @($unavailable)
        Warnings               = @($warnings)
        ErrorDiagnosticCount   = [int]$diagnosticSummary.ErrorCount
        WarningDiagnosticCount = [int]$diagnosticSummary.WarningCount
    }
}

# ── 生成器自举：配置生成早于 msbuild；若生成器二进制落后于源码，会拿旧规则判新声明 ──
# 事故：2026-12-02 校验器把 alpha_property 改为 structural，但 BuildOutput\Declaration 仍是旧 DLL，
# 生成期以旧规则拒绝新声明（ui.decl.alpha-property）⇒ 构建在编译前中止。
# 本段只负责「用当前源码的工具做生成」（快速自愈）；工具身份的权威判据 = 内容摘要（record / -Check）。
$script:GeneratorBootstrap = @(
    foreach ($generator in $faceOk) {
        @{
            Name                = [string]$generator.Id
            Project             = [string]$generator.Project
            Binary              = [string]$generator.Binary
            Sources             = @($generator.Sources)
            FollowConfiguration = [bool]$generator.ConfigFollow
        }
    }
)

function Get-GeneratorSourceWriteUtc {
    param([string]$RepoRoot, [string[]]$RelativeRoots)

    $latest = [DateTime]::MinValue
    foreach ($rel in $RelativeRoots) {
        $dir = Join-Path $RepoRoot $rel
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        foreach ($file in @(Get-ChildItem -LiteralPath $dir -Recurse -File -ErrorAction SilentlyContinue)) {
            if (@('.cs', '.csproj', '.props', '.targets') -notcontains $file.Extension) { continue }
            if ($file.LastWriteTimeUtc -gt $latest) { $latest = $file.LastWriteTimeUtc }
        }
    }
    return $latest
}

# 受支持入口（Build-Product）在跑时，BuildGuard 全局哨兵会拒绝空会话的裸 build；
# 配置生成持的是 BuildGate（.build-gate），此处把已登记的会话号透传，避免自锁。
function Get-BuildGuardSessionArg {
    $ownerFile = Join-Path $root 'BuildOutput\.build-guard\owner.json'
    if (-not (Test-Path -LiteralPath $ownerFile -PathType Leaf)) { return @() }
    try {
        $text = Get-Content -LiteralPath $ownerFile -Raw -ErrorAction Stop
        $m = [regex]::Match($text, 'session=([^;\s]+)')
        if ($m.Success -and -not [string]::IsNullOrWhiteSpace($m.Groups[1].Value)) {
            return @('-p:BuildGuard_GlobalSession=' + $m.Groups[1].Value)
        }
    }
    catch { }
    return @()
}

function Sync-GeneratorBinaries {
    $guardArgs = @(Get-BuildGuardSessionArg)
    foreach ($generator in $script:GeneratorBootstrap) {
        $project = Join-Path $root $generator.Project
        if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { continue }
        $config = if ($generator.FollowConfiguration) { $Configuration } else { 'Debug' }
        $binaryRel = [string]$generator.Binary
        $binary = Join-Path $root $binaryRel
        $latest = Get-GeneratorSourceWriteUtc -RepoRoot $root -RelativeRoots $generator.Sources
        if (Test-Path -LiteralPath $binary -PathType Leaf) {
            $binaryUtc = (Get-Item -LiteralPath $binary).LastWriteTimeUtc
            if ($binaryUtc -ge $latest) { continue }
        }

        Write-Host ('[UiConfig] 生成器二进制落后于源码 ⇒ 先构建 {0}（{1}）' -f $generator.Name, $binaryRel) -ForegroundColor DarkYellow
        # 自举 = 工具构建（产物由计划层唯一断言判定）⇒ 不继承跨仓新鲜度裁决（同 Build-Product.ps1 的 SkipCsharpBakeFresh 口径）。
        & dotnet build $project -c $config --nologo -v:q @guardArgs '-p:SkipCsharpBakeFresh=true' | Out-Host
        $rc = if ($null -ne $LASTEXITCODE) { [int]$LASTEXITCODE } else { 0 }
        if ($rc -ne 0) {
            Write-Host ('[UiConfig] 生成器构建失败：{0}（exit {1}）⇒ 声明无法产出新鲜生成物' -f $generator.Name, $rc) -ForegroundColor Red
            exit 1
        }
    }
}

function Invoke-Generator([string]$Label, [scriptblock]$Action) {
    Write-Host ("[UiConfig] {0} ..." -f $Label) -ForegroundColor Cyan
    & $Action
    $rc = if ($null -ne $LASTEXITCODE) { [int]$LASTEXITCODE } else { 0 }
    if ($rc -ne 0) {
        Write-Host ("[UiConfig] {0} 失败（exit {1}）：声明无法产出新鲜生成物" -f $Label, $rc) -ForegroundColor Red
        exit 1
    }
}

function Invoke-Generation {
    $renderScript = Join-Path $PSScriptRoot 'Generate-RenderDeclarations.ps1'
    $bundleScript = Join-Path $PSScriptRoot 'Generate-UiBundle.ps1'
    $diagPath = Join-Path ([IO.Path]::GetTempPath()) ('ui-tool-diag-' + [guid]::NewGuid().ToString('N') + '.json')
    $guardArgs = @(Get-BuildGuardSessionArg)

    try {
        # 顺序即依赖：uiprogram（Card token）→ surface（消费 token）→ ui bundle（Config/ui 入口聚合）。
        Invoke-Generator '生成 uiprogram（Card config/ui → ui.generated.json）' {
            & $renderScript -Apply -Target uiprogram -DiagFile $diagPath
        }
        Invoke-Generator '生成 surface（appearance/surface.ushar → surface.generated.json）' {
            & $renderScript -Apply -Target surface -DiagFile $diagPath
        }
        Invoke-Generator '生成 ui bundle（ui.entry.ushar → dist/ui.generated.json + 期望指纹配置）' {
            & $bundleScript -Apply -FingerprintConfigPath $fingerprintConfigPath
        }

        # 唯一写者 = Card.Declaration.csproj 的 GenerateVoxelDeclarations（生成 + Sync 部署）；
        # 本脚本禁直写 ui-surface.generated.json（写点=1）。
        if ($null -ne $faceCard) {
            $cardProject = Join-Path $root ([string]$faceCard.Project)
            if (Test-Path -LiteralPath $cardProject -PathType Leaf) {
                Invoke-Generator '生成 Card 声明（唯一写者 = Card.Declaration.csproj 目标）' {
                    & dotnet build $cardProject -c $Configuration -t:GenerateVoxelDeclarations --nologo -v:q @guardArgs
                }
                if ((Test-Path -LiteralPath (Join-Path $root $cardArtifactRel) -PathType Leaf) -and
                    (-not $artifactRels.Contains($cardArtifactRel))) { $artifactRels.Add($cardArtifactRel) }
            }
            else {
                Write-Host ("[UiConfig] Card 声明工程缺失：{0}（无法生成）" -f $cardProject) -ForegroundColor DarkYellow
            }
        }

        $script:ToolDiagnostics = @(Read-ToolDiagnostics -Path $diagPath)
    }
    finally {
        Remove-Item -LiteralPath $diagPath -Force -ErrorAction SilentlyContinue
    }
}

# ── 主流程 ──
# 判定词单源：Auto/-Check 对外只输出 FreshnessVerdict.psd1 的受控词。
Import-Module (Join-Path $baselineUi 'UiPipelineParity.psm1') -Force -DisableNameChecking

if ($mode -eq 'Check') {
    $recompute = Invoke-ArtifactRecompute
    $wallpaperIssues = @(Test-WallpaperSelection)
    $parityIssues = @(Get-UiPipelineParityViolations -RepoRoot $root -Configuration $Configuration)
    foreach ($item in @($recompute.Warnings | Select-Object -First 12)) { Write-Host ('   - [warning] ' + $item) -ForegroundColor DarkYellow }
    $red = (@($recompute.Drift).Count -gt 0) -or ($wallpaperIssues.Count -gt 0) -or ($parityIssues.Count -gt 0)
    $verification = Get-UiVerificationStatus -Drift @($recompute.Drift) -Unavailable @($recompute.Unavailable) `
        -Warnings @($recompute.Warnings) -ErrorDiagnosticCount ([int]$recompute.ErrorDiagnosticCount) `
        -WarningDiagnosticCount ([int]$recompute.WarningDiagnosticCount)
    if (-not $red) {
        if (@($recompute.Unavailable).Count -gt 0) {
            Write-Host ("[UiConfig] {0}：{1}；{2}" -f (Test-VerdictWord 'Unrecorded(tool)'), (@($recompute.Unavailable) -join ', '), $verification.Summary) -ForegroundColor DarkGray
            exit 0
        }
        # 非 enforce 的内部诊断只可见化，不把 outputs=Fresh 冒充为 diagnostics=clean，也不升级为失败。
        $color = if (-not $verification.DiagnosticsClean) { 'Yellow' } else { 'Green' }
        Write-Host ("[UiConfig] {0}：声明源与生成物逐字节一致（生成器复算 + 工具身份）；{1}。" -f (Test-VerdictWord 'Fresh'), $verification.Summary) -ForegroundColor $color
        exit 0
    }
    if (@($recompute.Drift).Count -gt 0) {
        Write-Host '[UiConfig] 检测到配置陈旧（判定见下）：' -ForegroundColor Red
        foreach ($item in @($recompute.Drift | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    }
    foreach ($item in @($wallpaperIssues | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    foreach ($item in @($parityIssues | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    Write-Host '处置：pwsh Frame\PowerShellScript\Share\Ui\Invoke-UiConfigGeneration.ps1 -Apply' -ForegroundColor Yellow
    exit 1
}

$record = Read-Record
if ($mode -eq 'Auto' -and $null -ne $record) {
    $snapshot = New-Snapshot
    $verdict = Compare-Snapshot -Record $record -Snapshot $snapshot
    if ($verdict.Fresh) {
        $wallpaperIssues = @(Test-WallpaperSelection)
        $parityIssues = @(Get-UiPipelineParityViolations -RepoRoot $root -Configuration $Configuration)
        if ($wallpaperIssues.Count -eq 0 -and $parityIssues.Count -eq 0) {
            $recordDiagnostics = Get-UiRecordDiagnosticSummary -Record $record
            if ($recordDiagnostics.State -ne 'clean') {
                $recordDiagnosticWord = if ($recordDiagnostics.ErrorCount -gt 0) { "errors($($recordDiagnostics.ErrorCount))" } else { "warnings($($recordDiagnostics.WarningCount))" }
                Write-Host ("[UiConfig] {0}（record-fast-path; outputs unchanged）：outputs=Fresh; diagnostics={1}" -f (Test-VerdictWord 'Fresh'), $recordDiagnosticWord) -ForegroundColor DarkYellow
            }
            exit 0
        }
        Write-Host ('[UiConfig] {0}：壁纸/管线声明非法 ⇒ 拒绝通过' -f (Test-VerdictWord 'Stale(config)')) -ForegroundColor Red
        foreach ($item in @($wallpaperIssues | Select-Object -First 12)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
        foreach ($item in @($parityIssues | Select-Object -First 12)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
        exit 1
    }
    Write-Host ('[UiConfig] {0}（{1} 项）⇒ 重生成' -f $verdict.Verdict, @($verdict.Changed).Count) -ForegroundColor DarkYellow
    foreach ($c in @($verdict.Changed | Select-Object -First 12)) { Write-Host ('   - ' + $c) -ForegroundColor DarkYellow }
}

# 冷启动（无记录）：生成器面任一缺失 ⇒ Unrecorded(tool)（⊥，不判新鲜、不冒充通过）。
if ($mode -eq 'Auto' -and $null -eq $record) {
    $missingTools = @($faceOk | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root ([string]$_.Binary)) -PathType Leaf) })
    if ($missingTools.Count -gt 0) {
        $names = ($missingTools | ForEach-Object { $_.Id }) -join ', '
        Write-Host ("[UiConfig] {0}：生成工具未就绪（{1}），首次构建不判配置新鲜度。" -f (Test-VerdictWord 'Unrecorded(tool)'), $names) -ForegroundColor DarkGray
        exit 0
    }
}

# 有记录且产物存在但生成器缺失：不可重生成 ⇒ fail-closed（Stale(tool)）。
if ($null -ne $record -and $null -ne $faceCard) {
    $cardBinary = Join-Path $root ([string]$faceCard.Binary)
    if (-not (Test-Path -LiteralPath $cardBinary -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $root $cardArtifactRel) -PathType Leaf)) {
        Write-Host ('[UiConfig] {0}：Card 声明生成器缺失，无法重生成陈旧产物：{1}' -f (Test-VerdictWord 'Stale(tool)'), $cardBinary) -ForegroundColor Red
        exit 1
    }
}

# 生成前自举：用当前源码的生成器（-Check 不复算前不构建，保持只读）。
Sync-GeneratorBinaries
Invoke-Generation

$wallpaperAfter = @(Test-WallpaperSelection)
if ($wallpaperAfter.Count -gt 0) {
    Write-Host '[UiConfig] 壁纸声明非法（生成后校验）：' -ForegroundColor Red
    foreach ($item in @($wallpaperAfter | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    exit 1
}

# 构建期阻断 pipeline 分叉（门禁只在跑门时发现，此处提前到生成期）。
$parityAfter = @(Get-UiPipelineParityViolations -RepoRoot $root -Configuration $Configuration)
if ($parityAfter.Count -gt 0) {
    Write-Host ('[UiConfig] {0}：pipeline 声明分叉（dist ≠ Card）' -f (Test-VerdictWord 'Stale(config)')) -ForegroundColor Red
    foreach ($item in @($parityAfter | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    exit 1
}

$after = New-Snapshot
$missing = @($after.Artifacts.Keys | Where-Object { [string]$after.Artifacts[$_] -eq 'missing' })
if ($missing.Count -gt 0) {
    Write-Host ('[UiConfig] 生成后仍缺产物：{0}' -f ($missing -join ', ')) -ForegroundColor Red
    exit 1
}
Write-Record -Snapshot $after
Write-Host ("[UiConfig] {0}：已生成 {1} 份产物（sourceDigest={2}）。" -f (Test-VerdictWord 'Fresh'), $after.Artifacts.Count, $after.SourceDigest.Substring(0, 12)) -ForegroundColor Green
exit 0
