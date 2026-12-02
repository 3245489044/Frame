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
        （唯一生成器 = Card.Declaration.exe；exe 缺失时不可重生成）

    新鲜度判据（唯一权威）= 生成器复算：
      -Check 逐链调用生成器的 -Check / 临时目录复算，产物与复算逐字节（JSON 归一）比对；漂移即 exit 1。
      记录（ui-config-generation-v1）只承担「是否需要重生成」的触发，不再对外表达红/绿。
      记录额外登记生成器自身摘要：生成逻辑升级而声明源不变时，Auto 仍会重生成（不再永久 Fresh）。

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
    [string]$RecordPath = ''
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$mode = switch ($PSCmdlet.ParameterSetName) {
    'Check' { 'Check' }
    'Apply' { 'Apply' }
    default { 'Auto' }
}

if ([string]::IsNullOrWhiteSpace($RecordPath)) {
    # 按配置分账：card 产物路径含 Configuration，共用一份记录会在 Debug/Release 间来回判陈旧。
    $RecordPath = Join-Path $root ("BuildOutput\.build-gate\ui-config.generation.{0}.json" -f $Configuration)
}

$schema = 'ui-config-generation-v1'
$utf8NoBom = New-Object System.Text.UTF8Encoding $false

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
# surface 的 token 依赖（Card uiprogram 产物）：内容变化必须让 surface 判陈旧。
Add-Input 'Projects\Card\config\ui\ui.generated.json'

# ── 生成器面：生成逻辑变化必须让产物判陈旧 ──
$generatorRels = @(
    'Frame\PowerShellScript\Share\Ui\Generate-RenderDeclarations.ps1'
    'Frame\PowerShellScript\Share\Ui\Generate-UiBundle.ps1'
    'Frame\PowerShellScript\Share\Ui\UiBundleCompiler.psm1'
    'Frame\Usharp\BuildOutput\Debug\Usharp.Bundle.dll'
    'Frame\Usharp\BuildOutput\Debug\Usharp.Adapters.Declarations.dll'
    'Frame\Usharp\BuildOutput\Debug\Usharp.Emit.dll'
    ("Projects\Card\BuildOutput\Declaration\{0}\Card.Declaration.dll" -f $Configuration)
    # 校验器在 Card.Visual：只改校验规则（不改 Declaration）也必须让配置判陈旧。
    ("Projects\Card\BuildOutput\Declaration\{0}\Card.Visual.dll" -f $Configuration)
    ("Projects\Card\BuildOutput\Declaration\{0}\Card.Contract.dll" -f $Configuration)
)

# ── 产物面 ──
$cardArtifactRel = "Projects\Card\BuildOutput\Declaration\$Configuration\config\ui-surface.generated.json"
$artifactRels = [System.Collections.Generic.List[string]]::new()
$artifactRels.Add('Config\ui\surface.generated.json')
$artifactRels.Add('Config\ui\dist\ui.generated.json')
$artifactRels.Add('Config\ui\dist\ui.baseline.json')
$artifactRels.Add('Projects\Card\config\ui\ui.generated.json')
if (Test-Path -LiteralPath (Join-Path $root $cardArtifactRel) -PathType Leaf) { $artifactRels.Add($cardArtifactRel) }

function New-Snapshot {
    $inputs = [ordered]@{}
    foreach ($rel in ($inputList | Sort-Object)) { $inputs[$rel] = Get-FileDigest $rel }
    $sourceDigest = Get-TextDigest ((@($inputs.Keys | ForEach-Object { '{0}={1}' -f $_, $inputs[$_] })) -join "`n")

    $artifacts = [ordered]@{}
    foreach ($rel in ($artifactRels | Sort-Object)) { $artifacts[$rel] = Get-FileDigest $rel }
    $artifactsDigest = Get-TextDigest ((@($artifacts.Keys | ForEach-Object { '{0}={1}' -f $_, $artifacts[$_] })) -join "`n")

    $generators = [ordered]@{}
    foreach ($rel in ($generatorRels | Sort-Object)) { $generators[$rel] = Get-FileDigest $rel }
    $generatorsDigest = Get-TextDigest ((@($generators.Keys | ForEach-Object { '{0}={1}' -f $_, $generators[$_] })) -join "`n")

    return [pscustomobject]@{
        Inputs           = $inputs
        Artifacts        = $artifacts
        Generators       = $generators
        SourceDigest     = $sourceDigest
        ArtifactsDigest  = $artifactsDigest
        GeneratorsDigest = $generatorsDigest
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

    $sourceFresh = ([string]$Record.sourceDigest -eq [string]$Snapshot.SourceDigest)
    $artifactsFresh = ([string]$Record.artifactsDigest -eq [string]$Snapshot.ArtifactsDigest)
    # 旧记录没有 generators 段 ⇒ 视为生成器面未知（触发一次重生成，避免升级后永久 Fresh）。
    $generatorsFresh = ($null -ne $Record.PSObject.Properties['generatorsDigest']) -and
        ([string]$Record.generatorsDigest -eq [string]$Snapshot.GeneratorsDigest)
    if (-not $generatorsFresh) { $changed.Add('生成器变化: 生成逻辑或工具已更新') }
    return [pscustomobject]@{
        Fresh   = ($sourceFresh -and $artifactsFresh -and $generatorsFresh)
        Changed = @($changed)
    }
}

function Write-Record([object]$Snapshot) {
    $dir = Split-Path -Parent $RecordPath
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $record = [ordered]@{
        schema           = $schema
        generatedUtc     = [DateTime]::UtcNow.ToString('o')
        configuration    = $Configuration
        sourceDigest     = $Snapshot.SourceDigest
        artifactsDigest  = $Snapshot.ArtifactsDigest
        generatorsDigest = $Snapshot.GeneratorsDigest
        inputs           = $Snapshot.Inputs
        artifacts        = $Snapshot.Artifacts
        generators       = $Snapshot.Generators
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
function Invoke-ArtifactRecompute {
    $drift = [System.Collections.Generic.List[string]]::new()
    $unavailable = [System.Collections.Generic.List[string]]::new()
    $renderScript = Join-Path $PSScriptRoot 'Generate-RenderDeclarations.ps1'
    $bundleScript = Join-Path $PSScriptRoot 'Generate-UiBundle.ps1'
    $cardExe = Join-Path $root ("Projects\Card\BuildOutput\Declaration\{0}\Card.Declaration.dll" -f $Configuration)

    if (-not (Test-Path -LiteralPath $renderScript -PathType Leaf)) {
        $unavailable.Add($renderScript)
    }
    else {
        foreach ($target in @('uiprogram', 'surface')) {
            & $renderScript -Check -Target $target | Out-Host
            if ($LASTEXITCODE -ne 0) { $drift.Add(("渲染声明复算≠产物：{0}" -f $target)) }
        }
    }

    if (-not (Test-Path -LiteralPath $bundleScript -PathType Leaf)) {
        $unavailable.Add($bundleScript)
    }
    else {
        & $bundleScript -Check | Out-Host
        if ($LASTEXITCODE -ne 0) { $drift.Add('ui bundle 复算≠产物：dist/ui.generated.json + ui.baseline.json') }
    }

    $cardArtifact = Join-Path $root $cardArtifactRel
    if (-not (Test-Path -LiteralPath $cardExe -PathType Leaf)) {
        # 生成器缺失：产物存在 ⇒ 不可复算（红）；产物也不存在 ⇒ 冷启动 Unrecorded。
        if (Test-Path -LiteralPath $cardArtifact -PathType Leaf) { $drift.Add(('Card 声明产物存在但生成器缺失，无法复算：{0}' -f $cardExe)) }
        else { $unavailable.Add($cardExe) }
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

    return [pscustomobject]@{ Drift = @($drift); Unavailable = @($unavailable) }
}

# ── 生成器自举：配置生成早于 msbuild；若生成器二进制落后于源码，会拿旧规则判新声明 ──
# 事故：2026-12-02 校验器把 alpha_property 改为 structural，但 BuildOutput\Declaration 仍是旧 DLL，
# 生成期以旧规则拒绝新声明（ui.decl.alpha-property）⇒ 构建在编译前中止。
# 判据 = 源文件最新写入时间 > 二进制写入时间（与 MSBuild 增量同一语义）；命中即先构建工具。
# 最终验收仍由内容指纹承担（record / -Check 复算），本段只负责「用当前源码的工具做生成」。
$script:GeneratorBootstrap = @(
    @{
        Name = 'Card.Declaration'
        Project = 'Projects\Card\Card.Declaration\Card.Declaration.csproj'
        Binary = 'Projects\Card\BuildOutput\Declaration\{configuration}\Card.Declaration.dll'
        Sources = @(
            'Projects\Card\Card.Declaration'
            'Projects\Card\Card.Visual'
            'Projects\Card\Card.Contract'
            'Projects\Card\Card.Declaration.Compiler'
        )
        FollowConfiguration = $true
    }
    @{
        # 生成脚本固定读取 Debug 路径的 Bundle（与 Configuration 无关），故此处恒 Debug。
        Name = 'Usharp.Bundle'
        Project = 'Frame\Usharp\src\Usharp.Bundle\Usharp.Bundle.csproj'
        Binary = 'Frame\Usharp\BuildOutput\Debug\Usharp.Bundle.dll'
        Sources = @('Frame\Usharp\src')
        FollowConfiguration = $false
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

function Sync-GeneratorBinaries {
    foreach ($generator in $script:GeneratorBootstrap) {
        $project = Join-Path $root $generator.Project
        if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { continue }
        $config = if ($generator.FollowConfiguration) { $Configuration } else { 'Debug' }
        $binaryRel = $generator.Binary.Replace('{configuration}', $config)
        $binary = Join-Path $root $binaryRel
        $latest = Get-GeneratorSourceWriteUtc -RepoRoot $root -RelativeRoots $generator.Sources
        if (Test-Path -LiteralPath $binary -PathType Leaf) {
            $binaryUtc = (Get-Item -LiteralPath $binary).LastWriteTimeUtc
            if ($binaryUtc -ge $latest) { continue }
        }

        Write-Host ('[UiConfig] 生成器二进制落后于源码 ⇒ 先构建 {0}（{1}）' -f $generator.Name, $binaryRel) -ForegroundColor DarkYellow
        & dotnet build $project -c $config --nologo -v:q | Out-Host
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
    # 生成器是 Windows apphost exe：经 dotnet 执行的是同目录的 dll（与 Card.Declaration.csproj 的 Exec 同口径）。
    $cardExe = Join-Path $root ("Projects\Card\BuildOutput\Declaration\{0}\Card.Declaration.dll" -f $Configuration)

    # 顺序即依赖：uiprogram（Card token）→ surface（消费 token）→ ui bundle（Config/ui 入口聚合）。
    Invoke-Generator '生成 uiprogram（Card config/ui → ui.generated.json）' {
        & $renderScript -Apply -Target uiprogram
    }
    Invoke-Generator '生成 surface（appearance/surface.ushar → surface.generated.json）' {
        & $renderScript -Apply -Target surface
    }
    Invoke-Generator '生成 ui bundle（ui.entry.ushar → dist/ui.generated.json）' {
        & $bundleScript -Apply
    }

    if (Test-Path -LiteralPath $cardExe -PathType Leaf) {
        $declConfigDir = Join-Path $root ("Projects\Card\BuildOutput\Declaration\{0}\config" -f $Configuration)
        Invoke-Generator '生成 Card 声明（Projects/Card/config → ui-surface.generated.json）' {
            & dotnet $cardExe --root $cardConfigRoot --out-dir $declConfigDir
        }
        if (Test-Path -LiteralPath (Join-Path $root $cardArtifactRel) -PathType Leaf) {
            if (-not $artifactRels.Contains($cardArtifactRel)) { $artifactRels.Add($cardArtifactRel) }
        }
    }
    else {
        Write-Host ("[UiConfig] 跳过 Card 声明：生成器缺失（{0}）" -f $cardExe) -ForegroundColor DarkYellow
    }
}

# ── 主流程 ──
if ($mode -eq 'Check') {
    $recompute = Invoke-ArtifactRecompute
    $wallpaperIssues = @(Test-WallpaperSelection)
    if (@($recompute.Drift).Count -eq 0 -and $wallpaperIssues.Count -eq 0) {
        if (@($recompute.Unavailable).Count -gt 0) {
            Write-Host ("[UiConfig] Unrecorded（生成器不可得，⊥ 不判定）：{0}" -f (@($recompute.Unavailable) -join ', ')) -ForegroundColor DarkGray
            exit 0
        }
        Write-Host '[UiConfig] OK：声明源与生成物逐字节一致（生成器复算）。' -ForegroundColor Green
        exit 0
    }
    if (@($recompute.Drift).Count -gt 0) {
        Write-Host '[UiConfig] 检测到配置陈旧（生成器复算 ≠ 磁盘产物）：' -ForegroundColor Red
        foreach ($item in @($recompute.Drift | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    }
    foreach ($item in @($wallpaperIssues | Select-Object -First 40)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
    Write-Host '处置：pwsh Frame\PowerShellScript\Share\Ui\Invoke-UiConfigGeneration.ps1 -Apply' -ForegroundColor Yellow
    exit 1
}

$record = Read-Record
if ($mode -eq 'Auto' -and $null -ne $record) {
    $snapshot = New-Snapshot
    $verdict = Compare-Snapshot -Record $record -Snapshot $snapshot
    if ($verdict.Fresh) {
        $wallpaperIssues = @(Test-WallpaperSelection)
        if ($wallpaperIssues.Count -eq 0) { exit 0 }
        Write-Host ('[UiConfig] 壁纸声明非法（{0} 项）⇒ 重新校验前拒绝通过' -f $wallpaperIssues.Count) -ForegroundColor Red
        foreach ($item in @($wallpaperIssues | Select-Object -First 12)) { Write-Host ('   - ' + $item) -ForegroundColor Red }
        exit 1
    }
    Write-Host ('[UiConfig] 配置陈旧（{0} 项）⇒ 重生成' -f @($verdict.Changed).Count) -ForegroundColor DarkYellow
    foreach ($c in @($verdict.Changed | Select-Object -First 12)) { Write-Host ('   - ' + $c) -ForegroundColor DarkYellow }
}

# 冷启动（无记录）：生成工具未就绪时不阻断首次构建（Unrecorded，不冒充通过）。
if ($mode -eq 'Auto' -and $null -eq $record) {
    $toolDll = Join-Path $root 'Frame\Usharp\BuildOutput\Debug\Usharp.Bundle.dll'
    if (-not (Test-Path -LiteralPath $toolDll -PathType Leaf)) {
        Write-Host ("[UiConfig] Unrecorded：生成工具未就绪（{0}），首次构建不判配置新鲜度。" -f $toolDll) -ForegroundColor DarkGray
        exit 0
    }
}

# Card 生成器缺失时：若已有记录（说明此前可生成），陈旧即不可修复 ⇒ fail-closed。
$cardExePath = Join-Path $root ("Projects\Card\BuildOutput\Declaration\{0}\Card.Declaration.dll" -f $Configuration)
if ($null -ne $record -and -not (Test-Path -LiteralPath $cardExePath -PathType Leaf) -and
    (Test-Path -LiteralPath (Join-Path $root $cardArtifactRel) -PathType Leaf)) {
    Write-Host ('[UiConfig] Card 声明生成器缺失，无法重生成陈旧产物：{0}' -f $cardExePath) -ForegroundColor Red
    exit 1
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

$after = New-Snapshot
$missing = @($after.Artifacts.Keys | Where-Object { [string]$after.Artifacts[$_] -eq 'missing' })
if ($missing.Count -gt 0) {
    Write-Host ('[UiConfig] 生成后仍缺产物：{0}' -f ($missing -join ', ')) -ForegroundColor Red
    exit 1
}
Write-Record -Snapshot $after
Write-Host ("[UiConfig] OK：已生成 {0} 份产物（sourceDigest={1}）。" -f $after.Artifacts.Count, $after.SourceDigest.Substring(0, 12)) -ForegroundColor Green
exit 0
