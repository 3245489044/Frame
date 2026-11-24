<#
.SYNOPSIS
    静态判据载体工具（符号级计数）：按「符号 + 形态」计数，变量改名不影响结果。

.DESCRIPTION
    判据载体纪律（axioms:SEP.JudgmentCarrierStructural）：门禁不得依赖局部变量名/字面量拼写。
    本模块把「接收者变量名」从声明类型推导出来，再按方法名计数：
      · Measure-InvocationCount  ：声明类型 T 的接收者上调用 Method 的次数（改名安全）
      · Measure-DefinitionCount  ：方法/属性定义点计数（访问修饰符 + 返回类型 + 名字）
      · Measure-QualifiedCallCount：静态限定调用（Type.Method(…)）计数
    Test-SymbolCounter：合成样本自检（改名不变、无关接收者不计数、定义点可判）。

    纯文本函数（零 I/O）：调用方负责取源码。
#>

function Get-DeclaredReceiverNames {
    param(
        [Parameter(Mandatory = $true)][string]$Text,
        [Parameter(Mandatory = $true)][string]$Type,
        [string[]]$InferredFrom = @()
    )

    $names = New-Object System.Collections.Generic.HashSet[string]

    # 声明形态：`Type name` / `Type? name`（字段/参数/局部/foreach）。
    $pattern = '(?<![\w.])' + [regex]::Escape($Type) + '\??\s+([A-Za-z_][A-Za-z0-9_]*)'
    foreach ($m in [regex]::Matches($Text, $pattern)) { [void]$names.Add($m.Groups[1].Value) }

    # 推断形态：`var name = <Provider>.Current`（提供者单源；调用方给出提供者正则）。
    foreach ($inferred in $InferredFrom) {
        if ([string]::IsNullOrWhiteSpace($inferred)) { continue }
        foreach ($m in [regex]::Matches($Text, $inferred)) {
            if ($m.Groups.Count -gt 1) { [void]$names.Add($m.Groups[1].Value) }
        }
    }

    return @($names)
}

function Measure-InvocationCount {
    param(
        [Parameter(Mandatory = $true)][string]$Text,
        [Parameter(Mandatory = $true)][string]$Type,
        [Parameter(Mandatory = $true)][string]$Method,
        [string[]]$InferredFrom = @()
    )

    $receivers = @(Get-DeclaredReceiverNames -Text $Text -Type $Type -InferredFrom $InferredFrom)
    $count = 0
    foreach ($name in $receivers) {
        $pattern = '(?<![\w.])' + [regex]::Escape($name) + '\s*\.\s*' + [regex]::Escape($Method) + '\s*\('
        $count += ([regex]::Matches($Text, $pattern)).Count
    }

    return [pscustomobject]@{ Receivers = $receivers; Count = $count }
}

function Measure-DefinitionCount {
    param(
        [Parameter(Mandatory = $true)][string]$Text,
        [Parameter(Mandatory = $true)][string]$Name
    )

    $pattern = '(?:public|private|internal|protected)\s+(?:static\s+)?(?:sealed\s+)?(?:async\s+)?[\w<>,\[\]\?\.]+\s+' +
               [regex]::Escape($Name) + '\s*\('
    return ([regex]::Matches($Text, $pattern)).Count
}

function Measure-QualifiedCallCount {
    param(
        [Parameter(Mandatory = $true)][string]$Text,
        [Parameter(Mandatory = $true)][string]$Qualifier,
        [Parameter(Mandatory = $true)][string]$Method
    )

    $pattern = '(?<![\w.])' + [regex]::Escape($Qualifier) + '\s*\.\s*' + [regex]::Escape($Method) + '\s*\('
    return ([regex]::Matches($Text, $pattern)).Count
}

function Test-SymbolCounter {
    $failed = 0

    $renamed = @'
IRoundNodeQuery? roundQuery;
var r1 = roundQuery.Query(container);
'@
    if ((Measure-InvocationCount -Text $renamed -Type 'IRoundNodeQuery' -Method 'Query').Count -ne 1) {
        Write-Host '[FAIL] 改名样本未被计数' -ForegroundColor Red
        $failed++
    }

    $other = @'
IRoundNodeQuery? q;
var a = selection.Query(container);
'@
    if ((Measure-InvocationCount -Text $other -Type 'IRoundNodeQuery' -Method 'Query').Count -ne 0) {
        Write-Host '[FAIL] 无关接收者被误计' -ForegroundColor Red
        $failed++
    }

    $def = 'public static IReadOnlyList<UiTextFieldModel> Project('
    if ((Measure-DefinitionCount -Text $def -Name 'Project') -ne 1) {
        Write-Host '[FAIL] 定义点未被计数' -ForegroundColor Red
        $failed++
    }

    $qualified = 'UiInlineEditProjection.Project(fields, domain, key, target, routes, payload, null);'
    if ((Measure-QualifiedCallCount -Text $qualified -Qualifier 'UiInlineEditProjection' -Method 'Project') -ne 1) {
        Write-Host '[FAIL] 限定调用未被计数' -ForegroundColor Red
        $failed++
    }

    $inferred = @'
var provider = WorkspaceRoundQuery.Current;
var r2 = provider.Query(container);
'@
    $inferredCount = (Measure-InvocationCount -Text $inferred -Type 'IRoundNodeQuery' -Method 'Query' `
        -InferredFrom 'var\s+([A-Za-z_]\w*)\s*=\s*WorkspaceRoundQuery\.Current').Count
    if ($inferredCount -ne 1) {
        Write-Host '[FAIL] 提供者推断样本未被计数' -ForegroundColor Red
        $failed++
    }

    if ($failed -gt 0) { return $false }
    Write-Host '[OK] SymbolCounter SelfTest：5/5 命中' -ForegroundColor Green
    return $true
}

Export-ModuleMember -Function Get-DeclaredReceiverNames, Measure-InvocationCount, Measure-DefinitionCount, Measure-QualifiedCallCount, Test-SymbolCounter
