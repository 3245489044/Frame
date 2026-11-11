#Requires -Version 5.1
<#
.SYNOPSIS
    按「类型级」测量模块内各根目录之间的依赖边。

.DESCRIPTION
    判据（为什么必须按类型判，而不是按 namespace 判）：

      · 粗测（namespace 级）＝「文件 using 了某个命名空间」就记一条边。
        本仓库大量存在「同一个 namespace 在多个根目录下都有声明者」的情况
        （例：E-3 把 ParameterTypeConverter 从 Data\Parameters 搬到 Support\Usage 之后，
         `WorkFlowMethod.Parameters` 仍被 Data\Parameters 下的其它文件声明，
         于是 namespace 粗测依旧报 Core → Data = 1，而事实上 Core 用到的唯一类型
          `ParameterTypeConverter` 已经由 Support 声明，真实依赖是 0）。

      · 本脚本（类型级）＝「文件 using 了某 namespace 且文件正文确实出现该 namespace
        下某个类型的名字」才记一条边，并且这条边归到**该类型声明所在的根目录**。
        这样「共用 namespace」不会被误报成依赖，也不会逼着人去搬本不该搬的文件。

    ⚠ 门禁/整改验收请使用本脚本的类型级口径；namespace 级只能用于粗筛。

.PARAMETER ModuleRoot
    被测量模块的根目录（默认 WorkFlowMethod）。

.PARAMETER Roots
    参与统计的根目录集合（默认 Core/Graph/Data/Model/Support），按目录第一段匹配。

.PARAMETER ScanRoots
    扫描范围（可多个），默认等于 ModuleRoot。

.PARAMETER Focus
    只输出指定方向的边，如 @('Core -> Graph','Core -> Data','Model -> Core','Support -> Core')。
    不传则输出全部边。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Measure-RootEdgesTypeLevel.ps1 `
        -ModuleRoot D:\Project\Main\Frame\CsharpPrj\Operation\WorkFlowMethod `
        -Focus @('Core -> Graph','Core -> Data','Model -> Core','Support -> Core')

.NOTES
    构建约定（并发压满时的增量验证，避免 MSB4242 / MSB4166 环境级崩溃）：
        dotnet build <单个工程>.csproj --no-restore --no-dependencies -m:1
#>
param(
    [string]$ModuleRoot = 'D:\Project\Main\Frame\CsharpPrj\Operation\WorkFlowMethod',

    [string[]]$Roots = @('Core', 'Graph', 'Data', 'Model', 'Support'),

    [string[]]$ScanRoots,

    [string[]]$Focus
)

$ErrorActionPreference = 'Stop'

if (-not $ScanRoots -or $ScanRoots.Count -eq 0) { $ScanRoots = @($ModuleRoot) }

$moduleFull = (Resolve-Path -LiteralPath $ModuleRoot).Path.TrimEnd('\', '/')

function Get-RootOf([string]$relPath) {
    $first = ($relPath -split '[\\/]')[0]
    if ($Roots -contains $first) { return $first }
    return '(root)'
}

$files = @()
foreach ($scan in $ScanRoots) {
    $scanFull = (Resolve-Path -LiteralPath $scan).Path.TrimEnd('\', '/')
    $files += Get-ChildItem -LiteralPath $scanFull -Recurse -Filter *.cs -File |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|BuildOutput|node_modules|\.git)[\\/]' }
}

$typeInfo = @()   # Name / Ns / Root
$fileInfo = @()

foreach ($f in $files) {
    $full = $f.FullName
    if ($full.StartsWith($moduleFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        $rel = $full.Substring($moduleFull.Length).TrimStart('\', '/')
    } else {
        $rel = $full
    }

    $text = Get-Content -LiteralPath $full -Raw

    $nsMatches = [regex]::Matches($text, '(?m)^\s*namespace\s+([\w\.]+)')
    $ns = if ($nsMatches.Count -gt 0) { $nsMatches[0].Groups[1].Value } else { '(global)' }

    $declMatches = [regex]::Matches($text,
        '(?m)^\s*(?:public|internal|private|protected|static|sealed|abstract|partial|\s)*\b(class|interface|record|struct|enum)\s+([A-Za-z_]\w*)')
    foreach ($d in $declMatches) {
        $typeInfo += [pscustomobject]@{ Name = $d.Groups[2].Value; Ns = $ns; Root = (Get-RootOf $rel) }
    }

    $usings = [regex]::Matches($text, '(?m)^\s*using\s+([\w\.]+)\s*;') |
        ForEach-Object { $_.Groups[1].Value }

    $fileInfo += [pscustomobject]@{
        Rel    = $rel
        Root   = (Get-RootOf $rel)
        Text   = $text
        Usings = @($usings | Select-Object -Unique)
    }
}

# 边：文件根 → 类型声明根（同根不计）
$edges = @{}
foreach ($fi in $fileInfo) {
    foreach ($u in $fi.Usings) {
        foreach ($t in $typeInfo) {
            if ($t.Ns -ne $u) { continue }
            if ($t.Root -eq $fi.Root) { continue }
            if (-not [regex]::IsMatch($fi.Text, "\b$([regex]::Escape($t.Name))\b")) { continue }

            $key = "$($fi.Root) -> $($t.Root)"
            if (-not $edges.ContainsKey($key)) {
                $edges[$key] = New-Object System.Collections.Generic.List[string]
            }
            $entry = "{0}  [类型 {1} · 声明于 {2}]" -f $fi.Rel, $t.Name, $t.Ns
            if (-not $edges[$key].Contains($entry)) { $edges[$key].Add($entry) }
        }
    }
}

$keys = if ($Focus -and $Focus.Count -gt 0) { $Focus } else { $edges.Keys | Sort-Object }

Write-Output "=== 类型级根依赖边（using + 正文出现类型名 + 声明所属根） ==="
foreach ($k in $keys) {
    if ($edges.ContainsKey($k)) {
        Write-Output ("{0} : {1}" -f $k, $edges[$k].Count)
        $edges[$k] | ForEach-Object { Write-Output ("    - " + $_) }
    } else {
        Write-Output ("{0} : 0" -f $k)
    }
}
