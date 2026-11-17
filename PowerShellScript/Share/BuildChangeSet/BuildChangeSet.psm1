#requires -Version 5.1
<#
.SYNOPSIS
    改动面采集内核 —— git 工作区/暂存改动（含未跟踪）→ 仓库相对路径集（唯一实现）。

.DESCRIPTION
    判据载体 = `git status --porcelain`（结构事实），禁 mtime / 执行者叙述。
    采集面 = 主仓 + 指定子仓（默认 Frame/Projects/Environment）；子仓存在 `.git` 才枚举。
      · 主仓过滤 gitlink（子仓内部改动由子仓自身覆盖，禁重复/禁冒充文件改动）；
      · 改名取新路径（`old -> new` 取 new）；
      · 含未跟踪（`??`）；
      · 排序去重；分隔符由调用方声明。

    依赖方向（硬约束）：本件只依赖 git 与目录结构；不读任何构建映射表（禁 Frame→Projects 反向依赖）。
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-ChangeSetRepoRoot {
    <#
    .SYNOPSIS
        仓库根上溯（含 .gitmodules + Frame + Projects 的超级仓根）。
    #>
    param([string]$StartDir = '')

    $dir = if ([string]::IsNullOrWhiteSpace($StartDir)) { $PSScriptRoot } else { [IO.Path]::GetFullPath($StartDir) }
    while ($dir) {
        if ((Test-Path -LiteralPath (Join-Path $dir '.gitmodules')) -and
            (Test-Path -LiteralPath (Join-Path $dir 'Frame')) -and
            (Test-Path -LiteralPath (Join-Path $dir 'Projects'))) {
            return $dir.TrimEnd('\', '/')
        }
        $parent = Split-Path -Parent $dir
        if (-not $parent -or $parent -eq $dir) { break }
        $dir = $parent
    }
    throw "改动判据不可得：无法上溯仓库根（start=$StartDir）"
}

function Get-ChangeSetStatusPaths {
    <#
    .SYNOPSIS
        单个仓的改动路径（仓库相对，'\' 分隔）；git 不可用/失败 ⇒ throw。
    #>
    param([Parameter(Mandatory = $true)][string]$RepoPath)

    $git = Get-Command -Name 'git' -ErrorAction SilentlyContinue
    if ($null -eq $git) { throw '改动判据不可得：未找到 git（禁回退全量）' }

    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        # 已跟踪改动（禁 untracked：目录会被折叠成 dir/，无法归属到工程）。
        $lines = @(& $git.Source -c core.quotepath=false -C $RepoPath status --porcelain --untracked-files=no 2>$null)
        $code = $LASTEXITCODE
        # 未跟踪文件（逐个列出；尊重 .gitignore，避免 -uall 的整树开销）。
        $untracked = @()
        if ($code -eq 0) {
            $untracked = @(& $git.Source -c core.quotepath=false -C $RepoPath ls-files --others --exclude-standard 2>$null)
            $code = $LASTEXITCODE
        }
    }
    finally { $ErrorActionPreference = $prev }
    if ($code -ne 0) { throw ("改动判据不可得：git status 失败（repo={0}，exit={1}）" -f $RepoPath, $code) }

    $out = [System.Collections.Generic.List[string]]::new()
    foreach ($line in $lines) {
        if ([string]::IsNullOrWhiteSpace([string]$line) -or ([string]$line).Length -lt 4) { continue }
        $p = ([string]$line).Substring(3).Trim()
        if ($p -match ' -> ') { $p = ($p -split ' -> ')[-1].Trim() }
        $p = $p.Trim('"') -replace '/', '\'
        if ($p) { $out.Add($p) }
    }
    foreach ($line in $untracked) {
        if ([string]::IsNullOrWhiteSpace([string]$line)) { continue }
        $p = ([string]$line).Trim().Trim('"') -replace '/', '\'
        if ($p) { $out.Add($p) }
    }
    return $out.ToArray()
}

function Get-ChangeSetFiles {
    <#
    .SYNOPSIS
        改动文件集（仓库相对路径，含子仓前缀）。
    .PARAMETER RepoRoot
        仓库根（缺省自动上溯）。
    .PARAMETER Submodules
        需要展开的子仓目录名（默认 Frame/Projects/Environment；无 .git 的自动跳过）。
    .PARAMETER Separator
        输出分隔符：'\'（默认）或 '/'。
    .PARAMETER Ignore
        需要排除的仓库相对路径（'\' 分隔，忽略大小写）。
    .OUTPUTS
        string[]（排序去重）。
    #>
    [CmdletBinding()]
    param(
        [string]$RepoRoot = '',
        [string[]]$Submodules = @('Frame', 'Projects', 'Environment'),
        [ValidateSet('\', '/')][string]$Separator = '\',
        [string[]]$Ignore = @()
    )

    $repo = if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
        Resolve-ChangeSetRepoRoot
    }
    else {
        [IO.Path]::GetFullPath($RepoRoot).TrimEnd('\', '/')
    }
    if (-not (Test-Path -LiteralPath $repo)) { throw "改动判据不可得：仓库根不存在（$repo）" }

    $owners = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($s in @($Submodules)) {
        if (-not [string]::IsNullOrWhiteSpace([string]$s)) { [void]$owners.Add((([string]$s).Trim('\', '/')) ) }
    }

    $ignoreSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($i in @($Ignore)) {
        if (-not [string]::IsNullOrWhiteSpace([string]$i)) {
            [void]$ignoreSet.Add((([string]$i).Trim() -replace '/', '\'))
        }
    }

    $changed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

    # 真正的子仓 = 声明名且实际持有 .git（Environment 通常由主仓直接跟踪，不能当子仓过滤）。
    $gitSubs = [System.Collections.Generic.List[string]]::new()
    foreach ($owner in $owners) {
        if (Test-Path -LiteralPath (Join-Path $repo (Join-Path $owner '.git'))) { $gitSubs.Add($owner) }
    }

    # 子仓先行（其内部改动带 owner 前缀；主仓只见 gitlink）。
    foreach ($owner in $gitSubs) {
        $subRoot = Join-Path $repo $owner
        foreach ($p in @(Get-ChangeSetStatusPaths -RepoPath $subRoot)) {
            [void]$changed.Add(($owner + '\' + $p))
        }
    }

    # 主仓：过滤 gitlink / 子仓目录条目（避免与子仓展开重复）；非 git 子目录的改动照常保留。
    foreach ($p in @(Get-ChangeSetStatusPaths -RepoPath $repo)) {
        $isSub = $false
        foreach ($owner in $gitSubs) {
            if ($p -ieq $owner -or $p.StartsWith($owner + '\', [StringComparison]::OrdinalIgnoreCase)) { $isSub = $true; break }
        }
        if ($isSub) { continue }
        [void]$changed.Add($p)
    }

    $list = [System.Collections.Generic.List[string]]::new()
    foreach ($p in @($changed | Sort-Object)) {
        if ($ignoreSet.Contains($p)) { continue }
        $list.Add($(if ($Separator -eq '/') { $p -replace '\\', '/' } else { $p }))
    }
    return $list.ToArray()
}

Export-ModuleMember -Function Get-ChangeSetFiles, Resolve-ChangeSetRepoRoot
