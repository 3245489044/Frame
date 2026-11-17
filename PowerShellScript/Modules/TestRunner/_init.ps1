<#
.SYNOPSIS
    TestRunner Framework 一键初始化
.DESCRIPTION
    加载 TestRunner Framework 及其子模块（dotnet test 执行面 + 测试身份/账本/catalog，通用）。

    使用方式：
        . .\TestRunner\_init.ps1

    导出面（判据：`.psm1` 的 Export-ModuleMember 清单 = 本清单）：
        TestIdentity.psm1     : Get-TestContentFingerprint / Get-TestInputFp / Get-TestEnvironmentIdentity /
                                Get-TestUnitId / New-TestRunIndex / Test-InputIdentityMatch /
                                Read-TestDependencyIndex / Get-FreshnessVerdict / Write-TestJsonAtomic
        TestCatalog.psm1      : New-TestCatalog / Get-TestCatalogProject / Compare-TestCatalog /
                                Test-TestCatalogSchema / Read-TestCatalog / Write-TestCatalog
        TestResultLedger.psm1 : New-TestResultLedger / Read-TestResultLedger / Write-TestResultLedger /
                                Update-TestResultLedger / Test-LedgerEntryReusable / Add-TestLedgerReuse /
                                Update-TestResultLedgerReuse / Remove-TestLedgerOrphans / Test-TestResultLedgerSchema
        DotnetTestRunner.psm1 : New-DotnetTestArgs / Get-TestResultCounts / Get-FailedTestNames /
                                Get-TestTrxOutcome / Write-TestUnitPlan / Write-TestUnitResult / Write-TestRunSummary
        DotnetTest.psm1       : Find-RunSettings / Invoke-TestUnit
        KnownFailures.psm1    : Compare-KnownFailures

    依赖方向：CentralTest → Frame（单向）；本模块零 CentralTest 引用。
    命名纪律：主件不用 `TestRunner.psm1` —— CentralTest 侧同名模块在 M2 切换期共存，同名会互相遮蔽导出面。
.NOTES
    版本: 1.1.0
    来源: Environment\CentralTest\TestRunner\TestRunner.psm1（N1/M1 抽取，函数体原样）；
          测试身份/账本/catalog 三件（测试关联与增量复用重构 A1，见 Docs\analysis\2026\11\11.16）。
#>

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

$runnerModules = @(
    'TestIdentity.psm1',      # 身份：内容指纹 / 分项 / 运行索引 / 依赖索引 / 新鲜度（账本与 catalog 依赖其落盘原语）
    'TestCatalog.psm1',       # catalog：唯一枚举面的单源形状（依赖 TestIdentity）
    'TestResultLedger.psm1',  # 账本：复用判据的唯一实现（依赖 TestIdentity）
    'DotnetTestRunner.psm1',  # 参数构造 / 计数解析 / 失败名 / TRX 解析 / 计划与结果渲染 / 汇总
    'DotnetTest.psm1',        # runsettings 发现 + 单单元执行（依赖上一件）
    'KnownFailures.psm1'      # 已知红名单棘轮比对
)

foreach ($module in $runnerModules) {
    $modulePath = Join-Path $scriptDir $module
    if (-not (Test-Path -LiteralPath $modulePath)) {
        throw "[TestRunner] 子模块缺失：$modulePath"
    }
    # `-Global` 必要：本件作为**装配点**可能被模块加载（CentralTest `TestRunner.psm1`），届时非全局导入会
    # 落成嵌套模块 —— 算子只在该模块作用域可见，调用方脚本（Run-*.ps1）与并行 runspace 都拿不到（实测）。
    Import-Module -Name $modulePath -Force -Global -DisableNameChecking
}
