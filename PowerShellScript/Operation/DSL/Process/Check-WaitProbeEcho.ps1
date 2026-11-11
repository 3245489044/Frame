#requires -Version 5.1
<#
.SYNOPSIS
    wait-until 恒真判据门禁（WaitProbeEcho）—— 「期望词命中探针输入回显」从散文变成机器判据。

.DESCRIPTION
    判据载体 = 脚本声明的结构事实（commands[].action/expectedContains/target/value 及具名参数），
    依据 = 探针返回文本必然回显其入参 ⇒ expectedContains 若等于任一入参值，则 0 轮必然命中，
    不是等待而是回显（CLI-06 假绿事故的稳定成因）。

    判据：
      E1 wait-until 必须声明 expectedContains/contains/expectedStatus（空期望恒真）
      E2 expectedContains/expectedStatus 不得等于探针 target，也不得等于任一 value= 段/具名参数值
      E3 负对照(-NegativeControl)：合成 22:47 #30 样本必须判红（判据不许失效）
      W4 脚本使用的期望键必须 ∈ ScriptCommand 属性 ∩ MetaCommandExtensions 映射（可传输性；
         键集从源码提取，禁手写第二份）——防「门禁绿、运行红」

    模式：默认报告；-Check 违规 → 退出码 1。只读，不写任何文件。
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [string]$Path = 'Projects\Information\DrivenConfig\Scripts',
    [switch]$Check,
    [switch]$NegativeControl,
    [switch]$ShowDetail
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..\..')).Path
}

$script:violations = [System.Collections.Generic.List[object]]::new()

$reserved = @(
    'action', 'target', 'value', 'expectedContains', 'contains', 'expectedStatus', 'output',
    'timeout', 'interval', 'failWhen', 'failContains', 'template', 'title',
    'note', 'description', 'critical', 'style'
)

# W4：脚本「可写」的期望键必须 ⊆ 运行期「可传输」键，且声明面/源码搬运集合必须双向一致。
# 声明面唯一 = invocation.specs.json 的 writeKeys/carryKeys/readKeys；源码端仍从
# ScriptCommand 属性 + MetaCommandExtensions 映射提取，二者不一致即判红（防声明漂移）。
$script:expectationAliases = @('expectedContains', 'contains', 'expectedStatus')
$script:manifestCarryKeys = @()
$script:carriedExpectationKeys = @()
$script:carryKeySetSource = '(未解析)'

function Get-DeclaredCarriageKeys {
    param([string]$root)

    $specPath = Join-Path $root 'Frame\CsharpPrj\Modules\Data\Parsing\Parsing\Invocation\Resources\invocation.specs.json'
    if (-not (Test-Path -LiteralPath $specPath)) {
        $script:violations.Add([pscustomobject]@{
            Kind   = 'carriage-spec-missing'
            File   = $specPath
            Detail = 'invocation.specs.json 不存在 ⇒ 期望键声明面缺失（W4 判据失效）'
        })
        return
    }

    try {
        $doc = Get-Content -LiteralPath $specPath -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    catch {
        $script:violations.Add([pscustomobject]@{
            Kind   = 'carriage-spec-invalid'
            File   = $specPath
            Detail = "invocation.specs.json 解析失败: $($_.Exception.Message)"
        })
        return
    }

    $wait = @($doc.specs | Where-Object { [string]::Equals([string]$_.action, 'wait-until', [StringComparison]::OrdinalIgnoreCase) }) | Select-Object -First 1
    if ($null -eq $wait) {
        $script:violations.Add([pscustomobject]@{
            Kind   = 'carriage-spec-missing'
            File   = $specPath
            Detail = 'invocation.specs.json 未声明 wait-until ⇒ 期望键声明面缺失'
        })
        return
    }

    if ($wait.writeKeys) { $script:expectationAliases = @($wait.writeKeys) }
    if ($wait.carryKeys) { $script:manifestCarryKeys = @($wait.carryKeys) }
}

function Get-CarriedExpectationKeys {
    param([string]$root)

    $scriptCommandPath = Join-Path $root 'Projects\FileDriven\FileDriven.Utilities\ScriptRunner\Core\Models\ScriptCommand.cs'
    $metaCommandPath = Join-Path $root 'Projects\FileDriven\FileDriven.Utilities\ScriptRunner\Core\Models\MetaCommandExtensions.cs'
    $script:carryKeySetSource = "$scriptCommandPath ∩ $metaCommandPath"

    if (-not (Test-Path -LiteralPath $scriptCommandPath) -or -not (Test-Path -LiteralPath $metaCommandPath)) {
        return @()
    }

    $declared = [System.Collections.Generic.List[string]]::new()
    $modelText = Get-Content -LiteralPath $scriptCommandPath -Raw -Encoding UTF8
    foreach ($m in [regex]::Matches($modelText, 'JsonPropertyName\("(?<k>[^"]+)"\)')) {
        $declared.Add($m.Groups['k'].Value)
    }

    $mapped = [System.Collections.Generic.List[string]]::new()
    $mapText = Get-Content -LiteralPath $metaCommandPath -Raw -Encoding UTF8
    foreach ($m in [regex]::Matches($mapText, 'parameters\["(?<k>[^"]+)"\]')) {
        $mapped.Add($m.Groups['k'].Value)
    }

    $keys = @()
    foreach ($k in $script:expectationAliases) {
        if (($declared -contains $k) -and ($mapped -contains $k)) { $keys += $k }
    }

    # 声明面 carryKeys 与源码实际搬运集合必须双向相等：任一侧多/少都判红（禁「声明了但没搬」/「搬了但没声明」）。
    if ($script:manifestCarryKeys.Count -gt 0) {
        foreach ($k in $script:manifestCarryKeys) {
            if ($keys -notcontains $k) {
                $script:violations.Add([pscustomobject]@{
                    Kind   = 'declared-but-uncarried'
                    File   = $script:carryKeySetSource
                    Detail = ("声明面 carryKeys 含 '{0}'，但 ScriptCommand/MetaCommandExtensions 未实际搬运 ⇒ 运行期必收不到" -f $k)
                })
            }
        }
        foreach ($k in $keys) {
            if ($script:manifestCarryKeys -notcontains $k) {
                $script:violations.Add([pscustomobject]@{
                    Kind   = 'carried-but-undeclared'
                    File   = $script:carryKeySetSource
                    Detail = ("源码实际搬运 '{0}'，但声明面 carryKeys 未登记 ⇒ 声明面漂移（须先改 invocation.specs.json）" -f $k)
                })
            }
        }
    }

    return $keys
}

function Test-CarryReachability([object]$cmd, [string]$label) {
    foreach ($k in $script:expectationAliases) {
        if ($cmd.PSObject.Properties.Name -notcontains $k) { continue }
        if ($script:carriedExpectationKeys -notcontains $k) {
            $script:violations.Add([pscustomobject]@{
                Kind   = 'unreachable-key'
                File   = $label
                Detail = ("脚本使用 '{0}'，但运行期不可传输（可传输: {1}）⇒ 门禁绿、运行红" -f $k, (($script:carriedExpectationKeys -join '/') -replace '^$', '<空>'))
            })
        }
    }
}

function Get-ProbeArgValues([object]$cmd) {
    $values = [System.Collections.Generic.List[string]]::new()

    if ($cmd.target) { $values.Add([string]$cmd.target) }

    if ($cmd.value) {
        foreach ($seg in ([string]$cmd.value -split '\s+')) {
            if ($seg -match '^[^=]+=(.*)$') {
                $values.Add($Matches[1].Trim('"', "'"))
            }
        }
    }

    foreach ($p in $cmd.PSObject.Properties) {
        if ($reserved -contains $p.Name) { continue }
        if ($null -eq $p.Value) { continue }
        if ($p.Value -is [System.Management.Automation.PSCustomObject]) { continue }
        if ($p.Value -is [System.Array]) { continue }
        $values.Add([string]$p.Value)
    }

    return $values
}

function Test-WaitCommand([object]$cmd, [string]$label) {
    # W4 先判可达性：不可传输的键即使写法正确，运行期也收不到（E1/E2）。
    Test-CarryReachability $cmd $label

    $expected = if ($cmd.expectedContains) { [string]$cmd.expectedContains }
                elseif ($cmd.contains) { [string]$cmd.contains }
                elseif ($cmd.expectedStatus) { [string]$cmd.expectedStatus }
                else { '' }

    if ([string]::IsNullOrWhiteSpace($expected)) {
        $script:violations.Add([pscustomobject]@{
            Kind   = 'missing-expected'
            File   = $label
            Detail = 'wait-until 缺 expectedContains/contains/expectedStatus（空期望恒真）'
        })
        return
    }

    foreach ($v in (Get-ProbeArgValues $cmd)) {
        if ([string]::IsNullOrWhiteSpace($v)) { continue }
        if ([string]::Equals($expected.Trim(), $v.Trim(), [StringComparison]::OrdinalIgnoreCase)) {
            $script:violations.Add([pscustomobject]@{
                Kind   = 'echo-tautology'
                File   = $label
                Detail = ("expectedContains '{0}' == 探针入参/目标 '{1}'（回显 ⇒ 0 轮必中，非判据）" -f $expected, $v)
            })
            return
        }
    }
}

$scanRoot = Join-Path $Root $Path
if (-not (Test-Path -LiteralPath $scanRoot)) {
    Write-Host "[WaitProbeEcho] 扫描面不存在: $scanRoot"
    if ($Check) { exit 1 }
    exit 0
}

# W4 正对照：键集为空 ⇒ 解析面坍缩，必须先判红（否则 W4 恒真放行）。
Get-DeclaredCarriageKeys -root $Root
$script:carriedExpectationKeys = @(Get-CarriedExpectationKeys -root $Root)
if ($script:carriedExpectationKeys.Count -eq 0) {
    $script:violations.Add([pscustomobject]@{
        Kind   = 'carry-key-set-empty'
        File   = $script:carryKeySetSource
        Detail = '可传输期望键集合解析为空（ScriptCommand/MetaCommandExtensions 未命中）⇒ W4 判据失效'
    })
}

$files = Get-ChildItem -LiteralPath $scanRoot -Recurse -File -Filter '*.json'
$waitCount = 0

foreach ($f in $files) {
    try {
        $doc = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    catch {
        continue
    }

    if ($null -eq $doc -or $null -eq $doc.commands) { continue }

    foreach ($cmd in $doc.commands) {
        if ($null -eq $cmd) { continue }
        if (-not [string]::Equals([string]$cmd.action, 'wait-until', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $waitCount++
        Test-WaitCommand $cmd $f.FullName
    }
}

# E3 负对照：合成 22:47 事故样本（expectedContains 等于 taskKey 入参）必须判红。
if ($NegativeControl) {
    $before = $script:violations.Count
    $synthetic = [pscustomobject]@{
        action           = 'wait-until'
        target           = 'AgentUi_TaskPoolGetStatus'
        expectedContains = 'tp_hist_read_child'
        value            = 'taskKey=tp_hist_read_child'
        output           = 'statusLabel'
    }
    Test-WaitCommand $synthetic '<negative-control:22:47#30>'
    if ($script:violations.Count -eq $before) {
        Write-Host '[WaitProbeEcho] 负对照未判红 ⇒ 判据失效（禁假绿）'
        exit 1
    }
    $script:violations.RemoveAt($script:violations.Count - 1)

    # W4 负对照：JSON 路径不可传输的别名（contains）必须判红（防「写法正确但通道不存在」再次假绿）。
    $beforeFoo = $script:violations.Count
    $syntheticFoo = [pscustomobject]@{
        action   = 'wait-until'
        target   = 'AgentUi_TaskPoolGetStatus'
        value    = 'taskKey=tp_hist_read_child'
        contains = 'active=false'
    }
    Test-WaitCommand $syntheticFoo '<negative-control:w4-unreachable>'
    if ($script:violations.Count -eq $beforeFoo) {
        Write-Host '[WaitProbeEcho] W4 负对照未判红 ⇒ 可达性判据失效'
        exit 1
    }
    $script:violations.RemoveAt($script:violations.Count - 1)

    # W4 正对照：可传输键（expectedStatus）不得被判为不可达。
    $beforeStatus = $script:violations.Count
    $syntheticStatus = [pscustomobject]@{
        action         = 'wait-until'
        target         = 'AgentUi_TaskPoolGetStatus'
        value          = 'taskKey=tp_hist_read_child'
        expectedStatus = 'active=false'
    }
    Test-WaitCommand $syntheticStatus '<positive-control:w4-carried>'
    if ($script:violations.Count -ne $beforeStatus) {
        Write-Host '[WaitProbeEcho] W4 正对照被判红 ⇒ 可达性判据把合法键误杀'
        exit 1
    }
}

$count = $script:violations.Count
if ($ShowDetail -or -not $Check) {
    foreach ($v in $script:violations) {
        Write-Host ("[{0}] {1}`n    {2}" -f $v.Kind, $v.File, $v.Detail)
    }
}

Write-Host "[WaitProbeEcho] wait-until=$waitCount 违规=$count"

if ($Check -and $count -gt 0) { exit 1 }
exit 0
