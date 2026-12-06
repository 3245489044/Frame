#requires -Version 5.1
<#
.SYNOPSIS
    启动装载面推导（唯一实现）—— 由装配闭包声明派生「本次启动实际装载的产物根」与对应的来源判定域。

.DESCRIPTION
    为什么需要本件：构建门的 C2（产物与上游同代）此前按全仓消费方判定，
    而运行期只装载启动组 + 其 upstream 链。判定域大于装载面 ⇒ 范围外的跨代
    永久阻断启动（且计划层按票据闭包收敛，永远无法消除它）。
    本件把「判定域 = 装载面」这条既有口径（与装配闭包 A5 同源）做成可复算推导：
      · 组链 = assembly-closure.json 的 id/buildTarget/upstream（声明面单源，禁手抄）；
      · 根   = 组声明的 root（${Configuration} 替换）；
      · 判定域 = ProvenanceSets.props 中 ProductRoot 落在上述根之下的 Consumer 作用域。
    Ok=$false ⇒ 声明不可得/组未登记；调用方按「不得据此缩域」处理（可见化，回退全域）。

.NOTES
    只读；零产品知识（GroupId 由调用方给出）。
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function ConvertTo-LaunchFaceFullPath {
    param([Parameter(Mandatory = $true)][string]$RepoRoot, [Parameter(Mandatory = $true)][string]$Path)
    $p = $Path.Replace('/', '\')
    if ([IO.Path]::IsPathRooted($p)) { return [IO.Path]::GetFullPath($p).TrimEnd('\') }
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot $p)).TrimEnd('\')
}

function Test-LaunchFaceUnderRoot {
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string[]]$Roots)
    foreach ($root in @($Roots)) {
        if ([string]::IsNullOrWhiteSpace([string]$root)) { continue }
        $r = ([string]$root).TrimEnd('\')
        if ([string]::Equals($Path, $r, [StringComparison]::OrdinalIgnoreCase)) { return $true }
        if ($Path.StartsWith($r + '\', [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

function Get-LaunchLoadFaceScope {
    <#
    .SYNOPSIS
        由装配闭包声明推导启动装载面的来源判定域（Consumer 作用域名集合）。
    .OUTPUTS
        { Ok; Groups[]; Roots[]; ConsumerScopes[]; Reason }
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$GroupId,
        [string]$Configuration = 'Debug'
    )

    $result = [pscustomobject]@{
        Ok = $false; Groups = @(); Roots = @(); ConsumerScopes = @(); Reason = ''
    }

    if ([string]::IsNullOrWhiteSpace($GroupId)) { $result.Reason = 'group-id-missing'; return $result }

    $closurePath = Join-Path $RepoRoot 'Projects\Information\DrivenConfig\Configs\assembly-closure.json'
    $provenancePath = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\ProvenanceSets.props'
    foreach ($p in @($closurePath, $provenancePath)) {
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) {
            $result.Reason = ('declaration-missing:' + [IO.Path]::GetFileName($p))
            return $result
        }
    }

    try { $closure = Get-Content -LiteralPath $closurePath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $result.Reason = ('closure-unreadable:' + $_.Exception.Message); return $result }

    $groups = @($closure.groups)
    if ($groups.Count -eq 0) { $result.Reason = 'closure-empty'; return $result }

    $byId = @{}
    $byTarget = @{}
    foreach ($g in $groups) {
        $id = [string]$g.id
        $target = [string]$g.buildTarget
        if (-not [string]::IsNullOrWhiteSpace($id)) { $byId[$id.ToLowerInvariant()] = $g }
        if (-not [string]::IsNullOrWhiteSpace($target)) { $byTarget[$target.ToLowerInvariant()] = $g }
    }
    $findGroup = {
        param([string]$Name)
        if ([string]::IsNullOrWhiteSpace($Name)) { return $null }
        $key = $Name.ToLowerInvariant()
        if ($byId.ContainsKey($key)) { return $byId[$key] }
        if ($byTarget.ContainsKey($key)) { return $byTarget[$key] }
        return $null
    }

    $start = & $findGroup $GroupId
    if ($null -eq $start) { $result.Reason = ('group-not-found:' + $GroupId); return $result }

    # 组链 = 启动组 + upstream 链（upstream 值可能是 buildTarget 或 id，二者都认；防环）。
    $chain = [System.Collections.Generic.List[object]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $queue = [System.Collections.Generic.Queue[object]]::new()
    $queue.Enqueue($start)
    while ($queue.Count -gt 0 -and $chain.Count -lt 32) {
        $g = $queue.Dequeue()
        if (-not $seen.Add([string]$g.id)) { continue }
        $chain.Add($g)
        # StrictMode：upstream 是可选声明（producer 组通常没有），必须按属性存在性读取。
        $upProp = $g.PSObject.Properties['upstream']
        $up = if ($null -ne $upProp) { [string]$upProp.Value } else { '' }
        if (-not [string]::IsNullOrWhiteSpace($up)) {
            $parent = & $findGroup $up
            if ($null -ne $parent) { $queue.Enqueue($parent) }
        }
    }

    $roots = [System.Collections.Generic.List[string]]::new()
    foreach ($g in $chain) {
        $rel = [string]$g.root
        if ([string]::IsNullOrWhiteSpace($rel)) { continue }
        $roots.Add((ConvertTo-LaunchFaceFullPath -RepoRoot $RepoRoot -Path $rel.Replace('${Configuration}', $Configuration)))
    }
    if ($roots.Count -eq 0) { $result.Reason = 'roots-empty'; return $result }

    try { [xml]$doc = Get-Content -LiteralPath $provenancePath -Raw -Encoding UTF8 }
    catch { $result.Reason = ('provenance-unreadable:' + $_.Exception.Message); return $result }

    $scopes = [System.Collections.Generic.List[string]]::new()
    foreach ($node in @($doc.SelectNodes("/Project/ItemGroup[@Label='ProvenanceScopes']/ProvenanceScope"))) {
        if ([string]$node.GetAttribute('Role') -ne 'Consumer') { continue }
        $child = $node.SelectSingleNode('ProductRoot')
        if ($null -eq $child -or [string]::IsNullOrWhiteSpace([string]$child.InnerText)) { continue }
        $abs = ConvertTo-LaunchFaceFullPath -RepoRoot $RepoRoot -Path ([string]$child.InnerText)
        if (-not (Test-LaunchFaceUnderRoot -Path $abs -Roots @($roots))) { continue }
        $include = [string]$node.GetAttribute('Include')
        if (-not [string]::IsNullOrWhiteSpace($include) -and -not $scopes.Contains($include)) { $scopes.Add($include) }
    }

    $result.Groups = @($chain | ForEach-Object { [string]$_.id })
    $result.Roots = @($roots.ToArray())
    $result.ConsumerScopes = @($scopes.ToArray())
    if ($scopes.Count -eq 0) { $result.Reason = 'no-consumer-scope-under-load-face'; return $result }
    $result.Ok = $true
    $result.Reason = 'derived'
    return $result
}

Export-ModuleMember -Function Get-LaunchLoadFaceScope
