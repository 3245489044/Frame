#requires -Version 5.1
<#
.SYNOPSIS
    日志模板绑定门禁（LogTemplateBinding）—— 「模板声明」与「调用点载荷」必须对得上。

.DESCRIPTION
    判据载体 = 结构事实（不含执行者叙述）：
      T1 模板面：全部 *_log_messages.json 的 msgId → {占位符}
      C1 未登记：调用点 msgId 不在模板面 ⇒ 运行期只会打 WARN + 原始模板（实例：Command_Show / MainForm_restore_bounds）
      C2 漏绑定：模板占位符 ∉ 调用点匿名对象键集 ⇒ 运行期打出字面量（实例：RelationPlanProvider 传 {errors}，模板要 {message}）
    模式：默认报告；-Check 仅对「基线之外的新问题」判红；-WriteBaseline 写当前问题集（治理存量，不豁免新增）。
    基线：Frame\PowerShellScript\Baselines\Process\LogTemplateBinding.psd1

    权威：axioms:AX-META.FormatFidelity / AX.NoSilentOutlet
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$WriteBaseline,
    [switch]$SelfTest,
    # registry 对拍（consistencyCheck 的**唯一实现**）：registered 登记项 ↔ 目标词表 level/template/placeholders。
    [switch]$RegistryCheck,
    # 翻档开关（shadow→enforce）：默认只统计并可见化，避免机制上线即把门禁判红。
    [switch]$EnforcePayloadUnused,
    [switch]$EnforceFailureLevel
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..\..')).Path
}

$baselineRel = 'Frame\PowerShellScript\Baselines\Process\LogTemplateBinding.psd1'
$baselinePath = Join-Path $Root $baselineRel
$excludeRx = '\\(obj|bin|BuildOutput|_deprecated|Runtime|node_modules)\\'

# ── RegistryCheck：registry ↔ 词表对拍（单一实现点） ──
# 消费方 = LogMessagesRegistry.json 的 consistencyCheck.command（禁再内嵌第二份 PowerShell）。
# 判据：每条 status=registered ∧ channel=msgId 的登记项，在目标词表里存在，且
#       level（逐字）/ template（逐字）/ placeholders（集合）三处一致；差异打印 <kind>:<msgId> 并 exit 1。
if ($RegistryCheck) {
    $regPath = Join-Path $Root 'Frame\PowerShellScript\Operation\DSL\Registry\LogMessagesRegistry.json'
    if (-not (Test-Path -LiteralPath $regPath)) {
        Write-Host "[RegistryCheck] 注册表不存在：$regPath"
        exit 2
    }
    $reg = Get-Content -LiteralPath $regPath -Raw | ConvertFrom-Json
    $vocabCache = @{}
    $bad = [System.Collections.Generic.List[string]]::new()
    $checkedCount = 0
    foreach ($r in @($reg.reservations)) {
        if ($null -eq $r) { continue }
        if ([string]$r.status -ne 'registered' -or [string]$r.channel -ne 'msgId') { continue }
        $checkedCount++
        $id = [string]$r.msgId
        if ([string]::IsNullOrWhiteSpace([string]$r.file)) { $bad.Add("no-file:$id"); continue }
        $vocabFile = Join-Path $Root ([string]$r.file)
        if (-not $vocabCache.ContainsKey($vocabFile)) {
            if (-not (Test-Path -LiteralPath $vocabFile)) { $bad.Add("missing-vocabulary:$id"); continue }
            $vocabCache[$vocabFile] = Get-Content -LiteralPath $vocabFile -Raw | ConvertFrom-Json
        }
        $prop = $vocabCache[$vocabFile].messages.PSObject.Properties[$id]
        if ($null -eq $prop) { $bad.Add("missing-in-vocabulary:$id"); continue }
        $vocab = $prop.Value
        if ([string]$vocab.template -ne [string]$r.template) { $bad.Add("template-diff:$id") }
        if ([string]$vocab.level -ne [string]$r.level) { $bad.Add("level-diff:$id") }
        $tplPh = @([regex]::Matches([string]$vocab.template, '\{([A-Za-z_][A-Za-z0-9_]*)\}') |
                ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        $regPh = @(@($r.placeholders) | ForEach-Object { [string]$_ } | Where-Object { $_ } | Sort-Object -Unique)
        if (($tplPh -join ',') -ne ($regPh -join ',')) { $bad.Add("placeholders-diff:$id") }
    }
    Write-Host ("[RegistryCheck] registered 登记项={0} 差异={1}" -f $checkedCount, $bad.Count)
    if ($bad.Count -eq 0) {
        Write-Host '[RegistryCheck] PASS'
        exit 0
    }
    foreach ($b in $bad) { Write-Host "[RegistryCheck] $b" }
    exit 1
}

function Get-SourceFiles {
    param([string]$Base, [string[]]$Roots, [string]$Filter)
    foreach ($rel in $Roots) {
        $dir = Join-Path $Base $rel
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        Get-ChildItem -LiteralPath $dir -Filter $Filter -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch $excludeRx }
    }
}

# ── T1 模板面 ──
$templateMap = [System.Collections.Generic.Dictionary[string, System.Collections.Generic.HashSet[string]]]::new([StringComparer]::Ordinal)
# 字段名按大小写不敏感比对：运行期 LogTemplateBinder.Bind 已改为 OrdinalIgnoreCase（template=Membership / payload=membership 合法），
# 门禁必须与运行期同一口径，否则会把已可绑定的字段误判为 missing/payload-unused（模板/载荷键集合均用 OrdinalIgnoreCase）。
# M1：模板显式声明「字段恒定随行但故意不渲染」的唯一合法出口（LogMessagesRegistry.requiredFields.carried）。
$carriedMap = [System.Collections.Generic.Dictionary[string, System.Collections.Generic.HashSet[string]]]::new([StringComparer]::Ordinal)
# M2：msgId → level（词表条目优先；注册表 reservations 补充未落词表的键）。
$levelMap = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
foreach ($file in Get-SourceFiles -Base $Root -Roots @('Frame\CsharpPrj', 'Projects') -Filter '*_log_messages.json') {
    try { $json = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json } catch { continue }
    if ($null -eq $json.messages) { continue }
    foreach ($prop in $json.messages.PSObject.Properties) {
        if ($prop.Value.PSObject.Properties['level']) { $levelMap[$prop.Name] = [string]$prop.Value.level }
        if ($prop.Value.PSObject.Properties['carried']) {
            if (-not $carriedMap.ContainsKey($prop.Name)) {
                $carriedMap[$prop.Name] = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            }
            foreach ($c in @($prop.Value.carried)) {
                if (-not [string]::IsNullOrWhiteSpace([string]$c)) { [void]$carriedMap[$prop.Name].Add([string]$c) }
            }
        }
        $tpl = $prop.Value.template
        if ([string]::IsNullOrWhiteSpace($tpl)) { continue }
        if (-not $templateMap.ContainsKey($prop.Name)) {
            $templateMap[$prop.Name] = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        }
        foreach ($m in [regex]::Matches($tpl, '\{([A-Za-z_][A-Za-z0-9_]*)\}')) {
            [void]$templateMap[$prop.Name].Add($m.Groups[1].Value)
        }
    }
}

# M2：注册表分级（reservations）——未落词表的 msgId 也要能判「失败/降级级必须已登记模板」。
$registryRel = 'Frame\PowerShellScript\Operation\DSL\Registry\LogMessagesRegistry.json'
$registryPath = Join-Path $Root $registryRel
if (Test-Path -LiteralPath $registryPath) {
    try {
        $registry = Get-Content -LiteralPath $registryPath -Raw | ConvertFrom-Json
        foreach ($r in @($registry.reservations)) {
            if ($null -eq $r -or [string]::IsNullOrWhiteSpace([string]$r.msgId)) { continue }
            if (-not $levelMap.ContainsKey([string]$r.msgId) -and $r.PSObject.Properties['level']) {
                $levelMap[[string]$r.msgId] = [string]$r.level
            }
        }
    } catch { }
}

# ── C1/C2 调用点 ──
$issues = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
# shadow 面：机制已接线但未翻档的问题集（与基线同一形状，翻档时并入 $issues）。
$shadowIssues = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$callHeadRx = [regex]'\.Log\(\s*"(?<id>[A-Za-z][A-Za-z0-9_]*)"'

function Get-BalancedSpan {
    param([string]$Text, [int]$OpenIndex, [char]$Open, [char]$Close)
    if ($OpenIndex -lt 0 -or $OpenIndex -ge $Text.Length -or $Text[$OpenIndex] -ne $Open) { return $null }
    $depth = 0
    $quote = [char]0
    for ($i = $OpenIndex; $i -lt $Text.Length; $i++) {
        $ch = $Text[$i]
        if ($quote -ne [char]0) {
            if ($ch -eq $quote) { $quote = [char]0 }
            continue
        }
        if ($ch -eq '"' -or $ch -eq "'") { $quote = $ch; continue }
        if ($ch -eq $Open) { $depth++ }
        elseif ($ch -eq $Close) {
            $depth--
            if ($depth -eq 0) { return $Text.Substring($OpenIndex + 1, $i - $OpenIndex - 1) }
        }
    }
    return $null
}

function Get-PayloadKeys {
    param([string]$ArgSpan)
    $keys = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    # 注意：PowerShell 会把 HashSet 逐项摊平，必须用逗号阻止展开（否则空集变成 $null）。
    # 返回 $null = 该调用点载荷不是匿名对象字面量（变量/字典/记录）⇒ 本门不做绑定判定（避免假红）。
    if ([string]::IsNullOrWhiteSpace($ArgSpan)) { return $null }

    # 找到 new 之后的第一个 '{'（允许 new { ... } / new\n{ ... }）
    $m = [regex]::Match($ArgSpan, '\bnew\s*\{')
    if (-not $m.Success) { return $null }

    $openIndex = $m.Index + $m.Length - 1
    $body = Get-BalancedSpan -Text $ArgSpan -OpenIndex $openIndex -Open '{' -Close '}'
    if ($null -eq $body) { return $null }

    # 顶层逗号切分（嵌套括号内的逗号不切）
    $depth = 0; $quote = [char]0; $start = 0
    $parts = @()
    for ($i = 0; $i -lt $body.Length; $i++) {
        $ch = $body[$i]
        if ($quote -ne [char]0) { if ($ch -eq $quote) { $quote = [char]0 }; continue }
        if ($ch -eq '"' -or $ch -eq "'") { $quote = $ch; continue }
        if ($ch -in @('(', '[', '{')) { $depth++; continue }
        if ($ch -in @(')', ']', '}')) { $depth--; continue }
        if ($ch -eq ',' -and $depth -eq 0) { $parts += $body.Substring($start, $i - $start); $start = $i + 1 }
    }
    $parts += $body.Substring($start)

    foreach ($part in $parts) {
        $name = ($part -split '=')[0].Trim()
        if ($name -match '^[A-Za-z_][A-Za-z0-9_]*$') { [void]$keys.Add($name) }
    }
    return ,$keys
}

foreach ($file in Get-SourceFiles -Base $Root -Roots @('Frame\CsharpPrj', 'Projects') -Filter '*.cs') {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ([string]::IsNullOrEmpty($text)) { continue }
    if ($text.IndexOf('.Log(', [StringComparison]::Ordinal) -lt 0) { continue }

    foreach ($m in $callHeadRx.Matches($text)) {
        $id = $m.Groups['id'].Value
        if ($id.IndexOf('_') -lt 0) { continue }

        # Log( 的实参区间：从 id 之后的 '(' 起做括号配对（内部函数调用的 ')' 不再截断）
        $openParen = $text.IndexOf('(', $m.Index)
        $argSpan = Get-BalancedSpan -Text $text -OpenIndex $openParen -Open '(' -Close ')'
        if ($null -eq $argSpan) { continue }

        $keys = Get-PayloadKeys -ArgSpan $argSpan

        if (-not $templateMap.ContainsKey($id)) {
            [void]$issues.Add("unregistered:${id}")
            # M2：失败/降级级 msgId 不得只靠运行期 WARN（构建期红）。
            $declaredLevel = if ($levelMap.ContainsKey($id)) { $levelMap[$id] } else { '' }
            if ($declaredLevel -in @('Error', 'Critical', 'Fatal', 'Warning')) {
                [void]$shadowIssues.Add("unregistered-failure:${id}")
                if ($EnforceFailureLevel) { [void]$issues.Add("unregistered-failure:${id}") }
            }
            continue
        }

        if ($null -eq $keys) { continue }

        foreach ($need in $templateMap[$id]) {
            if (-not $keys.Contains($need)) {
                [void]$issues.Add("missing:${id}:${need}")
            }
        }

        # M1：payload-unused = 提供键 ∖ 模板占位符 ∖ carried（carried 是唯一合法豁免出口）。
        foreach ($provided in $keys) {
            if ($templateMap[$id].Contains($provided)) { continue }
            if ($carriedMap.ContainsKey($id) -and $carriedMap[$id].Contains($provided)) { continue }
            [void]$shadowIssues.Add("payload-unused:${id}:${provided}")
            if ($EnforcePayloadUnused) { [void]$issues.Add("payload-unused:${id}:${provided}") }
        }
    }
}

if ($SelfTest) {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ltb-selftest-" + [guid]::NewGuid().ToString('N'))
    $csDir = Join-Path $tmp 'Frame\CsharpPrj\Fixture'
    $regDir = Join-Path $tmp 'Frame\PowerShellScript\Operation\DSL\Registry'
    New-Item -ItemType Directory -Path $csDir -Force | Out-Null
    New-Item -ItemType Directory -Path $regDir -Force | Out-Null

    Set-Content -LiteralPath (Join-Path $csDir 'fixture_log_messages.json') -Encoding UTF8 -Value @'
{
  "messages": {
    "Good_Entry": { "template": "a={a}", "level": "Info", "carried": ["b"] }
  }
}
'@
    Set-Content -LiteralPath (Join-Path $csDir 'Fixture.cs') -Encoding UTF8 -Value @'
internal static class Fixture
{
    internal static void Run()
    {
        FixtureLog.Log("Good_Entry", new { a = 1, b = 2, c = 3 });
        FixtureLog.Log("Emergency_Fail", new { x = 1 });
    }
}
'@
    Set-Content -LiteralPath (Join-Path $regDir 'LogMessagesRegistry.json') -Encoding UTF8 -Value @'
{ "reservations": [ { "msgId": "Emergency_Fail", "channel": "msgId", "level": "Error" } ] }
'@

    $out = (& $PSCommandPath -Root $tmp -EnforcePayloadUnused -EnforceFailureLevel *>&1 | Out-String)
    $hitUnused = $out -match 'payload-unused:Good_Entry:c'
    $skipCarried = -not ($out -match 'payload-unused:Good_Entry:b')
    $hitFatal = $out -match 'unregistered-failure:Emergency_Fail'
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue

    if ($hitUnused -and $skipCarried -and $hitFatal) {
        Write-Host '[LogTemplateBinding] SelfTest PASS（carried 豁免 / 多余键判红 / 失败级未登记判红）'
        exit 0
    }
    Write-Host "[LogTemplateBinding] SelfTest FAIL（payload-unused=$hitUnused carried-ok=$skipCarried fatal=$hitFatal）"
    exit 1
}

$current = @($issues | Sort-Object)
$known = @()
if (Test-Path -LiteralPath $baselinePath) {
    try {
        $data = Import-PowerShellDataFile -LiteralPath $baselinePath
        if ($data.ContainsKey('KnownIssues')) { $known = @($data.KnownIssues) }
    } catch { }
}
$new = @($current | Where-Object { $known -notcontains $_ })

if ($WriteBaseline) {
    $dir = Split-Path -Parent $baselinePath
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $body = "@{`r`n    # 存量基线（只降不升）：新增问题不得写入此处，须修真因。`r`n    KnownIssues = @(`r`n"
    foreach ($i in $current) {
        $safe = $i -replace "'", "''"
        $body += "        '$safe'`r`n"
    }
    $body += "    )`r`n}`r`n"
    Set-Content -LiteralPath $baselinePath -Value $body -Encoding UTF8
    Write-Host "[LogTemplateBinding] 基线已写入: $baselineRel（$($current.Count) 条）"
    exit 0
}

Write-Host "[LogTemplateBinding] 模板=$($templateMap.Count) 当前问题=$($current.Count) 基线=$($known.Count) 新增=$($new.Count)"
Write-Host "[LogTemplateBinding] shadow: payload-unused=$(@($shadowIssues | Where-Object { $_ -like 'payload-unused:*' }).Count) unregistered-failure=$(@($shadowIssues | Where-Object { $_ -like 'unregistered-failure:*' }).Count)（-EnforcePayloadUnused / -EnforceFailureLevel 翻档）"
if ($new.Count -eq 0) {
    Write-Host '[LogTemplateBinding] 通过：无基线外新增问题'
    exit 0
}

foreach ($i in $new) { Write-Host "[LogTemplateBinding] 新增: $i" }
if ($Check) { exit 1 }
exit 0
