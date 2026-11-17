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

# ---- G1 导出面完备 ----
$required = @(
    'Get-ProvenanceSha256Text', 'Get-ProvenanceFileHash', 'Get-ProvenanceDigest', 'Get-ProvenanceQuickHash',
    'Read-ProvenanceIndex', 'Write-ProvenanceIndex', 'Get-ProvenanceIndexedFileHashes', 'Get-ProvenanceIndexedDigest',
    'Read-ProvenanceRecord', 'Write-ProvenanceRecord', 'Get-ProvenanceScopes',
    'Get-ProvenanceRelativePath', 'New-ProvenanceBuildId', 'Resolve-ProvenanceDeclaredPath',
    'Get-ProvenanceProducerTable', 'Test-ProvenanceConsumerAlignment', 'Test-ProvenanceSourceToProduct',
    'Invoke-ProvenanceSelfTest',
    'Get-GenerationToolchainId', 'Get-GenerationIdentityHash', 'Test-GenerationSame',
    'Read-GenerationRecord', 'Get-GenerationRecordGeneration', 'Test-GenerationReproducible', 'Test-GenerationJudge'
)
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

if ($failures.Count -gt 0) {
    Write-Host ("[FAIL] BuildGeneration 自证：{0} 项违规" -f $failures.Count) -ForegroundColor Red
    foreach ($f in $failures) { Write-Host ("  - {0}" -f $f) -ForegroundColor Yellow }
    if ($Check) { exit 1 }
    exit 0
}

Write-Host ("[PASS] BuildGeneration 自证：导出面 {0} 项 / 四态用例 {1} 项 / 摘要稳定性与敏感性" -f $required.Count, @($selfTest.Cases).Count) -ForegroundColor Green
exit 0
