#requires -Version 5.1
<#
.SYNOPSIS
    引用快照生成器（logical-refs-v1）—— 声明面 → 冻结产物（身份 + 期望位置 + 内容摘要）。

.DESCRIPTION
    输入：
      · 布局真源 = <ConfigRoot>\reference-layout.json（role/root/dirs/pattern/declared）
      · 声明面   = <ConfigRoot>\prompt\skills.ushar（[Skill] 的 body= 引用）
    输出：logical-refs.generated.json（schema 哨兵 logical-refs-v1；条目按 kind,slug 升序 ⇒ 复算逐字等价）。

    边界：
      · 本脚本只采集，不判据（判据 = C# ReferenceReconciler / PS Check-LogicalRefDrift，码表单源 Semantics\reference_drift_codes.json）。
      · 只遍历 declared=true 的角色；code-module 等大面角色仅供诊断扫描，不进快照。
      · 不写生成物以外任何文件（自动更新走 Invoke-DataRef -DataRefMode apply）。

.PARAMETER ConfigRoot
    声明配置根（含 reference-layout.json 与 prompt\skills.ushar）。

.PARAMETER OutFile
    输出文件（logical-refs.generated.json）。

.EXAMPLE
    .\Generate-ReferenceSnapshot.ps1 -ConfigRoot 'Projects\Plug\Agent\Config' -OutFile 'Projects\Plug\Agent\Config\generated\logical-refs.generated.json'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ConfigRoot,
    [Parameter(Mandatory = $true)][string]$OutFile
)

$ErrorActionPreference = 'Stop'

# 仓库根：本脚本位于 Frame\PowerShellScript\Share\Usharp → 上溯四级。
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$configAbs = if ([System.IO.Path]::IsPathRooted($ConfigRoot)) { $ConfigRoot } else { Join-Path $root $ConfigRoot }
$outAbs = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $root $OutFile }

$layoutPath = Join-Path $configAbs 'reference-layout.json'
if (-not (Test-Path -LiteralPath $layoutPath)) {
    Write-Error "引用布局真源缺失：$layoutPath（禁静默空布局）"
    exit 2
}

$layout = Get-Content -LiteralPath $layoutPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ([string]$layout.schema -ne 'reference-layout-v1') {
    Write-Error "引用布局 schema 非法：'$($layout.schema)'（期望 reference-layout-v1）"
    exit 2
}

$skillsDecl = Join-Path $configAbs 'prompt\skills.ushar'
if (-not (Test-Path -LiteralPath $skillsDecl)) {
    Write-Error "技能声明面缺失：$skillsDecl（快照无标的）"
    exit 2
}

function Get-Sha256Lower([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-RelForBody([object]$Role, [string]$BodyRel) {
    # body= 相对 root 的父目录（root='..' ⇒ Config 的父目录），与 TC6 providerRoot 同口径。
    return $BodyRel.Replace('\\', '/')
}

$entries = [System.Collections.Generic.List[object]]::new()
$declaredRoles = @($layout.roots | Where-Object { $_.declared -eq $true })

foreach ($role in $declaredRoles) {
    $providerRoot = [System.IO.Path]::GetFullPath((Join-Path $configAbs ([string]$role.root)))
    if ([string]$role.role -ne 'skill-body') {
        Write-Error "未实现的已声明角色：'$($role.role)'（快照生成器只支持 skill-body；新增角色须先实现采集）"
        exit 2
    }

    foreach ($line in [System.IO.File]::ReadAllLines($skillsDecl)) {
        if ($line -notmatch '^\[Skill\]\s+([^:]+):\s*(.*)$') { continue }
        $slug = $Matches[1].Trim()
        $tail = $Matches[2]
        if ($tail -notmatch '(?:^|\|)\s*body=([^\s|]+)') { continue }

        $rel = Get-RelForBody $role $Matches[1]
        $full = Join-Path $providerRoot ($rel.Replace('/', '\'))
        $digest = if (Test-Path -LiteralPath $full) { Get-Sha256Lower $full } else { $null }
        $segments = $rel.Split('/')
        $rootName = if ($segments.Count -gt 0) { $segments[0] } else { [string]$role.role }

        $entries.Add([ordered]@{
                kind   = [string]$role.kind
                slug   = $slug
                root   = $rootName
                rel    = $rel
                digest = $digest
            })
    }
}

$sorted = @($entries | Sort-Object -Property @{ Expression = { $_.kind } }, @{ Expression = { $_.slug } })
$payload = [ordered]@{
    schema            = 'logical-refs-v1'
    sourceFingerprint = (Get-Sha256Lower $skillsDecl)
    entries           = $sorted
}

$outDir = Split-Path -Parent $outAbs
if ($outDir -and -not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
$json = $payload | ConvertTo-Json -Depth 8
[System.IO.File]::WriteAllText($outAbs, $json, [System.Text.UTF8Encoding]::new($false))

Write-Output ("logical-refs: entries={0} declaredRoles={1} out={2}" -f $sorted.Count, $declaredRoles.Count, $outAbs)
exit 0
