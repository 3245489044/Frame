<#
.SYNOPSIS
    多仓多模式只读检索（替代手写 Get-ChildItem | Select-String）
.DESCRIPTION
    基于 git grep 的多仓检索入口：
    - 默认字面量匹配（-Literal），避免 .\/ 被当正则
    - -Regex 走 ERE（-E）：交替式 A|B 生效；BRE 语义不再静默吞掉 |
    - 支持多 pattern（OR）、多 pathspec、多仓库
    - 分仓分组输出，尾部汇总
    - 无命中时返回空（-FailOnEmpty 时退出码 1）

    检索核心 = Modules\Git\GitHelpers.psm1 的 Find-GitMatch（唯一实现点）。
# @requires Find-GitMatch, Write-Section, Write-Result, Write-Warn
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string[]]$Pattern,
    [string[]]$PathSpec = @('*.cs','*.json','*.jsonc','*.md','*.ps1','*.psm1','*.ushar','*.specs'),
    [string[]]$Repo = @('Frame','Projects'),
    [switch]$Literal,
    [switch]$Regex,
    [switch]$Untracked,
    [switch]$List,
    [int]$MaxFiles = 200,
    [switch]$FailOnEmpty,
    # 正对照：检索面自证（0 命中时必须区分「符号不存在」与「检索面失效/未含未跟踪文件」）。
    [string]$PositiveControl = 'class '
)

# 按需加载模块
. (Join-Path $PSScriptRoot "..\..\Modules\Import-Modules.ps1")

# 默认字面量：免转义（避免 pattern 内含 .\/ 被当正则）
if (-not $Literal -and -not $Regex) { $Literal = $true }

# 定位 Main 根（脚本在 Frame\PowerShellScript\Share\Search\，上溯 4 级到 Main）
$mainRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))

$totalHits = 0

foreach ($r in $Repo) {
    $repoPath = Join-Path $mainRoot $r
    if (-not (Test-Path -LiteralPath $repoPath)) {
        Write-Warn "跳过不存在的仓：$r"
        continue
    }

    $hits = @(Find-GitMatch -RepoRoot $repoPath -Pattern $Pattern -PathSpec $PathSpec `
                            -List:$List -Untracked:$Untracked -IgnoreCase `
                            -FixedStrings:$Literal -ExtendedRegex:(-not $Literal))

    Write-Section "$r（$(@($hits).Count) 命中）"

    if ($hits.Count -gt 0) {
        $hits | Select-Object -First $MaxFiles | ForEach-Object { Write-Result "INFO" $_ }
        if ($hits.Count -gt $MaxFiles) {
            Write-Warn "已截断：仅显示前 $MaxFiles 条（共 $($hits.Count) 条）"
        }
    }

    $totalHits += $hits.Count
}

Write-Result "INFO" "合计命中：$totalHits"

# 正对照（P5 出口完备）：0 命中不得直接读作「不存在」——先自证检索面可用。
if ($totalHits -eq 0) {
    $probeRepo = @($Repo | Where-Object { Test-Path -LiteralPath (Join-Path $mainRoot $_) } | Select-Object -First 1)
    if ($probeRepo.Count -gt 0) {
        $probeRoot = Join-Path $mainRoot $probeRepo[0]
        $alive = @(Find-GitMatch -RepoRoot $probeRoot -Pattern @($PositiveControl) -PathSpec $PathSpec `
                                  -Untracked:$Untracked -IgnoreCase -FixedStrings)
        if ($alive.Count -eq 0) {
            Write-Warn "[search-face-dead] 正对照 '$PositiveControl' 亦 0 命中 ⇒ 检索面失效（结论只能记 undetermined，禁写「符号不存在」）"
        } else {
            $hint = if ($Untracked) { '' } else { '；未跟踪文件未纳入（-Untracked 可纳入）' }
            Write-Warn "[search-face-ok] 正对照 $($alive.Count) 命中 ⇒ 检索面可用；本次 0 命中不得解释为「不存在」$hint"
        }
    }
}

if ($FailOnEmpty -and $totalHits -eq 0) { exit 1 }
exit 0
