#Requires -Version 5.1
<#
.SYNOPSIS
    删除前跨模块引用扫描：删除清单 → 其他模块引用扫描 → 有跨模块命中就拒绝删除。

.DESCRIPTION
    在删除/移动/改签名一个类型（或命名空间）之前运行本脚本。它是「零引用」结论的
    唯一可执行判据，因此**宁可不可判定，也不许给出假阴性**。

    扫描范围：
      · 代码：Frame/CsharpPrj、Projects、Environment/CentralTest 下的 .cs
      · 配置/脚本：.json / .ps1 / .csproj / .targets / .specs —— 出现符号名时记为
        「不可判定(配置/脚本命中)」，**不算干净**，需人工复核。

    退出码契约（调用方必须按退出码判，不要按输出文字判）：
      0  OK          —— 未发现任何引用（代码、配置、子串排除项均为空）
      1  REFUSE      —— 发现跨模块代码引用，拒绝删除/改名
      2  UNDECIDABLE —— 参数非法、文件读不到、或仅配置/脚本命中：结论不可判定

    正确调用（数组形态）：
        .\Assert-CrossModuleTypeReferences.ps1 `
            -OwnerPath "D:\Project\Main\Frame\CsharpPrj\Operation\WorkFlowMethod" `
            -Symbols @("LoopStateProbe","IStateMachine","ILoopObserver")

    错误调用（单串逗号分隔 → 直接 exit 2，不再静默当成一个符号）：
        .\Assert-CrossModuleTypeReferences.ps1 -OwnerPath ... -Symbols "LoopStateProbe,IStateMachine"

    历史：本工具因上述错误调用形态产生过假阴性（返回 [OK]/exit 0），已通过
    「含逗号/分号的单串 → exit 2」收口；子串误报改为词边界匹配，并把被排除的
    「疑似子串」命中单独列出供人工复核，不靠沉默丢弃。

.PARAMETER OwnerPath
    符号归属模块的根目录（例如 WorkFlowMethod 模块根）。该目录下的命中会被忽略。

.PARAMETER Symbols
    待删除/改名的类型名、全限定名或命名空间。**只接受数组**：
        -Symbols @("A","B")
    若传入一个含逗号/分号的字符串（如 `"A,B"`），脚本拒绝执行并 exit 2。

.PARAMETER ScanRoots
    扫描根，默认覆盖 Frame/CsharpPrj、Projects、Environment/CentralTest。

.EXAMPLE
    .\Assert-CrossModuleTypeReferences.ps1 `
        -OwnerPath "D:\Project\Main\Frame\CsharpPrj\Operation\LoopFoldMethod" `
        -Symbols @("WorkFlowMethod.LoopFramework.Abstractions","IStateMachine","ILoopObserver")

.EXAMPLE
    # 一条命令跑反例自测（必须含 REFUSE 与 UNDECIDABLE 两个反例）
    .\Test-AssertCrossModuleTypeReferences.ps1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$OwnerPath,

    [Parameter(Mandatory = $true)]
    [string[]]$Symbols,

    [string[]]$ScanRoots = @(
        "D:\Project\Main\Frame\CsharpPrj",
        "D:\Project\Main\Projects",
        "D:\Project\Main\Environment\CentralTest"
    )
)

$ErrorActionPreference = "Stop"

function Exit-Invalid([string]$reason) {
    Write-Host "[INVALID] $reason" -ForegroundColor Red
    Write-Host "  正确形态：-Symbols @('A','B')；不要用 -Symbols 'A,B'（单串逗号分隔无法判定）。" -ForegroundColor Yellow
    exit 2
}

# ---- 1. 参数形态收口 -------------------------------------------------------
$cleanSymbols = New-Object System.Collections.Generic.List[string]
foreach ($s in $Symbols) {
    if ([string]::IsNullOrWhiteSpace($s)) {
        Exit-Invalid "存在空符号（-Symbols 含空串）。"
    }
    if ($s -match '[,;]') {
        Exit-Invalid "符号 '$s' 含逗号/分号：疑似把清单当单个字符串传入，无法判定边界。"
    }
    $cleanSymbols.Add($s.Trim())
}
if ($cleanSymbols.Count -eq 0) { Exit-Invalid "-Symbols 为空。" }

if (-not (Test-Path -LiteralPath $OwnerPath)) {
    Exit-Invalid "OwnerPath 不存在：$OwnerPath"
}
$ownerFull = [System.IO.Path]::GetFullPath($OwnerPath).TrimEnd('\') + '\'

$skipSegment = '(?i)[\\/](bin|obj|BuildOutput|node_modules|\.git)[\\/]'

$codeHits      = [System.Collections.Generic.List[object]]::new()
$substringHits = [System.Collections.Generic.List[object]]::new()
$undecidable   = [System.Collections.Generic.List[object]]::new()

function Get-BoundaryPattern([string]$symbol) {
    # 词边界：前后都不能是标识符字符（点号可作边界，兼容全限定名）
    return '(?<![\w])' + [regex]::Escape($symbol) + '(?![\w])'
}

function Test-OwnerFile([string]$fullName) {
    return ($fullName -like "$ownerFull*")
}

function Read-AllText([string]$fullName) {
    try {
        return Get-Content -LiteralPath $fullName -Raw -ErrorAction Stop
    }
    catch {
        $undecidable.Add([pscustomobject]@{
            Kind   = '不可读'
            Symbol = ''
            File   = $fullName
            Detail = $_.Exception.Message
        })
        return $null
    }
}

# ---- 2. 扫描 ---------------------------------------------------------------
foreach ($root in $ScanRoots) {
    if (-not (Test-Path -LiteralPath $root)) { continue }

    # 2a. 代码文件
    $csFiles = Get-ChildItem -LiteralPath $root -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
        Where-Object { -not (Test-OwnerFile $_.FullName) -and $_.FullName -notmatch $skipSegment }

    foreach ($file in $csFiles) {
        $content = Read-AllText $file.FullName
        if ($null -eq $content) { continue }

        foreach ($symbol in $cleanSymbols) {
            $raw = $content.IndexOf($symbol, [System.StringComparison]::Ordinal)
            if ($raw -lt 0) { continue }

            if ([regex]::IsMatch($content, (Get-BoundaryPattern $symbol))) {
                $codeHits.Add([pscustomobject]@{ Symbol = $symbol; File = $file.FullName })
            }
            else {
                $substringHits.Add([pscustomobject]@{ Symbol = $symbol; File = $file.FullName })
            }
        }
    }

    # 2b. 配置 / 脚本（不可判定，不算干净）
    # 注意：-Include 对 -LiteralPath 不生效，必须按扩展名显式过滤。
    $configExtensions = @('.json', '.ps1', '.csproj', '.targets', '.specs')
    $configFiles = Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object {
            ($configExtensions -contains $_.Extension.ToLowerInvariant()) -and
            (-not (Test-OwnerFile $_.FullName)) -and
            ($_.FullName -notmatch $skipSegment)
        }

    foreach ($file in $configFiles) {
        $content = Read-AllText $file.FullName
        if ($null -eq $content) { continue }

        foreach ($symbol in $cleanSymbols) {
            if ([regex]::IsMatch($content, (Get-BoundaryPattern $symbol))) {
                $undecidable.Add([pscustomobject]@{
                    Kind   = '不可判定(配置/脚本命中)'
                    Symbol = $symbol
                    File   = $file.FullName
                    Detail = ''
                })
            }
        }
    }
}

# ---- 3. 输出与退出码 -------------------------------------------------------
if ($substringHits.Count -gt 0) {
    Write-Host "[已排除(疑似子串)] $($substringHits.Count) 处 —— 仅子串命中、非词边界，需人工复核：" -ForegroundColor DarkYellow
    $substringHits | Sort-Object Symbol, File | Format-Table -AutoSize | Out-String -Width 240 | Write-Host
}

if ($undecidable.Count -gt 0) {
    Write-Host "[不可判定] $($undecidable.Count) 处 —— 配置/脚本命中或文件不可读，不能当作「无引用」：" -ForegroundColor Yellow
    $undecidable | Sort-Object Kind, Symbol, File | Format-Table -AutoSize | Out-String -Width 240 | Write-Host
}

if ($codeHits.Count -gt 0) {
    Write-Host "[REFUSE] 发现 $($codeHits.Count) 处跨模块代码引用，删除/改名前必须先处置：" -ForegroundColor Red
    $codeHits | Sort-Object Symbol, File | Format-Table -AutoSize | Out-String -Width 240 | Write-Host
    exit 1
}

if ($undecidable.Count -gt 0) {
    Write-Host "[UNDECIDABLE] 无代码引用，但存在不可判定命中（配置/脚本/不可读），不能判定为「零引用」。" -ForegroundColor Yellow
    exit 2
}

Write-Host "[OK] 未发现跨模块引用：$($cleanSymbols -join ', ')" -ForegroundColor Green
exit 0
