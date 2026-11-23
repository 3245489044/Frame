#requires -Version 5.1
<#
.SYNOPSIS
    引用对账命令（invoke-dataref）—— scan（只读）/ apply（受控写）/ manual（人工项清单）。

.DESCRIPTION
    三模式（相位不可逆；scan 属诊断期，apply 属编辑期受控写）：
      scan   : 只读；委托门禁 Check-LogicalRefDrift.ps1 做四分类裁决并渲染（0 写 0 裁决）。
      apply  : 只改**输入面**（skills.ushar，仅 -AutoRegister）并重跑生成器刷新快照；**禁**直接改生成物。
               -DryRun = 预演（0 写）；出现删除项（声明有→快照无）⇒ 拒绝自动并转人工（删除不可逆）。
      manual : 只列人工项（RD1/RD5 + 排除自动通道的结构理由 cite/excl）；非交互环境拒绝交互确认。

    写入口（A5）：本命令不写数据库、不写生成物本体；账本 = Data\Tests\ref-reconcile\ledger-<yyyyMMdd>.jsonl（追加、只增）。

.PARAMETER DataRefMode
    scan / apply / manual（缺省 scan）。

.PARAMETER DryRun
    apply 预演：计算变更计划但不写任何文件。

.PARAMETER AutoRegister
    apply 时允许对「物理有、声明无」的技能追加登记（C3；只追加，不覆盖既有；元数据按路径派生）。

.PARAMETER Manual
    apply 时对删除项逐条确认（CI 中禁用）。
#>
[CmdletBinding()]
param(
    [ValidateSet('scan', 'apply', 'manual')][string]$DataRefMode = 'scan',
    [string]$ConfigRoot = 'Projects\Plug\Agent\Config',
    [switch]$DryRun,
    [switch]$AutoRegister,
    [switch]$Manual,
    [switch]$ShowDetail
)

$ErrorActionPreference = 'Stop'

# 仓库超根：同时含 Frame\ 与 Projects\ 的目录（子模块 .git 不可作哨兵）。
$root = $PSScriptRoot
while ($root -and -not ((Test-Path -LiteralPath (Join-Path $root 'Frame')) -and (Test-Path -LiteralPath (Join-Path $root 'Projects')))) {
    $root = Split-Path -Parent $root
}
if (-not $root) { Write-Error '仓库超根定位失败（未命中同时含 Frame\ 与 Projects\ 的目录）'; exit 2 }

$configAbs = if ([System.IO.Path]::IsPathRooted($ConfigRoot)) { $ConfigRoot } else { Join-Path $root $ConfigRoot }
$snapshotAbs = Join-Path $configAbs 'generated\logical-refs.generated.json'
$genScript = Join-Path $root 'Frame\PowerShellScript\Share\Usharp\Generate-DeclaredBundle.ps1'
$gateScript = Join-Path $root 'Environment\CentralTest\Tools\Gate\Agent\Declaration\Check-LogicalRefDrift.ps1'
$skillsDecl = Join-Path $configAbs 'prompt\skills.ushar'
$ledgerDir = Join-Path $root 'Data\Tests\ref-reconcile'
$ledgerFile = Join-Path $ledgerDir ("ledger-{0}.jsonl" -f (Get-Date -Format 'yyyyMMdd'))

function Write-RefLedger([object[]]$Entries) {
    if ($null -eq $Entries -or @($Entries).Count -eq 0) { return }
    if (-not (Test-Path -LiteralPath $ledgerDir)) { New-Item -ItemType Directory -Path $ledgerDir -Force | Out-Null }
    $writer = [System.IO.StreamWriter]::new($ledgerFile, $true, [System.Text.UTF8Encoding]::new($false))
    try {
        foreach ($e in @($Entries)) { $writer.WriteLine(($e | ConvertTo-Json -Depth 6 -Compress)) }
    } finally { $writer.Dispose() }
}

function Read-SnapshotEntries([string]$Path) {
    $map = @{}
    if (-not (Test-Path -LiteralPath $Path)) { return $map }
    $json = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($e in @($json.entries)) {
        $map["$([string]$e.kind):$([string]$e.slug)"] = [pscustomobject]@{
            Kind   = [string]$e.kind
            Slug   = [string]$e.slug
            Rel    = ([string]$e.rel).Replace('\', '/')
            Digest = [string]$e.digest
        }
    }
    return $map
}

function Get-DeclaredSkillNames {
    $set = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    if (-not (Test-Path -LiteralPath $skillsDecl)) { return $set }
    foreach ($line in [System.IO.File]::ReadAllLines($skillsDecl)) {
        if ($line -match '^\[Skill\]\s+([^:]+):') { [void]$set.Add($Matches[1].Trim()) }
    }
    return $set
}

if ($DataRefMode -eq 'scan' -or $DataRefMode -eq 'manual') {
    if (-not (Test-Path -LiteralPath $gateScript)) { Write-Error "门禁脚本缺失：$gateScript"; exit 2 }
    & (Get-Process -Id $PID).Path -NoProfile -File $gateScript -ShowDetail
    $rc = $LASTEXITCODE
    if ($DataRefMode -eq 'manual') {
        Write-Host ''
        Write-Host '  人工项（RD1 删除/悬空 · RD5 撞键）必须人决定；自动通道已排除理由 = 身份/删除不可逆（A2/A4 不成立）。' -ForegroundColor Yellow
        Write-Host '  候选动作：恢复文件 / 改指向 / 删除声明 / 重命名 slug（逐条确认）。' -ForegroundColor DarkGray
        if (-not [Environment]::UserInteractive) {
            Write-Host '  [REFUSE] 非交互环境：禁用 -Manual 交互确认（请列出清单后由人执行）。' -ForegroundColor Yellow
            exit 3
        }
    }
    exit $rc
}

# ---- apply：先算计划（-DryRun 时零写）----
if (-not (Test-Path -LiteralPath $genScript)) { Write-Error "生成器缺失：$genScript"; exit 2 }

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('refs-' + [Guid]::NewGuid().ToString('N') + '.json')
try {
    & $genScript -ConfigRoot $configAbs -OutFile $temp -Kind refs | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Error '引用快照生成失败（不可继续 apply）'; exit 2 }

    $old = Read-SnapshotEntries $snapshotAbs
    $new = Read-SnapshotEntries $temp
    $changes = [System.Collections.Generic.List[object]]::new()

    foreach ($key in @($new.Keys)) {
        if (-not $old.ContainsKey($key)) {
            $changes.Add([pscustomobject]@{ RefId = $key; Action = 'add'; Before = $null; After = $new[$key].Rel; Change = 'NewlyDeclared' })
        } elseif (-not [string]::Equals([string]$old[$key].Rel, [string]$new[$key].Rel, [System.StringComparison]::Ordinal) `
                -or -not [string]::Equals([string]$old[$key].Digest, [string]$new[$key].Digest, [System.StringComparison]::OrdinalIgnoreCase)) {
            $changes.Add([pscustomobject]@{
                    RefId  = $key
                    Action = 'update'
                    Before = ($old[$key].Rel + '|' + $old[$key].Digest)
                    After  = ($new[$key].Rel + '|' + $new[$key].Digest)
                    Change = 'ContentChanged'
                })
        }
    }
    foreach ($key in @($old.Keys)) {
        if (-not $new.ContainsKey($key)) {
            $changes.Add([pscustomobject]@{ RefId = $key; Action = 'remove'; Before = $old[$key].Rel; After = $null; Change = 'RemovedOrRenamed' })
        }
    }

    $removals = @($changes | Where-Object { $_.Action -eq 'remove' })
    $adds = @($changes | Where-Object { $_.Action -eq 'add' })
    $updates = @($changes | Where-Object { $_.Action -eq 'update' })

    Write-Host ("  apply 计划：变更 {0} 条（新增 {1} / 更新 {2} / 删除 {3}）" -f $changes.Count, $adds.Count, $updates.Count, $removals.Count) -ForegroundColor Cyan
    if ($ShowDetail) {
        foreach ($c in $changes) { Write-Host ("   {0} {1} {2} → {3}" -f $c.Action, $c.RefId, $c.Before, $c.After) -ForegroundColor DarkGray }
    }

    if ($DryRun) {
        Write-Host '  [DryRun] 0 写（未改 skills.ushar / 未改生成物 / 未入账）' -ForegroundColor Green
        exit 0
    }

    if ($removals.Count -gt 0 -and -not $Manual) {
        Write-RefLedger @($removals | ForEach-Object { [ordered]@{ at = (Get-Date).ToString('O'); mode = 'apply'; admitted = $false; reason = 'removal-requires-manual'; refId = $_.RefId; before = $_.Before; after = $null; change = $_.Change } })
        Write-Host '  [REFUSE] 存在删除项（声明有→快照无）：删除不可逆，启用人工通道。' -ForegroundColor Yellow
        foreach ($r in $removals) { Write-Host ("   RD1 {0}（excl: A2 身份保持不成立 / A4 无跨语义不成立）" -f $r.RefId) -ForegroundColor Yellow }
        exit 3
    }

    # C3：只追加登记（不覆盖既有）；元数据按 body 路径派生（deterministic）。出现删除项时不触发（避免半写）。
    $autoRegistered = @()
    if ($AutoRegister -and $removals.Count -eq 0) {
        $declaredNames = Get-DeclaredSkillNames
        $providerRoot = [System.IO.Path]::GetFullPath((Join-Path $configAbs '..'))
        $skillsRoot = Join-Path $providerRoot 'skills'
        if (Test-Path -LiteralPath $skillsRoot) {
            $lines = [System.Collections.Generic.List[string]]::new()
            foreach ($file in @(Get-ChildItem -LiteralPath $skillsRoot -Recurse -File -Filter 'SKILL.md' -ErrorAction SilentlyContinue)) {
                if ([string]::Equals($file.DirectoryName, $skillsRoot, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
                $slug = $file.Directory.Name
                if ($declaredNames.Contains($slug)) { continue }
                $rel = [System.IO.Path]::GetRelativePath($providerRoot, $file.FullName).Replace('\', '/')
                $module = if ($rel -match '^skills/(l0|internal|mcp|rare)/') { $Matches[1] } else { 'internal' }
                $lines.Add("[Skill] ${slug}: module=${module} | kind=operation | trigger=${slug} | body=${rel}")
                $autoRegistered += $slug
            }
            if ($lines.Count -gt 0) {
                $existing = [System.IO.File]::ReadAllText($skillsDecl, [System.Text.Encoding]::UTF8)
                $nl = [Environment]::NewLine
                $suffix = if ($existing.EndsWith("`n")) { '' } else { $nl }
                $block = $suffix + $nl + '# 引用对账自动补登记（C3；只追加，不覆盖既有）' + $nl + ($lines -join $nl) + $nl
                [System.IO.File]::WriteAllText($skillsDecl, $existing + $block, [System.Text.UTF8Encoding]::new($false))
                Write-Host ("  [AutoRegister] 追加登记 {0} 条：{1}" -f $lines.Count, ($autoRegistered -join ', ')) -ForegroundColor Yellow

                & $genScript -ConfigRoot $configAbs -OutFile $temp -Kind refs | Out-Null
                if ($LASTEXITCODE -ne 0) { Write-Error '补登记后重生成失败（现场已改 skills.ushar，需人工复核）'; exit 2 }
                $new = Read-SnapshotEntries $temp
                foreach ($key in @($new.Keys)) {
                    if (-not $old.ContainsKey($key)) {
                        $changes.Add([pscustomobject]@{ RefId = $key; Action = 'add'; Before = $null; After = $new[$key].Rel; Change = 'NewlyDeclared' })
                    }
                }
            }
        }
    }

    # 生成物只由生成器产出：把采集结果落到权威位（禁手改产物）。
    $newJson = Get-Content -LiteralPath $temp -Raw -Encoding UTF8
    [System.IO.File]::WriteAllText($snapshotAbs, $newJson, [System.Text.UTF8Encoding]::new($false))

    Write-RefLedger @($changes | ForEach-Object {
            [ordered]@{
                at = (Get-Date).ToString('O'); mode = 'apply'; admitted = $true; reason = $_.Change
                refId = $_.RefId; before = $_.Before; after = $_.After; change = $_.Change
            }
        })
    Write-Host ("  apply 完成：变更 {0} 条 / 账本 → {1}" -f $changes.Count, $ledgerFile) -ForegroundColor Green
    exit 0
} finally {
    Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
}
