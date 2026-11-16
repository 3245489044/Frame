#requires -Version 7.0
<#
.SYNOPSIS
    已废弃：全量编译入口（M5 封存）。

.DESCRIPTION
    本脚本原职责 = `dotnet build MainProj.sln` + TypeScript 全量编译 + 清理。
    该语义已被 build-plan 取代：**全量面不存在**，构建范围必须由 `Build\build.entry.ushar`
    的 `[Config] build.project` 声明，经 `plan-run` 按工程闭包拓扑执行。

    保留本文件只为给旧调用一条**明确失败 + 迁移提示**（禁静默成功、禁隐式全量）：
    退出码 = 2（不可判定/已废弃），不产生任何构建产物。

.NOTES
    依赖方向：无（不再 Import-Modules，不再触达任何构建逻辑）。
#>
param(
    # 以下形参仅为让旧命令行以「迁移提示」失败，而非参数绑定错误；一律忽略。
    [string]$Configuration = 'Debug',
    [switch]$SkipClean,
    [switch]$SkipTypeScript,
    [switch]$Force,
    [switch]$Help
)

$ErrorActionPreference = 'Stop'

Write-Host '[BuildGuard] Invoke-FullRebuild 已废弃：全量编译被禁止。' -ForegroundColor Red
Write-Host '            改用 Invoke-Frame -Action plan-run（作用域 = Build\build.entry.ushar 的 build.project）。' -ForegroundColor Yellow
Write-Host '            标准序列：plan-validate → plan-freeze → plan-run → plan-close。' -ForegroundColor DarkGray
exit 2
