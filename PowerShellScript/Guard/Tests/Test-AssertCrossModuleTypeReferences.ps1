#Requires -Version 5.1
<#
.SYNOPSIS
    Assert-CrossModuleTypeReferences.ps1 的反例自测：一条命令跑完。

.DESCRIPTION
    门禁没有反例证明就不算门禁。本脚本用 `Tests\CrossModuleFixtures` 里的固定件验证：

      1. REFUSE(exit 1)      —— Consumer 真的引用了 Owner 的类型
      2. 子串排除            —— AxiomAction 只在 AxiomActionResult 里出现，应 exit 0 且列出「已排除(疑似子串)」
      3. 配置命中(exit 2)    —— 符号只出现在 app.json，必须判「不可判定」
      4. 参数非法(exit 2)    —— -Symbols 传单串逗号清单，必须拒绝执行
      5. 干净(exit 0)        —— 不存在的符号
      6. 文件不可读(exit 2)  —— 独占锁住一个 fixture 文件

.EXAMPLE
    .\Test-AssertCrossModuleTypeReferences.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$guard    = Join-Path (Split-Path -Parent $PSScriptRoot) 'Assert-CrossModuleTypeReferences.ps1'
$fixtures = Join-Path $PSScriptRoot 'CrossModuleFixtures'
$owner    = Join-Path $fixtures 'Owner'

if (-not (Test-Path -LiteralPath $guard))    { throw "找不到被测脚本：$guard" }
if (-not (Test-Path -LiteralPath $fixtures)) { throw "找不到 fixture 目录：$fixtures" }

$script:pass = 0
$script:fail = 0

function Invoke-Guard([string]$symbolsArg, [string]$scanRoot) {
    # 必须用 -File 调用：`powershell -Command "& 'script' …"` 会把子进程 exit 2 变成 1，
    # 导致「不可判定」被误读成「REFUSE」。-File 能正确传递退出码（已实测 0/1/2）。
    $output = & powershell -NoProfile -ExecutionPolicy Bypass -File $guard `
        -OwnerPath $owner -Symbols $symbolsArg -ScanRoots $scanRoot 2>&1 | Out-String
    return [pscustomobject]@{ Output = $output; Code = $LASTEXITCODE }
}

function Assert-Case([string]$name, [int]$expected, [pscustomobject]$result, [string]$mustContain = '') {
    $ok = ($result.Code -eq $expected)
    if ($ok -and $mustContain -and ($result.Output -notmatch [regex]::Escape($mustContain))) { $ok = $false }
    if ($ok) {
        $script:pass++
        Write-Host ("[PASS] {0}（exit {1}）" -f $name, $result.Code) -ForegroundColor Green
    }
    else {
        $script:fail++
        Write-Host ("[FAIL] {0}：期望 exit {1}，实际 {2}" -f $name, $expected, $result.Code) -ForegroundColor Red
        Write-Host $result.Output
    }
}

# 1. REFUSE：跨模块代码引用
Assert-Case 'REFUSE：跨模块引用' 1 (Invoke-Guard 'LoopStateProbe' $fixtures) 'REFUSE'

# 2. 子串排除：AxiomAction 只出现在 AxiomActionResult 内
Assert-Case '子串排除：不误报' 0 (Invoke-Guard 'AxiomAction' $fixtures) '已排除(疑似子串)'

# 3. 配置命中：只出现在 app.json
Assert-Case '不可判定：配置命中' 2 (Invoke-Guard 'ConfigMarkerType' $fixtures) '不可判定'

# 4. 参数非法：单串逗号清单
Assert-Case '参数非法：单串逗号清单' 2 (Invoke-Guard 'LoopStateProbe,ConfigMarkerType' $fixtures) 'INVALID'

# 5. 干净
Assert-Case '干净：无任何命中' 0 (Invoke-Guard 'NoSuchSymbolAnywhere' $fixtures)

# 6. 文件不可读：独占锁
$lockDir  = Join-Path ([System.IO.Path]::GetTempPath()) ("xfref-lock-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $lockDir | Out-Null
$lockFile = Join-Path $lockDir 'Locked.cs'
[System.IO.File]::WriteAllText($lockFile, "namespace Fixture.Locked { public class X { } }")
$handle = [System.IO.File]::Open($lockFile, 'Open', 'Read', 'None')
try {
    Assert-Case '不可判定：文件不可读' 2 (Invoke-Guard 'X' $lockDir) '不可读'
}
finally {
    $handle.Dispose()
    Remove-Item -LiteralPath $lockDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host ("结果：PASS={0} FAIL={1}" -f $script:pass, $script:fail) -ForegroundColor Cyan
if ($script:fail -gt 0) { exit 1 }
exit 0
