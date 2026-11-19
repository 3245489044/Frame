<#
.SYNOPSIS
    入口薄转发的**通用机制件**（单源）—— 目标解析 / 按名传参映射 / SpecCli 参数装配 / 退出码归一。

.DESCRIPTION
    Frame\Invoke 的 19 个入口在收敛前逐字重复同一段样板：
        $target = Join-Path $PSScriptRoot '<rel>'
        $params = @{} ; if ($PSBoundParameters.ContainsKey('X')) { $params['X'] = $X } ...
        $rc = 0
        try { & $target @params; $rc = if ($null -eq $LASTEXITCODE) { 2 } else { $LASTEXITCODE } }
        catch { $rc = 2; Write-Error $_.Exception.Message }
        exit $rc
    本模块把该样板的**可复用机制**提为算子；入口收敛为单一分发器（Frame\Invoke\Invoke-Frame.ps1）
    + 分发表（Frame\Invoke\entries.psd1），逐字语义不变。

    退出码契约（Frame\Invoke\README.md）：0 通过 / 1 失败 / 2 异常或依赖缺失。
    目标未显式 exit 时，$LASTEXITCODE 为 $null ⇒ 归一为 2（与样板一致）。

    依赖方向（硬约束）：CentralTest → Frame（单向）；本件零 CentralTest 引用。
#>

Set-StrictMode -Version Latest

function Get-NormalizedExitCode {
    <#
    .SYNOPSIS
        归一子脚本退出码：未显式 exit（$LASTEXITCODE 为 $null）⇒ 2（异常/依赖缺失）。
    .OUTPUTS
        int（0 / 1 / 2 …）。
    #>
    [CmdletBinding()]
    param()

    if ($null -eq $LASTEXITCODE) { return 2 }
    return [int]$LASTEXITCODE
}

function Resolve-DispatchTarget {
    <#
    .SYNOPSIS
        解析转发目标为绝对路径；不存在即抛（fail-fast，防「转发件指向已删除实现」静默失败）。
    .PARAMETER BaseDir
        相对基准目录（通常 = 入口脚本 $PSScriptRoot）。
    .PARAMETER RelativePath
        目标相对路径。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$BaseDir,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )

    $candidate = Join-Path $BaseDir $RelativePath
    if (-not (Test-Path -LiteralPath $candidate)) {
        throw "[Dispatcher] 转发目标不存在：$RelativePath（解析为 $candidate）"
    }
    return (Resolve-Path -LiteralPath $candidate).Path
}

function Get-ScriptParameterNames {
    <#
    .SYNOPSIS
        读目标脚本 param 块形参名（AST 只读解析，不执行脚本）。

    .DESCRIPTION
        参数契约的**唯一真源** = 目标脚本 param。分发表不再手写 Map：
        E3/ANTI-DUAL-COMPOSITION —— 手写 Map 与 param 双写必漂移（删参数忘删映射 ⇒ RawArgs 吞参数）。

    .OUTPUTS
        string[]（无 param 块 ⇒ 空数组，由调用方判红）。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "[Dispatcher] 目标脚本不存在（参数契约不可派生）：$Path"
    }
    $tokens = $null
    $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    if (@($errors).Count -gt 0) {
        $e0 = @($errors)[0]
        throw ("[Dispatcher] 目标脚本语法错误：{0}（L{1}：{2}）" -f $Path, $e0.Extent.StartLineNumber, $e0.Message)
    }
    $names = @()
    if ($null -ne $ast.ParamBlock) {
        $names = @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
    }
    return , $names
}

function Get-DispatchParamMap {
    <#
    .SYNOPSIS
        由目标脚本 param 反射派生「入口形参名 -> 目标形参名」映射。

    .DESCRIPTION
        默认恒等（入口名 = 目标名）；命名确实不同的少数入口用 Renames 声明改名，
        且 Renames 的目标名必须存在于目标 param（否则派生失败即抛，禁静默丢参数）。
        「派生失败降级为空集」= ANTI-SEMANTIC-EXEMPTION，故一律 throw。

    .OUTPUTS
        hashtable（entryName -> targetName）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$TargetPath,
        [hashtable]$Renames = @{}
    )

    $targetParams = Get-ScriptParameterNames -Path $TargetPath
    if (@($targetParams).Count -eq 0) {
        throw "[Dispatcher] 目标脚本无 param 块（无法派生参数契约）：$TargetPath"
    }

    $map = @{}
    foreach ($p in @($targetParams)) { $map[[string]$p] = [string]$p }
    foreach ($key in @($Renames.Keys)) {
        $target = [string]$Renames[$key]
        if (@($targetParams) -notcontains $target) {
            throw ("[Dispatcher] Renames 指向目标不存在的形参：{0} -> {1}（{2}）" -f $key, $target, $TargetPath)
        }
        $map[[string]$key] = $target
    }
    return $map
}

function Get-DispatchContract {
    <#
    .SYNOPSIS
        解析一次转发的**参数契约**（执行目标 + 派生映射）。

    .DESCRIPTION
        普通入口：契约 = 目标脚本 param。
        ContractTable：目标本身也是分发器（如 CentralTest）时，契约须取「被转发动作的最终实现件」param，
        否则会把分发器的全参面（42 个）当成单动作契约（多接受 ⇒ 静默忽略，等于放宽 arg-contract）。
        ContractTable 指向目标目录下的另一份 entries.psd1，动作由 Fixed.Action 给出 —— 仍只引用注册表，不复制参数表。

    .OUTPUTS
        @{ TargetPath = 执行目标绝对路径; Map = 派生映射 }
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Entry,
        [Parameter(Mandatory = $true)][string]$BaseDir
    )

    $targetPath = Resolve-DispatchTarget -BaseDir $BaseDir -RelativePath ([string]$Entry['Target'])
    $renames = if ($Entry.ContainsKey('Renames')) { [hashtable]$Entry['Renames'] } else { @{} }

    if ($Entry.ContainsKey('ContractTable')) {
        $nestedAction = ''
        if ($Entry.ContainsKey('Fixed') -and $Entry['Fixed'].ContainsKey('Action')) { $nestedAction = [string]$Entry['Fixed']['Action'] }
        if ([string]::IsNullOrWhiteSpace($nestedAction)) {
            throw "[Dispatcher] ContractTable 须配合 Fixed.Action（无法定位被转发动作）：$($Entry['Target'])"
        }
        $nestedBase = Split-Path -Parent $targetPath
        $nestedTable = Import-DispatchTable -Path (Join-Path $nestedBase ([string]$Entry['ContractTable']))
        $nested = Get-DispatchEntry -Table $nestedTable -Action $nestedAction
        $targetPath = Resolve-DispatchTarget -BaseDir $nestedBase -RelativePath ([string]$nested['Target'])
        if ($nested.ContainsKey('Renames')) {
            foreach ($k in @($nested['Renames'].Keys)) {
                if (-not $renames.ContainsKey([string]$k)) { $renames[[string]$k] = $nested['Renames'][$k] }
            }
        }
    }

    return [pscustomobject]@{
        TargetPath = $targetPath
        Map        = (Get-DispatchParamMap -TargetPath $targetPath -Renames $renames)
    }
}

function New-DispatchParams {
    <#
    .SYNOPSIS
        依分发表项把入口的绑定参数映射为目标脚本形参（哈希表 splatting，按名传参）。

    .DESCRIPTION
        ParamMap 由 Get-DispatchContract 派生（E1/E3 单源），本件只按名装配。
        Always : 即使调用方未显式绑定（走默认值）也须透传的入口形参名（如需要恒定透传的开关名）。
        仅当入口显式绑定 或 出现在 Always 时才透传 —— 与收敛前的 `$PSBoundParameters.ContainsKey` 语义一致。

    .OUTPUTS
        hashtable。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Entry,
        [Parameter(Mandatory = $true)][hashtable]$BoundParameters,
        [Parameter(Mandatory = $true)][hashtable]$ParamMap
    )

    $map = $ParamMap
    $always = @($Entry['Always'] | Where-Object { $null -ne $_ -and [string]$_ -ne '' })
    $omitWhenEmpty = @($Entry['OmitWhenEmpty'] | Where-Object { $null -ne $_ -and [string]$_ -ne '' })
    foreach ($key in $always) {
        if (-not $map.ContainsKey([string]$key)) {
            throw "[Dispatcher] Always 声明了目标不存在的形参：$key（目标：$($Entry['Target'])）"
        }
    }

    $params = @{}
    foreach ($key in @($map.Keys)) {
        if ($BoundParameters.ContainsKey($key) -or ($always -contains $key)) {
            $value = $BoundParameters[$key]
            # OmitWhenEmpty（P4）：空串 / 空数组不下发，避免目标形参 ValidateSet 被空值打红。
            if ($omitWhenEmpty -contains $key) {
                if ($null -eq $value) { continue }
                if ($value -is [string] -and [string]::IsNullOrWhiteSpace($value)) { continue }
                if (@($value).Count -eq 0) { continue }
            }
            $params[[string]$map[$key]] = $value
        }
    }
    # Fixed：常量目标形参（如转发到「单一入口 + -Action」形态时的 Action 选择子）
    if ($Entry.ContainsKey('Fixed')) {
        foreach ($k in @($Entry['Fixed'].Keys)) { $params[[string]$k] = $Entry['Fixed'][$k] }
    }
    return $params
}

function New-SpecCliArgs {
    <#
    .SYNOPSIS
        依分发表项装配 SpecSourceGen.Cli 命令行参数（token 序列）。

    .DESCRIPTION
        Options : @( @{ Param='CasesRoot'; Token='--cases'; Always=$true; Switch=$false }, ... )
        Always  : 未显式绑定也下发（取入口默认值，如 CasesRoot 缺省 = AgentTest）。
        Switch  : 布尔开关（仅下发 token，不带值）。
        仅当入口显式绑定 或 出现在该项 Always 时下发 —— 与收敛前逐项 `if ($PSBoundParameters.ContainsKey)` 一致。

    .OUTPUTS
        string[]。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Entry,
        [Parameter(Mandatory = $true)][hashtable]$BoundParameters
    )

    $list = New-Object System.Collections.Generic.List[string]
    $list.Add([string]$Entry['Verb'])

    foreach ($opt in @($Entry['Options'])) {
        $isSwitch = $false
        if ($opt.ContainsKey('Switch')) { $isSwitch = [bool]$opt['Switch'] }

        $bound = $BoundParameters.ContainsKey([string]$opt['Param'])
        if (-not $bound -and $opt.ContainsKey('Always') -and [bool]$opt['Always']) { $bound = $true }
        if (-not $bound) { continue }

        $list.Add([string]$opt['Token'])
        if ($isSwitch) { continue }

        $value = $BoundParameters[[string]$opt['Param']]
        if ($opt.ContainsKey('Repeat') -and [bool]$opt['Repeat']) {
            # 多值选项：token 随每个元素重复（如 --source A --source B）
            foreach ($item in @($value)) { $list.Add([string]$item) }
        }
        else {
            $list.Add([string]$value)
        }
    }

    # `,` 必要：单元素/空数组若不加，会随管道解包为标量/$null（消费方随后 -contains 判定即失准）
    return , $list.ToArray()
}

function Write-DispatchFailure {
    <#
    .SYNOPSIS
        入口失败出口（单一实现）—— 保留错误记录的类型/位置/脚本栈，禁降级为 `$_.Exception.Message`。
    .DESCRIPTION
        为什么收敛成一个算子：`Write-Error $_.Exception.Message` 会把 ErrorRecord 压成一行文本，
        位置与调用栈全部丢失，调用方只能看到「不能对值为 Null 的表达式调用方法」这类无定位价值的文案
        （实测：启动链根因排查被迫逐层手工复现）。本算子打印 异常类型 + 消息 + 脚本栈；
        退出码仍由调用方按 0/1/2 契约归一（本算子不改退出码、不吞异常）。
    .PARAMETER ErrorRecord
        `catch` 块内的 `$_`。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][System.Management.Automation.ErrorRecord]$ErrorRecord)

    $exception = $ErrorRecord.Exception
    if ($null -eq $exception) {
        Write-Host ("[Invoke-Frame] 失败：{0}" -f [string]$ErrorRecord) -ForegroundColor Red
        return
    }

    Write-Host ("[Invoke-Frame] 失败：{0}：{1}" -f $exception.GetType().FullName, $exception.Message) -ForegroundColor Red

    $stack = [string]$ErrorRecord.ScriptStackTrace
    if (-not [string]::IsNullOrWhiteSpace($stack)) {
        foreach ($frame in @($stack -split "`r?`n")) {
            if (-not [string]::IsNullOrWhiteSpace($frame)) {
                Write-Host ("  at " + $frame.Trim()) -ForegroundColor DarkGray
            }
        }
    }
}

function Import-DispatchTable {
    <#
    .SYNOPSIS
        装载分发表（纯数据 psd1）。
    .PARAMETER Path
        分发表路径。
    .OUTPUTS
        hashtable。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "[Dispatcher] 分发表不存在：$Path"
    }
    return (Import-PowerShellDataFile -LiteralPath $Path)
}

function Get-DispatchEntry {
    <#
    .SYNOPSIS
        按动作名取分发表项；未登记即抛（fail-loud，列出已登记动作）。
    .PARAMETER Table
        分发表（Import-DispatchTable 产物）。
    .PARAMETER Action
        动作名（小写、连字符形态，如 'locate-test'）。
    .OUTPUTS
        hashtable。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Table,
        [Parameter(Mandatory = $true)][string]$Action
    )

    $entries = [hashtable]$Table['Entries']
    if (-not $entries.ContainsKey($Action)) {
        throw ("[Dispatcher] 未登记的动作：'{0}'（已登记：{1}）" -f $Action, (($entries.Keys | Sort-Object) -join ', '))
    }
    return [hashtable]$entries[$Action]
}

Export-ModuleMember -Function @(
    'Get-NormalizedExitCode',
    'Resolve-DispatchTarget',
    'Get-ScriptParameterNames',
    'Get-DispatchParamMap',
    'Get-DispatchContract',
    'New-DispatchParams',
    'New-SpecCliArgs',
    'Import-DispatchTable',
    'Get-DispatchEntry',
    'Write-DispatchFailure'
)