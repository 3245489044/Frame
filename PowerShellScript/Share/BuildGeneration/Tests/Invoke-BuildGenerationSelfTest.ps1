#requires -Version 5.1
<#
.SYNOPSIS
    BuildGeneration 框架自证（唯一自测入口）。

.DESCRIPTION
    判据（结构事实；全部可复算）：
      G1 导出面完备：25 个公开函数全部可用（契约见 BuildGeneration.psd1）。
      G2 内核四态 + 世代身份 + N2b 负对照自测。
      G3 摘要稳定性：同内容两次同值；只改 mtime 不换代（禁时间戳参与）。
      G4 摘要敏感性：内容变 ⇒ 摘要变（负对照，防判据恒真）。

    模式：默认报告；-Check 违规 → 退出码 1。只读仓库（临时 fixture 落在系统 temp 并删除）。
#>
[CmdletBinding()]
param([switch]$Check)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$manifest = Join-Path $root 'BuildGeneration.psd1'
$failures = [System.Collections.Generic.List[string]]::new()

if (-not (Test-Path -LiteralPath $manifest)) {
    Write-Host ("[FAIL] 框架清单缺失：{0}" -f $manifest) -ForegroundColor Red
    exit 1
}
Import-Module $manifest -Force

# ---- G1 导出面完备（期望集合 = psd1 声明面单源，禁第二份函数名清单）----
$required = @((Import-PowerShellDataFile -LiteralPath $manifest).FunctionsToExport)
$exported = @(Get-Command -Module 'BuildGeneration' -CommandType Function -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
foreach ($name in $required) {
    if ($exported -notcontains $name) { $failures.Add(('G1 导出缺失：{0}' -f $name)) }
}

# ---- G2 内核四态自测 ----
$selfTest = Invoke-ProvenanceSelfTest
foreach ($case in @($selfTest.Cases)) {
    if (-not $case.Ok) { $failures.Add(('G2 自测失败：{0}（{1}）' -f $case.Id, $case.Note)) }
}

# ---- G3/G4 摘要稳定性与敏感性（临时 fixture） ----
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('bg-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null
    $a = Join-Path $tmp 'a.txt'
    $b = Join-Path $tmp 'b.txt'
    [IO.File]::WriteAllText($a, 'alpha')
    [IO.File]::WriteAllText($b, 'beta')

    $d1 = Get-ProvenanceDigest -BasePath $tmp -Path @($a, $b)
    $d2 = Get-ProvenanceDigest -BasePath $tmp -Path @($a, $b)
    if ([string]::IsNullOrWhiteSpace($d1)) { $failures.Add('G3 摘要为空（判据不可得）') }
    if ($d1 -ne $d2) { $failures.Add('G3 同内容两次摘要不同（不稳定）') }

    [IO.File]::SetLastWriteTimeUtc($a, [datetime]::UtcNow.AddHours(1))
    $d3 = Get-ProvenanceDigest -BasePath $tmp -Path @($a, $b)
    if ($d3 -ne $d1) { $failures.Add('G3 只改 mtime 却换代（时间戳参与摘要）') }

    [IO.File]::WriteAllText($b, 'beta-changed')
    $d4 = Get-ProvenanceDigest -BasePath $tmp -Path @($a, $b)
    if ($d4 -eq $d1) { $failures.Add('G4 内容变而摘要不变（判据恒真）') }
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

# ---- G5 作用域裁决：Gap 来源分组（E-13；同输入下并集计数不变、来源可分）----
$scopeModule = Join-Path $root 'Plan\PlanExecutor.psm1'
if (-not (Test-Path -LiteralPath $scopeModule)) {
    $failures.Add('G5 作用域内核缺失：Plan\PlanExecutor.psm1')
}
else {
    Import-Module $scopeModule -Force -DisableNameChecking
    $repoProbe = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..\..'))
    $closureProbe = @('a\a.csproj', 'b\b.csproj')
    $ticketProbe = @((Join-Path $repoProbe 'a\a.csproj'), (Join-Path $repoProbe 't\t.csproj'))
    $affectedProbe = @((Join-Path $repoProbe 'b\b.csproj'), (Join-Path $repoProbe 'x\x.csproj'))
    $scopeProbe = Resolve-BuildRunScope -RepoRoot $repoProbe -Closure $closureProbe -TicketProjects $ticketProbe -AffectedProjects $affectedProbe
    if (@($scopeProbe.Gap).Count -ne 2) { $failures.Add(("G5 Gap 并集计数异常：{0}" -f @($scopeProbe.Gap).Count)) }
    if (@($scopeProbe.GapTicket).Count -ne 1 -or @($scopeProbe.GapAffected).Count -ne 1) {
        $failures.Add(("G5 Gap 来源分组异常：ticket={0} affected={1}" -f @($scopeProbe.GapTicket).Count, @($scopeProbe.GapAffected).Count))
    }
    # 严格口径：票据只界定域（a 在闭包内 ⇒ 无 Gap），构建面只取 affected ∩ closure（= b）。
    if (@($scopeProbe.Compile).Count -ne 1) { $failures.Add(("G5 收敛面异常：compile={0}（期望 1；票据不得进入构建面）" -f @($scopeProbe.Compile).Count)) }
    $scopeNoCriterion = Resolve-BuildRunScope -RepoRoot $repoProbe -Closure $closureProbe -TicketProjects @() -AffectedProjects $null
    if (-not $scopeNoCriterion.Undecidable) { $failures.Add('G5 无改动判据未判不可判（禁以全闭包冒充结论）') }
    if (@($scopeNoCriterion.Compile).Count -ne 0) {
        $failures.Add(("G5 无判据时构建面非空：compile={0}" -f @($scopeNoCriterion.Compile).Count))
    }
}

# ---- G6 内核导入单入口（D-04）：同一路径连续两次 ⇒ 复用同一实例（禁重载） ----
$bootstrap = Join-Path $root 'Bootstrap.ps1'
if (-not (Test-Path -LiteralPath $bootstrap)) {
    $failures.Add('G6 导入单入口缺失：Bootstrap.ps1')
}
else {
    . $bootstrap
    $facade = Join-Path $root 'BuildGeneration.psm1'
    $firstLoad = Initialize-BuildGeneration -Path $facade
    $secondLoad = Initialize-BuildGeneration -Path $facade
    if ($null -eq $firstLoad -or $null -eq $secondLoad) {
        $failures.Add('G6 Initialize-BuildGeneration 返回空（判据不可判）')
    }
    elseif (-not [object]::ReferenceEquals($firstLoad, $secondLoad)) {
        $failures.Add('G6 同路径二次调用返回不同实例（发生重载，D-08 复发）')
    }
    $instances = @(Get-Module -Name 'BuildGeneration').Count
    if ($instances -ne 1) { $failures.Add(("G6 模块实例数≠1：{0}" -f $instances)) }
}

# ---- G7 影响代数：消费行策略（visible=仅可见化 / affect=并入；域恒为闭包）----
$impactModule = Join-Path $root 'Plan\BuildImpact.psm1'
if (-not (Test-Path -LiteralPath $impactModule)) {
    $failures.Add('G7 影响代数缺失：Plan\BuildImpact.psm1')
}
else {
    Import-Module $impactModule -Force -DisableNameChecking
    $repoProbe = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..\..'))
    $closureProbe = @((Join-Path $repoProbe 'p\p.csproj'))
    $rowsProbe = @([pscustomobject]@{ Name = 'X'; Scope = 's'; State = 'Stale' })
    $mapIn = @{ 'X' = (Join-Path $repoProbe 'p\p.csproj') }
    $mapOut = @{ 'X' = (Join-Path $repoProbe 'q\q.csproj') }
    $visible = Resolve-BuildImpact -RepoRoot $repoProbe -Closure $closureProbe -AffectedProjects @() -ConsumerRows $rowsProbe -AssemblyToProject $mapIn -ConsumerGapMode 'visible'
    $affect = Resolve-BuildImpact -RepoRoot $repoProbe -Closure $closureProbe -AffectedProjects @() -ConsumerRows $rowsProbe -AssemblyToProject $mapIn -ConsumerGapMode 'affect'
    $affectOut = Resolve-BuildImpact -RepoRoot $repoProbe -Closure $closureProbe -AffectedProjects @() -ConsumerRows $rowsProbe -AssemblyToProject $mapOut -ConsumerGapMode 'affect'
    if (@($visible.Compile).Count -ne 0) { $failures.Add(("G7 visible 模式扩大了构建面：{0}" -f @($visible.Compile).Count)) }
    if (@($affect.Compile).Count -ne 1) { $failures.Add(("G7 affect 模式未并入归属工程：{0}" -f @($affect.Compile).Count)) }
    if (@($affectOut.Compile).Count -ne 0) { $failures.Add(("G7 affect 越过闭包：{0}（域恒为闭包）" -f @($affectOut.Compile).Count)) }
}

if ($failures.Count -gt 0) {
    Write-Host ("[FAIL] BuildGeneration 自证：{0} 项违规" -f $failures.Count) -ForegroundColor Red
    foreach ($f in $failures) { Write-Host ("  - {0}" -f $f) -ForegroundColor Yellow }
    if ($Check) { exit 1 }
    exit 0
}

Write-Host ("[PASS] BuildGeneration 自证：导出面 {0} 项 / 四态用例 {1} 项 / 摘要稳定性与敏感性" -f $required.Count, @($selfTest.Cases).Count) -ForegroundColor Green
exit 0
