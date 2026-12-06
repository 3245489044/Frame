#requires -Version 5.1
<#
.SYNOPSIS
    启动契约（LaunchContract）装载与校验原语 —— 单一实现。

.DESCRIPTION
    契约单源 = Share\Launch\Launchers\<product>.launch.psd1（纯数据）。
    消费方 = Invoke-LaunchEntry.ps1（执行体 S1）/ Invoke-LaunchSelfTest.ps1 / Operation\DSL\Meta\Check-LaunchContract.ps1。
    本件只做「读 + 判 + 派生」，零启动副作用、零产品知识（产品差异全部在 psd1 里）。

    判据载体 = 契约表项 + 文件存在性 + 入口文件集合（结构事实；禁执行者叙述）。
#>

Set-StrictMode -Version Latest

# 仓库根解析单源 = PScriptManager\Framework\DirectoryMap（Get-SuperRoot：含 Frame\ + Projects\ 的目录，
# 与目录深度无关）。本件只委托，禁再写一份上溯循环（启动面根解析曾有四份副本，挪目录即静默指错根）。
Import-Module (Join-Path $PSScriptRoot '..\..\PScriptManager\Framework\DirectoryMap.psm1') -Force -DisableNameChecking

function Get-LaunchRepoRoot {
    <#
    .SYNOPSIS
        由脚本位置向上定位仓库超根（委托 DirectoryMap.Get-SuperRoot；未命中原样返回 $null）。
    #>
    [CmdletBinding()]
    param([string]$StartPath = $PSScriptRoot)

    try { return [string](Get-SuperRoot -StartPath $StartPath) } catch { return $null }
}

function Get-LaunchEntryRoot {
    <#
    .SYNOPSIS
        取契约声明的入口根（EntryRoot，仓库根下的单层目录名）。
    .DESCRIPTION
        覆盖范围的**唯一定义**来自契约声明（EntryRoot + Entries），不来自门禁自选的扫描根：
        移动扫描根本身就是改声明，而声明改了就要重新满足「登记的必须存在」。
        非法形态（缺省 / 含分隔符 / 绝对路径 / 相对前缀）⇒ 返回 ''，由 Test-LaunchContract 判 K7。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Contract)

    if ($Contract -isnot [System.Collections.IDictionary]) { return '' }
    $rel = [string]$Contract['EntryRoot']
    if ([string]::IsNullOrWhiteSpace($rel)) { return '' }
    if ($rel -match '[\\/]' -or [System.IO.Path]::IsPathRooted($rel) -or $rel -match '^\.') { return '' }
    return $rel
}

function Get-LaunchContractDir {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$RepoRoot)
    return (Join-Path $RepoRoot 'Frame\PowerShellScript\Share\Launch\Launchers')
}

function Get-LaunchContractPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Product
    )
    return (Join-Path (Get-LaunchContractDir -RepoRoot $RepoRoot) ($Product + '.launch.psd1'))
}

function Get-LaunchContractList {
    <#
    .SYNOPSIS
        枚举全部契约文件（门禁与自测的正对照面）。
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $dir = Get-LaunchContractDir -RepoRoot $RepoRoot
    if (-not (Test-Path -LiteralPath $dir)) { return @() }
    return @(Get-ChildItem -LiteralPath $dir -Filter '*.launch.psd1' -File -ErrorAction SilentlyContinue | Sort-Object Name)
}

function Import-LaunchContract {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)
    return (Import-PowerShellDataFile -LiteralPath $Path)
}

function Get-LaunchContractHash {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Get-LaunchIncludedEntries {
    <#
    .SYNOPSIS
        取入口根下的全部入口脚本（递归；返回入口根相对路径 + 文件名）。
    .DESCRIPTION
        递归是判据的一部分：只扫顶层的实现在「把入口挪进子目录」时会静默失明。
        目录由调用方按契约 EntryRoot 给出（本件禁硬编码 'EnableMent' —— 扫描根不得有第二个出处）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Dir,
        [string]$RepoRoot = ''
    )

    if (-not (Test-Path -LiteralPath $Dir)) { return @() }

    $root = $Dir.TrimEnd('\')
    $out = foreach ($f in @(Get-ChildItem -LiteralPath $Dir -Filter '*.bat' -File -Recurse -ErrorAction SilentlyContinue)) {
        $rel = $f.FullName
        if ($root.Length -gt 0 -and $f.FullName.StartsWith($root + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            $rel = $f.FullName.Substring($root.Length + 1)
        }
        $repoRel = $rel
        if (-not [string]::IsNullOrWhiteSpace($RepoRoot)) {
            $rr = $RepoRoot.TrimEnd('\')
            if ($f.FullName.StartsWith($rr + '\', [System.StringComparison]::OrdinalIgnoreCase)) { $repoRel = $f.FullName.Substring($rr.Length + 1) }
        }
        [pscustomobject]@{ Name = $f.Name; RelativePath = $rel; RepoRelativePath = $repoRel; FullName = $f.FullName }
    }
    return @($out | Sort-Object RelativePath)
}

function Get-LaunchContractEntry {
    <#
    .SYNOPSIS
        解析入口声明（id → 批文件 + 附加参数 + 是否交互）。
    .DESCRIPTION
        入口 id 与批文件名解耦：批文件名可为中文/多入口共产品，映射在契约 Entries 内显式声明。
        Entries 同时承载非启动入口（Kind=tool，如分发构建工具）：它们登记在册（覆盖范围可判），
        但**不可作为启动入口**解析 —— 申请它即契约错误，由调用方走契约错误通道。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Contract,
        [string]$EntryId = ''
    )

    $entries = $Contract['Entries']
    if ($entries -isnot [System.Collections.IDictionary] -or $entries.Count -eq 0) {
        throw '契约未声明 Entries（入口映射缺失）'
    }

    $launchIds = @($entries.Keys | Where-Object {
            [string]$entries[$_]['Kind'] -eq 'launch'
        } | Sort-Object)
    if ($launchIds.Count -eq 0) { throw '契约未声明任何启动入口（Kind=launch）' }

    if ([string]::IsNullOrWhiteSpace($EntryId)) {
        if ($Contract.Contains('DefaultEntry') -and -not [string]::IsNullOrWhiteSpace([string]$Contract['DefaultEntry'])) {
            $EntryId = [string]$Contract['DefaultEntry']
        }
        else {
            $EntryId = [string]$launchIds[0]
        }
    }

    if (-not $entries.Contains($EntryId)) {
        throw ("契约未声明入口 '{0}'（可启动入口：{1}）" -f $EntryId, ($launchIds -join ', '))
    }
    if ($launchIds -notcontains $EntryId) {
        throw ("契约项 '{0}' 是工具入口（Kind={1}），不可作为启动入口（可用：{2}）" -f $EntryId, [string]$entries[$EntryId]['Kind'], ($launchIds -join ', '))
    }

    $def = $entries[$EntryId]
    $envDelta = $def['Env']
    if ($envDelta -isnot [System.Collections.IDictionary]) { $envDelta = @{} }
    return [pscustomobject]@{
        Id          = $EntryId
        Script      = [string]$def['Script']
        Args        = @($def['Args'])
        Interactive = [bool]$def['Interactive']
        Env         = $envDelta
    }
}

function Test-LaunchContract {
    <#
    .SYNOPSIS
        契约合格性判定（纯函数）。
    .OUTPUTS
        string[]（空 = 合格）。每项形如 'K1 子句：明细'。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]$Contract,
        [Parameter(Mandatory = $true)][string]$ContractPath,
        [Parameter(Mandatory = $true)][string]$RepoRoot
    )

    $v = [System.Collections.Generic.List[string]]::new()

    if ($Contract -isnot [System.Collections.IDictionary]) {
        $v.Add('K0 契约根：须为哈希表')
        return [string[]]$v.ToArray()
    }

    if ([string]$Contract['Schema'] -ne 'launch-contract-v1') {
        $v.Add(("K0 Schema：须为 'launch-contract-v1'（实际 '{0}'）" -f [string]$Contract['Schema']))
    }

    $product = [string]$Contract['Product']
    if ([string]::IsNullOrWhiteSpace($product)) {
        $v.Add('K0 Product：缺省')
    }
    else {
        $leaf = [System.IO.Path]::GetFileName($ContractPath)
        if ($leaf -ne ($product + '.launch.psd1')) {
            $v.Add(("K0 Product：契约文件名须为 '{0}.launch.psd1'（实际 '{1}'）" -f $product, $leaf))
        }
        if ($product -match '[\\/]') { $v.Add('K0 Product：禁含路径分隔符') }
    }

    if ($Contract['Host'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K1 Host：缺省')
    }
    else {
        $hostDef = $Contract['Host']
        foreach ($key in @('Group', 'Entry', 'WorkingRoot')) {
            if ([string]::IsNullOrWhiteSpace([string]$hostDef[$key])) { $v.Add(("K1 Host.{0}：缺省" -f $key)) }
        }
        if (-not ([string]$hostDef['Entry']).EndsWith('.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
            $v.Add('K1 Host.Entry：须为 .exe（装载面根由装配闭包解析，契约只写文件名）')
        }
        $interactive = $hostDef['Interactive']
        if ($interactive -isnot [System.Collections.IDictionary] -or [string]::IsNullOrWhiteSpace([string]$interactive['Script'])) {
            $v.Add('K1 Host.Interactive.Script：缺省（交互入口须给出运行器脚本）')
        }
        elseif (-not (Test-Path -LiteralPath (Join-Path $RepoRoot ([string]$interactive['Script'])))) {
            $v.Add(("K1 Host.Interactive.Script：文件不在位 '{0}'" -f [string]$interactive['Script']))
        }
    }

    if ($Contract['Build'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K2 Build：缺省')
    }
    else {
        $build = $Contract['Build']
        $buildEntry = [string]$build['Entry']
        if ([string]::IsNullOrWhiteSpace($buildEntry)) { $v.Add('K2 Build.Entry：缺省') }
        elseif (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $buildEntry))) { $v.Add(("K2 Build.Entry：文件不在位 '{0}'" -f $buildEntry)) }
        if (@('dev', 'locked') -notcontains [string]$build['Mode']) {
            $v.Add(("K2 Build.Mode：须 ∈ {{dev,locked}}（实际 '{0}'）" -f [string]$build['Mode']))
        }
        # 启动作用域必须经计划（kind=launch）：PlanId 非空且为受控 token（禁路径/空格）。
        $planId = [string]$build['PlanId']
        if ([string]::IsNullOrWhiteSpace($planId)) {
            $v.Add('K2 Build.PlanId：缺省（启动作用域必须经 launch 计划声明）')
        }
        elseif ($planId -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') {
            $v.Add(("K2 Build.PlanId：非法 token '{0}'" -f $planId))
        }
        # 跨代处置策略（K14）：声明后必须受控词完整；缺项/越界 ⇒ 脚本会按未声明分支执行。
        if ($build.Contains('StaleGeneration')) {
            $staleGen = $build['StaleGeneration']
            if ($staleGen -isnot [System.Collections.IDictionary]) {
                $v.Add('K14 Build.StaleGeneration：须为哈希表')
            }
            else {
                foreach ($key in @('Policy', 'NonInteractive')) {
                    if (-not $staleGen.Contains($key)) { $v.Add(("K14 Build.StaleGeneration.{0}：缺省" -f $key)) }
                }
                if ($staleGen.Contains('Policy') -and @('prompt', 'skip', 'refuse') -notcontains [string]$staleGen['Policy']) {
                    $v.Add(("K14 Build.StaleGeneration.Policy：须 ∈ {{prompt,skip,refuse}}（实际 '{0}'）" -f [string]$staleGen['Policy']))
                }
                if ($staleGen.Contains('NonInteractive') -and @('skip', 'refuse') -notcontains [string]$staleGen['NonInteractive']) {
                    $v.Add(("K14 Build.StaleGeneration.NonInteractive：须 ∈ {{skip,refuse}}（实际 '{0}'）" -f [string]$staleGen['NonInteractive']))
                }
            }
        }
    }

    foreach ($p in @($Contract['Preconditions'])) {
        if (@('assembly-closure', 'binary-contract', 'none') -notcontains [string]$p) {
            $v.Add(("K3 Preconditions：未知前置 '{0}'（受控词 assembly-closure/binary-contract/none）" -f [string]$p))
        }
    }

    if ($Contract['Smoke'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K4 Smoke：缺省')
    }
    else {
        $smoke = $Contract['Smoke']
        $smokeScript = [string]$smoke['Script']
        if ([string]::IsNullOrWhiteSpace($smokeScript)) { $v.Add('K4 Smoke.Script：缺省') }
        elseif (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $smokeScript))) { $v.Add(("K4 Smoke.Script：文件不在位 '{0}'" -f $smokeScript)) }
        if ([int]$smoke['TimeoutSeconds'] -le 0) { $v.Add('K4 Smoke.TimeoutSeconds：须 > 0') }
        if ([int]$smoke['AliveSeconds'] -le 0) { $v.Add('K4 Smoke.AliveSeconds：须 > 0') }
    }

    if ($Contract['ExitCodes'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K5 ExitCodes：缺省')
    }
    else {
        $codes = $Contract['ExitCodes']
        foreach ($k in @($codes.Keys)) {
            if ([string]$k -notmatch '^\d+$') { $v.Add(("K5 ExitCodes：键须为十进制码（实际 '{0}'）" -f [string]$k)) }
            if ([string]::IsNullOrWhiteSpace([string]$codes[$k])) { $v.Add(("K5 ExitCodes.{0}：语义缺省" -f [string]$k)) }
        }
        if (-not $codes.Contains(0)) { $v.Add('K5 ExitCodes：须声明 0=ok') }
        if (-not $codes.Contains(2)) { $v.Add('K5 ExitCodes：须声明 2=precondition（失败可归因的最低码）') }
    }

    if ($Contract['Parameters'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K6 Parameters：缺省（框架开关白名单不可缺）')
    }
    else {
        foreach ($k in @($Contract['Parameters'].Keys)) {
            if ([string]$k -notmatch '^--[A-Za-z0-9\-]+$') { $v.Add(("K6 Parameters：键须为 '--x' 形态（实际 '{0}'）" -f [string]$k)) }
            if (@('flag', 'value') -notcontains [string]$Contract['Parameters'][$k]) {
                $v.Add(("K6 Parameters.{0}：类型须 ∈ {{flag,value}}（实际 '{1}'）" -f [string]$k, [string]$Contract['Parameters'][$k]))
            }
        }
    }

    if ($Contract['Passthrough'] -isnot [System.Collections.IEnumerable] -or $Contract['Passthrough'] -is [string]) {
        $v.Add('K6 Passthrough：须为数组')
    }
    else {
        foreach ($p in @($Contract['Passthrough'])) {
            if ([string]$p -notmatch '^--[A-Za-z0-9\-]+$') { $v.Add(("K6 Passthrough：项须为 '--x' 形态（实际 '{0}'）" -f [string]$p)) }
        }
    }

    # ── K7 入口覆盖（唯一编号；契约注释 / 实现消息 / 门禁报表一律 K7）──
    # 方向是「声明 → 存在」的反向校验，不是「扫到谁算谁」：
    #   K7-a 每个登记项必须在声明位置存在（移动/改名/移出扫描根都会红）
    #   K7-b 一个入口文件不得被两个 id 映射（绑定不确定）
    #   K7-c 入口根下**递归**找到的每个 *.bat 必须登记（Kind=launch|tool 皆可）
    #   K7-d 已登记入口不得在入口根之外留同名副本（移出扫描根≠合格）
    #   K7-e Kind 必须显式；Kind=tool 必须给出豁免理由
    $entryRootRel = Get-LaunchEntryRoot -Contract $Contract
    $entryDir = ''
    if ([string]::IsNullOrWhiteSpace($entryRootRel)) {
        $v.Add("K7 EntryRoot：缺省或非法（须为仓库根下的单层目录名，如 'EnableMent'；覆盖范围不得由门禁自选扫描根定义）")
    }
    else {
        $entryDir = Join-Path $RepoRoot $entryRootRel
        if (-not (Test-Path -LiteralPath $entryDir)) {
            $v.Add(("K7 EntryRoot：目录不在位 '{0}'（禁以空扫描面判绿）" -f $entryRootRel))
        }
    }

    if ($Contract['Entries'] -isnot [System.Collections.IDictionary] -or $Contract['Entries'].Count -eq 0) {
        $v.Add('K7 Entries：缺省（入口映射不可缺）')
    }
    else {
        $entries = $Contract['Entries']
        $mapped = @{}      # 入口根相对路径 → id
        $leafIds = @{}     # 文件名 → id（用于「入口根之外的副本」探测）
        $launchIds = [System.Collections.Generic.List[string]]::new()

        foreach ($id in @($entries.Keys)) {
            $script = [string]$entries[$id]['Script']
            $kind = [string]$entries[$id]['Kind']
            if ([string]::IsNullOrWhiteSpace($kind)) {
                $v.Add(("K7 Entries.{0}.Kind：缺省（须显式 launch/tool；禁隐式默认）" -f $id))
            }
            elseif (@('launch', 'tool') -notcontains $kind) {
                $v.Add(("K7 Entries.{0}.Kind：须 ∈ {{launch,tool}}（实际 '{1}'）" -f $id, $kind))
            }
            else {
                if ($kind -eq 'launch') { $launchIds.Add([string]$id) }
                if ($kind -eq 'tool' -and [string]::IsNullOrWhiteSpace([string]$entries[$id]['Reason'])) {
                    $v.Add(("K7 Entries.{0}.Reason：Kind=tool 须给出豁免理由（明确豁免，禁隐式放行）" -f $id))
                }
            }

            if ([string]::IsNullOrWhiteSpace($script)) { $v.Add(("K7 Entries.{0}.Script：缺省" -f $id)); continue }

            $key = $script.Replace('/', '\').Trim('\')
            # 声明的入口必须留在入口根内：允许 '..'/绝对路径等于给了「换个目录就绕开覆盖」的后门。
            if ([System.IO.Path]::IsPathRooted($key) -or $key -match '(^|\\)\.\.($|\\)') {
                $v.Add(("K7 Entries.{0}.Script：须为入口根内的相对路径（禁 '..'/绝对路径；实际 '{1}'）" -f $id, $script))
                continue
            }
            if (-not [string]::IsNullOrWhiteSpace($entryDir)) {
                if (-not (Test-Path -LiteralPath (Join-Path $entryDir $key))) {
                    $v.Add(("K7 Entries.{0}.Script：登记位置不存在 '{1}\{2}'（登记的必须存在）" -f $id, $entryRootRel, $key))
                }
            }
            if ($mapped.ContainsKey($key)) {
                $v.Add(("K7 Entries：入口 '{0}' 被多个契约项映射（{1} / {2}）⇒ 绑定不确定" -f $key, $mapped[$key], $id))
            }
            else { $mapped[$key] = $id }

            $leaf = [System.IO.Path]::GetFileName($key)
            if (-not $leafIds.ContainsKey($leaf)) { $leafIds[$leaf] = $id }
        }

        # K7-c 存在必须登记（递归入口根；子目录里的入口同样在名单内）
        if (-not [string]::IsNullOrWhiteSpace($entryDir) -and (Test-Path -LiteralPath $entryDir)) {
            foreach ($f in @(Get-LaunchIncludedEntries -Dir $entryDir -RepoRoot $RepoRoot)) {
                if (-not $mapped.ContainsKey($f.RelativePath)) {
                    $v.Add(("K7 Entries：入口 '{0}' 无契约映射（须在契约 Entries 登记 Kind=launch|tool；入口根={1}）" -f $f.RelativePath, $entryRootRel))
                }
            }
        }

        # K7-d 已登记入口在入口根之外的同名副本（本次事故形态：移动到 Environment\）
        if (-not [string]::IsNullOrWhiteSpace($entryDir) -and $leafIds.Count -gt 0) {
            $probeDirs = @($RepoRoot) + @(Get-ChildItem -LiteralPath $RepoRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
            foreach ($leaf in @($leafIds.Keys | Sort-Object)) {
                foreach ($d in $probeDirs) {
                    if ([string]::Equals($d.TrimEnd('\'), $entryDir.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) { continue }
                    $probe = Join-Path $d $leaf
                    if (-not (Test-Path -LiteralPath $probe)) { continue }
                    $relProbe = $probe
                    if ($probe.StartsWith($RepoRoot.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) { $relProbe = $probe.Substring($RepoRoot.TrimEnd('\').Length + 1) }
                    $v.Add(("K7 Entries：入口 '{0}' 在入口根之外出现副本 '{1}'（移出扫描根≠合格：须原位，或删副本）" -f $leaf, $relProbe))
                }
            }
        }

        # DefaultEntry 必须指向启动入口（不得指向工具入口）
        $defaultEntry = [string]$Contract['DefaultEntry']
        if (-not [string]::IsNullOrWhiteSpace($defaultEntry) -and $launchIds -notcontains $defaultEntry) {
            $v.Add(("K7 DefaultEntry：须指向 Kind=launch 的入口（实际 '{0}'）" -f $defaultEntry))
        }
    }

    if ($Contract['Environment'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K8 Environment：缺省（须为哈希表，可空表）')
    }
    else {
        foreach ($k in @($Contract['Environment'].Keys)) {
            if ([string]::IsNullOrWhiteSpace([string]$Contract['Environment'][$k])) {
                $v.Add(("K8 Environment.{0}：值缺省（禁注入空值）" -f $k))
            }
        }
    }

    if ($Contract['Window'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K9 Window：缺省')
    }
    else {
        if (@('until-key', 'never') -notcontains [string]$Contract['Window']['HoldOnExit']) {
            $v.Add(("K9 Window.HoldOnExit：须 ∈ {{until-key,never}}（实际 '{0}'）" -f [string]$Contract['Window']['HoldOnExit']))
        }
        if (@('always', 'never') -notcontains [string]$Contract['Window']['HoldOnFailure']) {
            $v.Add(("K9 Window.HoldOnFailure：须 ∈ {{always,never}}（实际 '{0}'）" -f [string]$Contract['Window']['HoldOnFailure']))
        }
    }

    if ($Contract['Trace'] -isnot [System.Collections.IDictionary]) {
        $v.Add('K10 Trace：缺省（失败不可观测）')
    }
    else {
        if ([string]::IsNullOrWhiteSpace([string]$Contract['Trace']['Dir'])) { $v.Add('K10 Trace.Dir：缺省') }
        if ([int]$Contract['Trace']['KeepDays'] -le 0) { $v.Add('K10 Trace.KeepDays：须 > 0') }
        $tee = @($Contract['Trace']['Tee'])
        foreach ($stream in @('stdout', 'stderr')) {
            if ($tee -notcontains $stream) { $v.Add(("K10 Trace.Tee：须含 '{0}'（原文保留，禁摘要）" -f $stream)) }
        }
    }

    if ($Contract['Gates'] -isnot [System.Collections.IEnumerable] -or $Contract['Gates'] -is [string]) {
        $v.Add('K11 Gates：须为数组（可为空数组）')
    }

    $text = [System.IO.File]::ReadAllText($ContractPath)
    if ($text -match 'BuildOutput') {
        $v.Add("K12 契约文本：出现 'BuildOutput' 字面（装载面根须由装配闭包解析，契约只写 Group）")
    }

    # ── K13 意图分道（D2）──
    #   判据：Intent 块可选（缺省 = Run 语义）；声明后 Default ∈ Allowed ∧ Allowed ⊆ 受控词 ∧
    #   Accept 策略四键齐备且 FailOpen=false（INV-B 的唯一显式载体）。
    if ($Contract.Contains('Intent')) {
        $intent = $Contract['Intent']
        if ($intent -isnot [System.Collections.IDictionary]) {
            $v.Add('K13 Intent：须为哈希表')
        }
        else {
            $controlled = @('Run', 'Accept', 'Diagnose')
            $allowed = @($intent['Allowed'])
            if ($allowed.Count -eq 0) { $v.Add('K13 Intent.Allowed：缺省（受控词集合不可空）') }
            foreach ($a in $allowed) {
                if ($controlled -notcontains [string]$a) {
                    $v.Add(("K13 Intent.Allowed：未知意图 '{0}'（受控词 Run/Accept/Diagnose）" -f [string]$a))
                }
            }
            $defaultIntent = [string]$intent['Default']
            if ([string]::IsNullOrWhiteSpace($defaultIntent)) { $v.Add('K13 Intent.Default：缺省') }
            elseif ($allowed -notcontains $defaultIntent) {
                $v.Add(("K13 Intent.Default：须 ∈ Allowed（实际 '{0}'）" -f $defaultIntent))
            }
            if ($allowed -contains 'Accept') {
                $policy = $intent['Accept']
                if ($policy -isnot [System.Collections.IDictionary]) {
                    $v.Add('K13 Intent.Accept：缺省（Accept 意图必须有显式策略块）')
                }
                else {
                    foreach ($key in @('FailOpen', 'ContractPreflight', 'RequireClosure', 'RequireProvenance')) {
                        if (-not $policy.Contains($key)) { $v.Add(("K13 Intent.Accept.{0}：缺省" -f $key)) }
                    }
                    if ($policy.Contains('FailOpen') -and [bool]$policy['FailOpen']) {
                        $v.Add('K13 Intent.Accept.FailOpen：须为 $false（验收意图禁止 fail-open；INV-B）')
                    }
                }
            }
        }
    }

    return [string[]]$v.ToArray()
}

function Test-LaunchExitCodeContract {
    <#
    .SYNOPSIS
        退出码契约判定（单实现；门禁 Check-LaunchExitCodes 与自测 T3 共用）。
    .DESCRIPTION
        同一组判据此前写了两份（门禁内联正则 + 自测自写正则），同一契约可在一处 PASS、另一处 FAIL。
        现收敛到本函数：判据载体 = 契约 ExitCodes × 执行体常量退出点（结构事实）。
        Baseline 必带 LiteralExitPattern / ZeroLiteralPattern / WaitAnchor / ProcessExitAnchor。
    .OUTPUTS
        string[]（空 = 合格）。编号 EC1–EC4 属本判据自身。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$ExecutorText,
        [Parameter(Mandatory = $true)][int[]]$DeclaredExitCodes,
        [Parameter(Mandatory = $true)]$Baseline
    )

    $v = [System.Collections.Generic.List[string]]::new()

    if ([regex]::IsMatch($ExecutorText, [string]$Baseline.ZeroLiteralPattern.Value)) {
        $v.Add('[EC1] 执行体含常量 exit 0（0 必须由 S6 的进程结构事实产生）')
    }

    $literals = @([regex]::Matches($ExecutorText, [string]$Baseline.LiteralExitPattern.Value) |
        ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object -Unique)

    foreach ($code in $literals) {
        if ($DeclaredExitCodes -notcontains $code) {
            $v.Add(("[EC2] 执行体常量退出码 {0} 未在契约 ExitCodes 声明" -f $code))
        }
    }
    foreach ($code in @($DeclaredExitCodes)) {
        if ($code -ne 0 -and $literals -notcontains $code) {
            $v.Add(("[EC3] 契约声明退出码 {0} 在执行体中无常量退出点（悬空声明）" -f $code))
        }
    }
    if ($ExecutorText -notmatch [regex]::Escape([string]$Baseline.WaitAnchor.Value)) {
        $v.Add(("[EC4] 执行体缺生命周期锚点 '{0}'" -f [string]$Baseline.WaitAnchor.Value))
    }
    if ($ExecutorText -notmatch [regex]::Escape([string]$Baseline.ProcessExitAnchor.Value)) {
        $v.Add(("[EC4] 执行体未以进程退出码返回（期望 '{0}'）" -f [string]$Baseline.ProcessExitAnchor.Value))
    }

    return [string[]]$v.ToArray()
}

function Test-LaunchTraceContract {
    <#
    .SYNOPSIS
        trace 契约判定（单实现；门禁 Check-LaunchTrace 与自测 T5 共用）。
    .DESCRIPTION
        判据载体 = 契约 Trace 表 × 执行体锚点标记（结构事实）；实跑部分只在门禁里（本函数不执行任何东西）。
        Baseline 必带 TraceContractAnchors。
    .OUTPUTS
        string[]（空 = 合格）。编号 TR1–TR3 属本判据自身。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$ExecutorText,
        [Parameter(Mandatory = $true)]$Contract,
        [Parameter(Mandatory = $true)]$Baseline,
        [string]$ContractFileName = ''
    )

    $v = [System.Collections.Generic.List[string]]::new()
    $label = if ([string]::IsNullOrWhiteSpace($ContractFileName)) { '契约' } else { $ContractFileName }

    $trace = $Contract['Trace']
    if ($trace -isnot [System.Collections.IDictionary]) {
        $v.Add(("[TR1] {0}: 未声明 Trace" -f $label))
    }
    else {
        if ([string]::IsNullOrWhiteSpace([string]$trace['Dir'])) { $v.Add(("[TR1] {0}: Trace.Dir 缺省" -f $label)) }
        if ([int]$trace['KeepDays'] -le 0) { $v.Add(("[TR1] {0}: Trace.KeepDays 须 > 0（只增不丢）" -f $label)) }
        foreach ($stream in @('stdout', 'stderr')) {
            if (@($trace['Tee']) -notcontains $stream) {
                $v.Add(("[TR1] {0}: Trace.Tee 缺 '{1}'（原文保留）" -f $label, $stream))
            }
        }
    }

    foreach ($anchor in @($Baseline.TraceContractAnchors.Value)) {
        if ([string]::IsNullOrWhiteSpace([string]$anchor)) { continue }
        if ($ExecutorText -notmatch [regex]::Escape([string]$anchor)) {
            $v.Add(("[TR2] 执行体缺 trace 锚点 '{0}'" -f [string]$anchor))
        }
    }

    return [string[]]$v.ToArray()
}

Export-ModuleMember -Function @(
    'Get-LaunchRepoRoot',
    'Get-LaunchEntryRoot',
    'Get-LaunchContractDir',
    'Get-LaunchContractPath',
    'Get-LaunchContractList',
    'Import-LaunchContract',
    'Get-LaunchContractHash',
    'Get-LaunchIncludedEntries',
    'Get-LaunchContractEntry',
    'Test-LaunchContract',
    'Test-LaunchExitCodeContract',
    'Test-LaunchTraceContract'
)

