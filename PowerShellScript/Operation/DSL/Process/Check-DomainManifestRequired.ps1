#requires -Version 5.1
<#
.SYNOPSIS
    域函数库清单显式声明门禁（DomainManifestRequired）—— required 必须是清单里的结构事实。

.DESCRIPTION
    判据载体 = 清单 JSON 结构（不含执行者叙述）：
      D1 每个 Projects/**/function-libraries.domain.json 的 libraries[] 条目必须含布尔 required 键；
      D2 required 未声明 ⇒ 装载器按 defaultRequired=false 处理 ⇒ 域库失败退化为灰态（缺陷 A-1）。
    实测口径：`required 缺键条目数 = 0`；正对照：扫描到的域清单数 ≥ 1（面坍缩 ⇒ 假绿）。

    权威：axioms:AX.NoSilentOutlet · formula:Gate.ExitGate
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Check,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..\..')).Path
}

function Get-Violations {
    param([string]$BasePath)

    $violations = New-Object System.Collections.Generic.List[string]
    $manifestCount = 0

    $files = @(Get-ChildItem -LiteralPath (Join-Path $BasePath 'Projects') -Filter 'function-libraries.domain.json' -File -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(obj|bin|BuildOutput|_deprecated|Runtime)\\' })

    foreach ($file in $files) {
        $manifestCount++
        try {
            $json = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        }
        catch {
            $violations.Add("unparseable:$($file.FullName)")
            continue
        }

        if ($null -eq $json.libraries) { continue }

        foreach ($lib in @($json.libraries)) {
            $name = [string]$lib.name
            $hasRequired = $null -ne $lib.PSObject.Properties['required'] -and $lib.required -is [bool]
            if (-not $hasRequired) {
                $violations.Add("required-missing:${name}@$($file.FullName)")
            }
        }
    }

    return [pscustomobject]@{
        ManifestCount = $manifestCount
        Violations    = @($violations)
    }
}

if ($SelfTest) {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("dmr-selftest-" + [guid]::NewGuid().ToString('N'))
    $projDir = Join-Path $tmp 'Projects\Fixture'
    New-Item -ItemType Directory -Path $projDir -Force | Out-Null

    # 负对照：缺 required 键 ⇒ 必须判红
    Set-Content -LiteralPath (Join-Path $projDir 'function-libraries.domain.json') -Encoding UTF8 -Value @'
{ "libraries": [ { "name": "BadLib", "type": "X.Y, X", "enabled": true } ] }
'@
    $bad = Get-Violations -BasePath $tmp
    $badDetected = @($bad.Violations).Count -eq 1

    # 正对照：显式 required ⇒ 必须不判红
    Set-Content -LiteralPath (Join-Path $projDir 'function-libraries.domain.json') -Encoding UTF8 -Value @'
{ "libraries": [ { "name": "GoodLib", "type": "X.Y, X", "enabled": true, "required": true } ] }
'@
    $good = Get-Violations -BasePath $tmp
    $goodClean = @($good.Violations).Count -eq 0
    $surfaceOk = $good.ManifestCount -ge 1

    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue

    if ($badDetected -and $goodClean -and $surfaceOk) {
        Write-Host '[DomainManifestRequired] SelfTest PASS（负对照判红 1 条 / 正对照 0 条 / 扫描面 >=1）'
        exit 0
    }

    Write-Host "[DomainManifestRequired] SelfTest FAIL（负对照命中=$badDetected / 正对照干净=$goodClean / 扫描面=$($good.ManifestCount)）"
    exit 1
}

$result = Get-Violations -BasePath $Root
Write-Host "[DomainManifestRequired] 域清单=$($result.ManifestCount) 违规=$(@($result.Violations).Count)"

if ($result.ManifestCount -eq 0) {
    Write-Host '[DomainManifestRequired] 红：扫描面坍缩（未扫到任何域清单）⇒ 判据不可判'
    exit 1
}

foreach ($v in @($result.Violations)) { Write-Host "[DomainManifestRequired] 违规: $v" }

if ($Check -and @($result.Violations).Count -gt 0) { exit 1 }
exit 0
