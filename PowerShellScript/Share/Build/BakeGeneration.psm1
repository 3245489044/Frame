#requires -Version 5.1
<#
.SYNOPSIS
    跨仓产物代际判据（单一实现）——回答「本仓产物还是在同一代上游烘焙产物上构建的吗」。

.DESCRIPTION
    缺陷类（2026-11-15 实测）：Frame 侧类型迁移 + 重新烘焙后，Projects 侧产物仍停在旧代；
    启动器判「新鲜」直接复用 ⇒ 运行期 `TypeLoadException: Could not load type ...`。
    既有判据看不到这条边：BuildGate 的 A/B/C 只比「提交态 / 工作树态 / 关键件存在」，
    EffectiveFace 只比「生效面 == 构建产物」，均不含「消费者 ↔ 上游烘焙产物」。

    本模块把这条边做成**结构事实**，两种证据、一个谓词：
      ① 代际时钟（generation，低成本）：`csharp-bake.manifest.json` 是为上游烘焙产物出具的
         自述记录（name|dllUtc）；构建成功时把当时的**摘要**写入构建账本（receipt）。
         判定 = 当前摘要 vs 账本摘要。载体是两处**已记录值**的比对，不读产物 mtime。
      ② 契约旁车（contract，内容指纹）：消费者构建时由 BC-2 写出 `<asm>.contract.json`
         （deps{ path, sha256 }）；判定 = 记录的 sha256 vs 当前文件内容。载体 = 内容指纹。
      任一证据判「变了」⇒ Stale；两处证据都不可得 ⇒ Unrecorded（⊥，禁按陈旧处理）。

    调用方（分工固定）：
      - 启动门（Test-BuildGate.ps1）：只用 ①（启动关键路径，不能哈希上百个 dll）。
      - 验证门（Check-EffectiveFace.ps1）：用 ① + ②（跑得少，取更强证据）。

.NOTES
    权威：«axioms:Strategy.SingleImplementation»（同一事实单一实现）
          «axioms:AX.StateSnapshot»（同一快照 ⇒ 同一结论）
          «theorems:TH.TH-18@deriv»（产物未对齐 ⇒ 验证结论不成立）
#>

$ErrorActionPreference = 'Stop'

function Get-BakeSha256Text {
    param([Parameter(Mandatory = $true)][string]$Text)

    $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
    return [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}

function Get-BakedAssemblyNames {
    <#
    .SYNOPSIS
        读取烘焙轨具名程序集清单（单一真源 = CsharpBakeRefs.props 的 ① 段）。
    .DESCRIPTION
        兼容两种形态：`<CsharpBakedAssembly Include="A;B" />`（清单形态，现行）
        与 `<Reference Include="A" />`（历史形态）。解析不到 ⇒ 返回空集（调用方自行判 ⊥）。
    #>
    param([Parameter(Mandatory = $true)][string]$PropsPath)

    if (-not (Test-Path -LiteralPath $PropsPath)) { return @() }

    $names = [System.Collections.Generic.List[string]]::new()
    foreach ($m in @(Select-String -LiteralPath $PropsPath -Pattern '<CsharpBakedAssembly\s+Include="([^"]+)"')) {
        foreach ($n in ($m.Matches[0].Groups[1].Value -split ';')) {
            $t = $n.Trim()
            if ($t) { $names.Add($t) }
        }
    }
    if ($names.Count -eq 0) {
        foreach ($m in @(Select-String -LiteralPath $PropsPath -Pattern '<Reference\s+Include="([A-Za-z0-9_.]+)"')) {
            $names.Add($m.Matches[0].Groups[1].Value)
        }
    }
    return @($names | Select-Object -Unique)
}

function Get-BakeManifestInfo {
    <#
    .SYNOPSIS
        读取上游烘焙 manifest（csharp-bake.manifest.json）；缺失/不可解析 ⇒ $null。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug'
    )

    $path = Join-Path $RepoRoot ("Frame\CsharpPrj\BuildOutput\{0}\csharp-bake.manifest.json" -f $Configuration)
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { $doc = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { return $null }
    if ($null -eq $doc -or $null -eq $doc.entries) { return $null }
    return [pscustomobject]@{
        Path         = $path
        GeneratedUtc = [string]$doc.generatedUtc
        EntryCount   = @($doc.entries).Count
        Entries      = @($doc.entries)
    }
}

function Get-BakeGenerationDigest {
    <#
    .SYNOPSIS
        上游烘焙代际摘要 —— 只覆盖「具名清单内程序集」的 name|dllUtc 集合。
    .DESCRIPTION
        载体 = manifest 自述记录（两条记录值的摘要），不读产物 mtime。
        具名清单为空 ⇒ 退回全量 entries（保守：宁可多判换代）。
        摘要为空（manifest 缺失 / 无可比条目）⇒ 判据不可得（⊥），调用方不得当成「陈旧」。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [string[]]$Names = @()
    )

    $manifest = Get-BakeManifestInfo -RepoRoot $RepoRoot -Configuration $Configuration
    if ($null -eq $manifest) {
        return [pscustomobject]@{ Digest = ''; ManifestPath = ''; EntryCount = 0; Covered = @() }
    }

    $entries = if ($Names.Count -gt 0) {
        @($manifest.Entries | Where-Object { $Names -contains [string]$_.name })
    } else {
        @($manifest.Entries)
    }
    $lines = @($entries | ForEach-Object { '{0}|{1}' -f ([string]$_.name), ([string]$_.dllUtc) } | Sort-Object)
    $digest = if ($lines.Count -eq 0) { '' } else { Get-BakeSha256Text -Text ($lines -join "`n") }
    $map = [ordered]@{}
    foreach ($e in $entries) { $map[[string]$e.name] = [string]$e.dllUtc }

    return [pscustomobject]@{
        Digest       = $digest
        ManifestPath = $manifest.Path
        EntryCount   = $lines.Count
        Covered      = @($entries | ForEach-Object { [string]$_.name })
        Map          = $map
    }
}

function Get-BakeConsumerSpecs {
    <#
    .SYNOPSIS
        消费仓清单（启动关键件 = 判定标的；只列与启动链有关的两仓）。
    .DESCRIPTION
        路径相对仓库根；新增消费仓 = 此处加一行（唯一清单点）。
    #>
    param([string]$Configuration = 'Debug')

    return @(
        [pscustomobject]@{
            Name         = 'FileDriven'
            Root         = 'Projects\FileDriven'
            KeyArtifacts = @(
                ("BuildOutput\{0}\FileDriven.Execution.dll" -f $Configuration),
                ("BuildOutput\{0}\FileDriven.Launcher.exe" -f $Configuration)
            )
        },
        [pscustomobject]@{
            Name         = 'Agent'
            Root         = 'Projects\Plug\Agent'
            KeyArtifacts = @(
                ("BuildOutput\{0}\Agent.Launcher.dll" -f $Configuration),
                ("BuildOutput\{0}\Agent.Ui.dll" -f $Configuration),
                ("BuildOutput\{0}\Agent.Core.dll" -f $Configuration)
            )
        }
    )
}

function Get-ContractDrift {
    <#
    .SYNOPSIS
        契约旁车漂移（内容指纹）：只判「具名烘焙程序集」的依赖，避免哈希系统/第三方引用。
    .DESCRIPTION
        旁车缺失 ⇒ 该件不参与判定（⊥）。返回空列表表示无漂移。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$ArtifactPath,
        [string[]]$AssemblyNames = @()
    )

    $drift = [System.Collections.Generic.List[string]]::new()
    $sidecar = [IO.Path]::ChangeExtension($ArtifactPath, '.contract.json')
    if (-not (Test-Path -LiteralPath $sidecar)) { return @($drift) }

    try { $doc = Get-Content -LiteralPath $sidecar -Raw | ConvertFrom-Json } catch { return @($drift) }
    if ($null -eq $doc -or $null -eq $doc.deps) { return @($drift) }

    foreach ($p in @($doc.deps.PSObject.Properties)) {
        $name = [string]$p.Name
        if ($AssemblyNames.Count -gt 0 -and $AssemblyNames -notcontains $name) { continue }
        $dep = $p.Value
        $depPath = [string]$dep.path
        $recorded = [string]$dep.sha256
        if ([string]::IsNullOrWhiteSpace($recorded)) { continue }
        $current = ''
        if (Test-Path -LiteralPath $depPath) {
            try { $current = (Get-FileHash -LiteralPath $depPath -Algorithm SHA256).Hash.ToLowerInvariant() } catch { $current = '' }
        }
        if ($current -ne $recorded) { $drift.Add(('{0}<-{1}' -f [IO.Path]::GetFileName($ArtifactPath), $name)) }
    }
    return @($drift)
}

function Test-BakeConsumerFreshness {
    <#
    .SYNOPSIS
        消费仓产物代际判据（唯一谓词）。
    .PARAMETER Evidence
        generation（默认）= 只比账本摘要（低成本，启动门用）；
        both             = 摘要 + 契约旁车（验证门用）。
    .OUTPUTS
        每个消费仓一行：State ∈ {Fresh, Stale, Unrecorded, Absent}
          Fresh      = 可得证据都说「同代」
          Stale      = 任一证据说「变了」（Reason 给具体形态）
          Unrecorded = 证据不可得（⊥；禁当成陈旧）
          Absent     = 该仓没有关键产物（未构建过；不参与判定）
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug',
        [object]$Receipt = $null,
        [string[]]$Consumers = @(),
        [ValidateSet('generation', 'both')][string]$Evidence = 'generation'
    )

    $propsPath = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\CsharpBakeRefs.props'
    $assemblyNames = @(Get-BakedAssemblyNames -PropsPath $propsPath)
    $generation = Get-BakeGenerationDigest -RepoRoot $RepoRoot -Configuration $Configuration -Names $assemblyNames

    $recordedDigest = ''
    $recordedEntries = $null
    if ($null -ne $Receipt) {
        $gen = @($Receipt.PSObject.Properties | Where-Object { $_.Name -eq 'generation' })
        if ($gen.Count -gt 0) {
            $recordedDigest = [string]$gen[0].Value.digest
            $ent = @($gen[0].Value.PSObject.Properties | Where-Object { $_.Name -eq 'entries' })
            if ($ent.Count -gt 0) { $recordedEntries = $ent[0].Value }
        }
    }

    $specs = @(Get-BakeConsumerSpecs -Configuration $Configuration |
        Where-Object { $Consumers.Count -eq 0 -or $Consumers -contains $_.Name })

    $rows = foreach ($spec in $specs) {
        $artifacts = @($spec.KeyArtifacts | ForEach-Object { Join-Path $RepoRoot ($spec.Root + '\' + $_) })
        $present = @($artifacts | Where-Object { Test-Path -LiteralPath $_ })
        if ($present.Count -eq 0) {
            [pscustomobject]@{ Name = $spec.Name; Root = $spec.Root; State = 'Absent'; Reason = 'no-artifacts'; Evidence = @() }
            continue
        }

        if ($Evidence -eq 'both') {
            $drift = [System.Collections.Generic.List[string]]::new()
            foreach ($a in $present) {
                foreach ($d in @(Get-ContractDrift -ArtifactPath $a -AssemblyNames $assemblyNames)) { $drift.Add($d) }
            }
            if ($drift.Count -gt 0) {
                [pscustomobject]@{
                    Name = $spec.Name; Root = $spec.Root; State = 'Stale'; Reason = 'contract-drift'
                    Evidence = @($drift | Select-Object -First 5)
                }
                continue
            }
        }

        if ([string]::IsNullOrWhiteSpace($recordedDigest) -or [string]::IsNullOrWhiteSpace($generation.Digest)) {
            [pscustomobject]@{ Name = $spec.Name; Root = $spec.Root; State = 'Unrecorded'; Reason = 'no-generation-record'; Evidence = @() }
            continue
        }

        if ($recordedDigest -ne $generation.Digest) {
            # 证据 = 「哪些程序集换了代」：有账本条目表则精确列出，否则退回覆盖清单前若干项。
            $changed = [System.Collections.Generic.List[string]]::new()
            if ($null -ne $recordedEntries) {
                # 账本条目表可能是 JSON 反序列化后的 PSObject，也可能是内存里的 IDictionary（两者同一语义）
                $recordedMap = @{}
                if ($recordedEntries -is [System.Collections.IDictionary]) {
                    foreach ($k in $recordedEntries.Keys) { $recordedMap[[string]$k] = [string]$recordedEntries[$k] }
                } else {
                    foreach ($p in @($recordedEntries.PSObject.Properties)) { $recordedMap[$p.Name] = [string]$p.Value }
                }
                $seen = @{}
                foreach ($k in @($recordedMap.Keys)) {
                    $seen[$k] = $true
                    $cur = [string]$generation.Map[$k]
                    if ([string]::IsNullOrEmpty($cur) -or $cur -ne $recordedMap[$k]) { $changed.Add($k) }
                }
                foreach ($k in @($generation.Map.Keys)) {
                    if (-not $seen.ContainsKey($k)) { $changed.Add($k) }
                }
            }
            if ($changed.Count -eq 0) { $changed.AddRange(@($generation.Covered | Select-Object -First 5)) }
            [pscustomobject]@{
                Name = $spec.Name; Root = $spec.Root; State = 'Stale'; Reason = 'upstream-generation-newer'
                Evidence = @($changed | Select-Object -First 8)
            }
            continue
        }

        [pscustomobject]@{ Name = $spec.Name; Root = $spec.Root; State = 'Fresh'; Reason = 'aligned'; Evidence = @() }
    }

    return @($rows)
}

function Get-BakeGenerationReceipt {
    <#
    .SYNOPSIS
        构造构建账本里的 generation 段（唯一写入口：调用方 = Test-BuildGate -UpdateStamp）。
    #>
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [string]$Configuration = 'Debug'
    )

    $propsPath = Join-Path $RepoRoot 'Projects\BuildFramework\Graph\props\CsharpBakeRefs.props'
    $assemblyNames = @(Get-BakedAssemblyNames -PropsPath $propsPath)
    $generation = Get-BakeGenerationDigest -RepoRoot $RepoRoot -Configuration $Configuration -Names $assemblyNames
    return [ordered]@{
        digest        = $generation.Digest
        manifestPath  = $generation.ManifestPath
        assemblyCount = $generation.EntryCount
        capturedAt    = (Get-Date).ToString('o')
        configuration = $Configuration
        # 逐程序集代际表（name → dllUtc，取自 manifest 自述记录）：供「哪几件换了代」精确取证
        entries       = $generation.Map
    }
}

Export-ModuleMember -Function Get-BakedAssemblyNames, Get-BakeManifestInfo, Get-BakeGenerationDigest,
    Get-BakeConsumerSpecs, Get-ContractDrift, Test-BakeConsumerFreshness, Get-BakeGenerationReceipt

