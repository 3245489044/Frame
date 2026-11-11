#requires -Version 5.1
<#
.SYNOPSIS
    符号活性证据卡 / 死代码判定守卫（把「零引用」结论从记忆变成可执行检查）。

.DESCRIPTION
    本脚本存在的理由：2026-11-11 的模块审计里，「零引用」「无实例化」结论被证伪两次，
    原因都不是代码事实，而是扫描方法：
      ① 大小写敏感 grep —— 配置写 `splitContainer`、代码写 `splitcontainer`，小写搜索零命中；
      ② 扫描面只含 .cs —— 配置词表（json/ushar/psd1）才是「这段代码会不会跑」的开关；
      ③ 只 grep `new X(` —— `static readonly X Instance = new()`、DI 注册、反射构造三种形态全漏。

    因此本脚本固定三件事：
      1) 默认大小写不敏感；只有明确逐字符比对时才加 -CaseSensitive；
      2) 扫描面同时包含代码（.cs/.ps1/.psm1/.psd1/.xaml/.csproj）与配置词表（.json/.ushar）；
      3) 证据分七类，实例化三种形态（new / static readonly new / DI / 反射 / typeof）分别记账；
      4) source link 消费单独记账：csproj 里 `<Compile Include="..\x.cs" Link="..." />` 不产生
         ProjectReference，但源码真的被编进另一个工程；只查工程引用会把它误判为死代码（实例：AsyncSyncBridge）。

.PARAMETER Symbols
    要判定活性的类型或成员名（数组）。注意 `powershell -File` 无法把多个 token 绑给同一数组参数，
    命令行调用请改用 -SymbolList。

.PARAMETER SymbolList
    逗号/分号分隔的符号串，等价于 -Symbols 数组。`-File` 调用时用这个。

.PARAMETER ExpectDead
    门禁模式：任何「实例化 / DI / 反射 / 配置 / 生产代码引用」命中都 exit 1。
    不传则为报告模式（打印证据卡，exit 0）。

.PARAMETER Root
    仓根，默认 D:\Project\Main。

.PARAMETER CaseSensitive
    仅用于明确逐字符比对的场景（如令牌名大小写敏感）；默认不敏感。

.PARAMETER MinFiles
    扫描面防假绿下限（默认 500 个 .cs）。低于下限说明扫描根写错，直接 exit 1。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File Assert-SymbolLiveness.ps1 -Symbols SkinDecorator,CssSurfaceProjector

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File Assert-SymbolLiveness.ps1 -Symbols ContractValidator -ExpectDead

.NOTES
    Exit: 0 = 通过/报告完成；1 = 违规或扫描面异常；2 = 参数非法。
#>
[CmdletBinding()]
param(
    [string[]]$Symbols = @(),
    [string]$SymbolList = '',
    [string]$Root = 'D:\Project\Main',
    [switch]$ExpectDead,
    [switch]$CaseSensitive,
    [int]$MinFiles = 500,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

# ── 参数校验（exit 2 = 不可判定，不是违规）────────────────────────────────────
if (-not [string]::IsNullOrWhiteSpace($SymbolList)) {
    $Symbols = @($SymbolList -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}
if (-not $Symbols -or $Symbols.Count -eq 0) {
    Write-Host '[INVALID] 未提供符号。用 -Symbols 数组或 -SymbolList "A,B"。exit 2'
    exit 2
}
foreach ($s in $Symbols) {
    if ([string]::IsNullOrWhiteSpace($s) -or $s.Contains(',')) {
        Write-Host "[INVALID] 符号 '$s' 非法：逗号串会被当成一个符号。请用数组：-Symbols @('A','B')。exit 2"
        exit 2
    }
}
$cleanSymbols = @($Symbols | ForEach-Object { $_.Trim() } | Select-Object -Unique)
if ($cleanSymbols.Count -eq 0) {
    Write-Host '[INVALID] 去空白后无符号。exit 2'
    exit 2
}
if (-not (Test-Path -LiteralPath $Root)) {
    Write-Host "[INVALID] Root 不存在：$Root。exit 2"
    exit 2
}

# ── 扫描面：代码 + 配置词表（纪律②）──────────────────────────────────────────
$scanRoots = @()
foreach ($rel in @('Frame\CsharpPrj', 'Projects', 'Environment\CentralTest')) {
    $p = Join-Path $Root $rel
    if (Test-Path -LiteralPath $p) { $scanRoots += $p }
}
if ($scanRoots.Count -eq 0) {
    Write-Host "[INVALID] 三个扫描根都不存在（Root=$Root）。exit 2"
    exit 2
}

$codeExt = @('.cs', '.ps1', '.psm1', '.psd1', '.xaml', '.csproj')
$cfgExt = @('.json', '.ushar')
$skipRe = '\\(bin|obj|\.git|TestResults|node_modules|Docs|generated|BuildOutput|\.vs|artifacts)\\'
# 生成物/缓存不是消费者：generated\ 下的 ContractIndex.json、BuildOutput 下的 .filehash-src.json
# 会把已删除类型反标成「配置命中」，必须排除。
$files = New-Object System.Collections.Generic.List[object]
foreach ($r in $scanRoots) {
    $items = Get-ChildItem -LiteralPath $r -Recurse -File -ErrorAction SilentlyContinue
    foreach ($f in $items) {
        $ext = $f.Extension.ToLowerInvariant()
        if (($codeExt -notcontains $ext) -and ($cfgExt -notcontains $ext)) { continue }
        if ($f.FullName -match $skipRe) { continue }
        $kind = 'config'
        if ($codeExt -contains $ext) { $kind = 'code' }
        $files.Add([pscustomobject]@{ Path = $f.FullName; Ext = $ext; Kind = $kind })
    }
}

$csCount = @($files | Where-Object { $_.Ext -eq '.cs' }).Count
if ($csCount -lt $MinFiles) {
    Write-Host "[FAIL] 假绿防护：扫描到 .cs 仅 $csCount 个，低于下限 $MinFiles（扫描根可能写错）。exit 1"
    exit 1
}

# ── 单趟扫描：所有符号合成一条正则（纪律①：默认不敏感）────────────────────────
$pattern = ($cleanSymbols | ForEach-Object { [regex]::Escape($_) }) -join '|'
$opts = [System.Text.RegularExpressions.RegexOptions]::None
if (-not $CaseSensitive) { $opts = [System.Text.RegularExpressions.RegexOptions]::IgnoreCase }
$rxAll = New-Object System.Text.RegularExpressions.Regex $pattern, $opts
$rxSym = @{}
$rxWord = @{}
foreach ($s in $cleanSymbols) {
    $esc = [regex]::Escape($s)
    $rxSym[$s] = New-Object System.Text.RegularExpressions.Regex $esc, $opts
    # 标识符边界：`ContractValidator` 不能把 `InvocationContractValidator` / `FieldContractValidator` 算成命中。
    $rxWord[$s] = New-Object System.Text.RegularExpressions.Regex ('(?<![A-Za-z0-9_])' + $esc + '(?![A-Za-z0-9_])'), $opts
}

$evidence = @{}
foreach ($s in $cleanSymbols) {
    $evidence[$s] = [pscustomobject]@{
        Symbol       = $s
        New          = New-Object System.Collections.Generic.List[string]
        StaticNew    = New-Object System.Collections.Generic.List[string]
        Di           = New-Object System.Collections.Generic.List[string]
        Reflect      = New-Object System.Collections.Generic.List[string]
        Config       = New-Object System.Collections.Generic.List[string]
        SourceLink   = New-Object System.Collections.Generic.List[string]
        ProdOther    = New-Object System.Collections.Generic.List[string]
        TestOther    = New-Object System.Collections.Generic.List[string]
        Comment      = New-Object System.Collections.Generic.List[string]
    }
}

function Add-Hit($obj, $field, $loc) {
    $list = $obj.$field
    if ($list.Count -lt 8 -and -not $list.Contains($loc)) { $list.Add($loc) }
}

$null = $files | ForEach-Object {
    $f = $_
    try { $lines = [System.IO.File]::ReadAllLines($f.Path) } catch { return }
    $isTest = $f.Path -match '\\CentralTest\\'
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]
        if (-not $rxAll.IsMatch($line)) { continue }
        $loc = '{0}:{1}' -f $f.Path, ($i + 1)
        $trim = $line.Trim()
        $isComment = $false
        switch ($f.Ext) {
            '.cs' { if ($trim.StartsWith('//') -or $trim.StartsWith('*') -or $trim.StartsWith('/*')) { $isComment = $true } }
            '.ps1' { if ($trim.StartsWith('#')) { $isComment = $true } }
            '.psm1' { if ($trim.StartsWith('#')) { $isComment = $true } }
            default { }
        }
        if ($f.Ext -eq '.csproj' -or $f.Ext -eq '.xaml') {
            $c = $line.IndexOf('<!--')
            if ($c -ge 0) { $isComment = $true }
        }
        foreach ($s in $cleanSymbols) {
            if (-not $rxSym[$s].IsMatch($line)) { continue }
            if (-not $rxWord[$s].IsMatch($line)) { continue }
            $e = [regex]::Escape($s)
            $ev = $evidence[$s]
            if ($line -match ('(?<![A-Za-z0-9_])new\s+' + $e + '\b')) { Add-Hit $ev 'New' $loc; continue }
            if (($line -match ('\bstatic\b[^;=]*' + $e + '[^;=]*=\s*new\b')) -or
                ($line -match ($e + '\s+Instance\s*=\s*new\b'))) { Add-Hit $ev 'StaticNew' $loc; continue }
            if (($line -match ('(Register|Resolve|GetService|GetRequiredService)\s*<\s*' + $e + '\b')) -or
                ($line -match ('(AddSingleton|AddTransient|AddScoped|RegisterService)\s*<[^>]*' + $e + '\b')) -or
                ($line -match ('\.Register<[^>]*' + $e + '\b'))) { Add-Hit $ev 'Di' $loc; continue }
            if (($line -match 'Activator\.CreateInstance') -or
                ($line -match 'Type\.GetType\(') -or
                ($line -match 'Assembly\.Load') -or
                ($line -match 'typeof\s*\(\s*' + $e + '\s*\)')) { Add-Hit $ev 'Reflect' $loc; continue }
            # source link：Include= 指向仓内 .cs 且带 Link=，源码被编进另一个工程（无 ProjectReference）
            if ($f.Ext -eq '.csproj' -and $line -match 'Include\s*=' -and $line -match 'Link\s*=') { Add-Hit $ev 'SourceLink' $loc; continue }
            if ($f.Kind -eq 'config') { Add-Hit $ev 'Config' $loc; continue }
            if ($isComment) { Add-Hit $ev 'Comment' $loc; continue }
            if ($isTest) { Add-Hit $ev 'TestOther' $loc } else { Add-Hit $ev 'ProdOther' $loc }
        }
    }
}

# ── 输出与判定 ────────────────────────────────────────────────────────────────
$fail = $false
$rows = @()
foreach ($s in $cleanSymbols) {
    $ev = $evidence[$s]
    $instantiation = @()
    if ($ev.New.Count -gt 0) { $instantiation += 'new' }
    if ($ev.StaticNew.Count -gt 0) { $instantiation += 'static-new' }
    if ($ev.Di.Count -gt 0) { $instantiation += 'di' }
    if ($ev.Reflect.Count -gt 0) { $instantiation += 'reflect' }

    $verdict = 'DEAD-CANDIDATE'
    if ($instantiation.Count -gt 0) { $verdict = 'LIVE' }
    elseif ($ev.SourceLink.Count -gt 0) { $verdict = 'LIVE-SOURCELINK' }
    elseif ($ev.Config.Count -gt 0) { $verdict = 'LIVE-CONFIG' }
    elseif ($ev.ProdOther.Count -gt 0) { $verdict = 'REFERENCED' }
    elseif ($ev.TestOther.Count -gt 0) { $verdict = 'TEST-ONLY' }

    $rows += [pscustomobject]@{
        Symbol = $s; Verdict = $verdict
        Instantiation = ($instantiation -join '+')
        Config = $ev.Config.Count; SourceLink = $ev.SourceLink.Count; ProdRefs = $ev.ProdOther.Count; TestRefs = $ev.TestOther.Count
        Samples = @($ev.New + $ev.StaticNew + $ev.Di + $ev.Reflect + $ev.SourceLink + $ev.Config + $ev.ProdOther + $ev.TestOther + $ev.Comment | Select-Object -First 4)
    }

    if ($ExpectDead) {
        if ($instantiation.Count -gt 0 -or $ev.SourceLink.Count -gt 0 -or $ev.Config.Count -gt 0 -or $ev.ProdOther.Count -gt 0) { $fail = $true }
    }
}

if ($Json) {
    $rows | ConvertTo-Json -Depth 4
} else {
    Write-Host ("符号活性证据卡：扫描 {0} 个文件（.cs {1}），大小写{2}敏感" -f $files.Count, $csCount, $(if ($CaseSensitive) { '' } else { '不' }))
    Write-Host ''
    foreach ($r in $rows) {
        Write-Host ("[{0}] {1}  实例化={2} SourceLink={3} 配置={4} 生产引用={5} 测试引用={6}" -f `
            $r.Verdict, $r.Symbol, ($(if ($r.Instantiation) { $r.Instantiation } else { '-' })), $r.SourceLink, $r.Config, $r.ProdRefs, $r.TestRefs)
        foreach ($smp in $r.Samples) { Write-Host ("    · " + $smp) }
    }
    Write-Host ''
    Write-Host '纪律提醒：TEST-ONLY 不等于可删 —— 必须用 Assert-CrossModuleTypeReferences.ps1 复核跨模块消费者。'
}

if ($ExpectDead -and $fail) {
    Write-Host '[FAIL] -ExpectDead：存在实例化/DI/反射/source-link/配置/生产引用证据，不能判死。exit 1'
    exit 1
}
Write-Host '[OK] EXIT=0'
exit 0
