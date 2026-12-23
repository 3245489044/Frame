<#
.SYNOPSIS
    常量生成器（G5）—— 从 declared-manifest.constants 生成 C# partial 成员视图。

.DESCRIPTION
    真源 = Config\**\*.ushar 的 [Const] 单元（经 DeclaredBundleBuilder 单点编译 → declared-manifest.json）。
    本器把 manifest.constants 展开为「同名 partial 类型 + public const 成员」，供编译期引用与手抄漂移检测；
    生成物禁手改（新鲜度由 Check-GeneratedArtifactsDrift 兜底）。

    口径（逐字，禁改写）：
      · target / 成员名 / 值表达式原样输出（禁 Pascal↔kebab 转换、禁引号/转义改写）；
      · 同 target 的多个单元（按 valueType 拆分）合并为**一个**类型分部；
      · 序 = 单元 target 升序 → valueType 升序 → 成员声明序（同输入两次输出逐字节相同）。

    类型存在性（C9，属生成期判据；内核不承担领域坐标）：-SourceRoot 内须存在同 kind 的 partial 类型，
    否则报错且不写产物（禁生成不可编译代码）。

.PARAMETER Manifest
    declared-manifest.json 路径（仓库相对或绝对）。

.PARAMETER OutFile
    输出 .cs 路径（缺省 = Agent.Contract\Generated\GeneratedContractConstants.g.cs）。

.PARAMETER SourceRoot
    目标类型所在源码根（缺省 = Projects\Plug\Agent\src\Agent.Contract）。

.PARAMETER Check
    只校验（生成到临时文件并与现有产物逐字节比较；不一致 ⇒ 退出码 1，不写盘）。
#>
[CmdletBinding()]
param(
    [string]$Manifest = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json',
    [string]$OutFile = '',
    [string]$SourceRoot = 'Projects\Plug\Agent\src\Agent.Contract',
    # 仅生成 target 以该前缀开头的 [Const]（供多模块分根生成，如 Agent.Tool.Contract）。
    [string]$TargetPrefix = 'Agent.Contract.',
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
Import-Module (Join-Path $PSScriptRoot 'UsharpSourceScan.psm1') -Force

function Resolve-Repo([string]$Path) {
    if ([System.IO.Path]::IsPathRooted($Path)) { return $Path }
    return (Join-Path $root $Path)
}

$manifestAbs = Resolve-Repo $Manifest
if (-not (Test-Path -LiteralPath $manifestAbs)) { Write-Error "manifest 缺失：$manifestAbs"; exit 2 }

if (-not $OutFile) { $OutFile = 'Projects\Plug\Agent\src\Agent.Contract\Generated\GeneratedContractConstants.g.cs' }
$outAbs = Resolve-Repo $OutFile
$sourceAbs = Resolve-Repo $SourceRoot

$m = Get-Content -LiteralPath $manifestAbs -Raw -Encoding UTF8 | ConvertFrom-Json
$units = @($m.constants)
if (-not [string]::IsNullOrWhiteSpace($TargetPrefix)) {
    $units = @($units | Where-Object { ([string]$_.target).StartsWith($TargetPrefix, [StringComparison]::Ordinal) })
}

# ---- 分组（一次遍历：target → 成员；序 = target → valueType → 声明序）----
$byTarget = [ordered]@{}
$orderedUnits = $units | Sort-Object -Property @{ Expression = { $_.target } }, @{ Expression = { $_.valueType } }
foreach ($unit in $orderedUnits) {
    if (-not $byTarget.Contains($unit.target)) {
        $byTarget[$unit.target] = [pscustomobject]@{
            Target   = $unit.target
            Kind     = $unit.kind
            Modifier = $unit.modifier
            Members  = New-Object System.Collections.Generic.List[object]
        }
    }
    foreach ($member in @($unit.members)) {
        $byTarget[$unit.target].Members.Add([pscustomobject]@{
            Name      = $member.name
            Value     = $member.value
            ValueType = $unit.valueType
        })
    }
}

# ---- 索引（类型存在性 + 形态；排除策略单源 = UsharpSourceScan）----
$index = @{}
foreach ($type in (Get-UsharpSourceIndex -SourceRoot $sourceAbs)) { $index[$type.FullName] = $type }

# ---- C9 类型存在性（全名精确 + kind + partial）与值形态能力（生成器可编译）----
$errors = New-Object System.Collections.Generic.List[string]
foreach ($entry in $byTarget.Values) {
    if (-not $index.ContainsKey($entry.Target)) {
        $errors.Add("US8209 [Const] $($entry.Target)：源码根内未找到同名类型（SourceRoot=$SourceRoot）")
        continue
    }

    $type = $index[$entry.Target]
    if ($type.Kind -ne $entry.Kind) {
        $errors.Add(("US8209 [Const] {0}：声明 kind={1} 与源类型 kind={2} 不一致（{3}:{4}）" -f $entry.Target, $entry.Kind, $type.Kind, $type.Path, $type.LineNumber))
    }
    elseif (-not $type.IsPartial) {
        $errors.Add(("US8209 [Const] {0}：源类型未声明 partial（{1}:{2}）" -f $entry.Target, $type.Path, $type.LineNumber))
    }

    foreach ($member in $entry.Members) {
        if ((Get-UsharpMemberValueKind $member.Value) -eq 'invalid') {
            $errors.Add("US8210 [Const] $($entry.Target).$($member.Name)：值 '$($member.Value)' 生成器不可表达（仅字面量/nameof/引用）")
        }
    }
}

if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    exit 3
}

# ---- 形态映射（生成侧必须与源类型一致）----
function Get-Declaration([string]$kind, [string]$modifier) {
    switch ($kind) {
        'class' {
            switch ($modifier) {
                'static'   { return 'public static partial class' }
                'sealed'   { return 'public sealed partial class' }
                'abstract' { return 'public abstract partial class' }
                default    { return 'public partial class' }
            }
        }
        'record' {
            if ($modifier -eq 'sealed') { return 'public sealed partial record' }
            return 'public partial record'
        }
        'struct' { return 'public partial struct' }
        default  { throw "unsupported kind: $kind" }
    }
}

# ---- 生成（$byTarget 已在 C9 前一次分组；此处只渲染）----

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine('// <auto-generated/>')
[void]$sb.AppendLine('// 此文件由 Generate-ContractConstants.ps1 从 declared-manifest.constants 生成，禁止手工编辑。')
[void]$sb.AppendLine('// 真源 = Config\**\*.ushar 的 [Const] 单元（经 DeclaredBundleBuilder 单点编译）。')

$currentNamespace = $null
foreach ($entry in $byTarget.Values) {
    $parts = $entry.Target.Split('.')
    $typeName = $parts[-1]
    $ns = ($parts[0..($parts.Length - 2)] -join '.')

    if ($ns -ne $currentNamespace) {
        if ($null -ne $currentNamespace) { [void]$sb.AppendLine('}') }
        [void]$sb.AppendLine("namespace $ns")
        [void]$sb.AppendLine('{')
        $currentNamespace = $ns
    }

    [void]$sb.AppendLine('    ' + (Get-Declaration $entry.Kind $entry.Modifier) + ' ' + $typeName)
    [void]$sb.AppendLine('    {')
    foreach ($member in $entry.Members) {
        [void]$sb.AppendLine('        public const ' + $member.ValueType + ' ' + $member.Name + ' = ' + $member.Value + ';')
    }
    [void]$sb.AppendLine('    }')
    [void]$sb.AppendLine('')
}
if ($null -ne $currentNamespace) { [void]$sb.AppendLine('}') }

$content = $sb.ToString()
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$memberCount = (($byTarget.Values | ForEach-Object { $_.Members.Count }) | Measure-Object -Sum).Sum

if ($Check) {
    if (-not (Test-Path -LiteralPath $outAbs)) { Write-Host '[DRIFT] 产物缺失' -ForegroundColor Red; exit 1 }
    $existing = [System.IO.File]::ReadAllText($outAbs)
    if ($existing -ne $content) { Write-Host '[DRIFT] 产物与生成结果不一致（重跑本器）' -ForegroundColor Red; exit 1 }
    Write-Host ('[OK] 常量产物一致：units={0} members={1}' -f $byTarget.Count, $memberCount) -ForegroundColor Green
    exit 0
}

$dir = Split-Path $outAbs -Parent
if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
[System.IO.File]::WriteAllText($outAbs, $content, $utf8NoBom)
Write-Host ('[OK] 已生成 GeneratedContractConstants：units={0} members={1}' -f $byTarget.Count, $memberCount) -ForegroundColor Green
Write-Host ("  写出: {0}" -f $outAbs) -ForegroundColor Green
exit 0
