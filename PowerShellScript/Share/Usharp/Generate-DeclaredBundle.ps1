<#
.SYNOPSIS
    DeclaredBundle 冻结产物生成器（G1）—— 声明面单点编译 → 三份 JSON（+ manifest gzip 嵌入副本）。

.DESCRIPTION
    唯一编译点 = Usharp.Adapters.Declarations.DeclaredBundleBuilder（经 Usharp.Bundle 工具调用）。
    两种用法：
      · -OutDir <dir>                      ：三份 JSON + declared-manifest.json.gz 写入该目录（重生成提交产物用）。
      · -OutFile <file> -Kind <k>          ：只导出指定一份 JSON（供 Check-GeneratedArtifactsDrift 复算比对）。
    Kind：manifest（declared-manifest.json）/ roundspec（round-spec.generated.json）/ schema（reference-schema.generated.json）/
          keyspace / commands / ui（ui-declaration.generated.json，专用闭包）/ compute（compute.manifest.json，[Compute] 闭包）/
          refs（logical-refs.generated.json，引用快照；转 Generate-ReferenceSnapshot.ps1 采集）。

.PARAMETER ConfigRoot
    声明配置根（含 nodes / workflows 子目录；仓库相对或绝对）。缺省 ⇒ 由 Frame\Declarations\declaration-roots.json 的 root=agent-config 解析（禁硬编码配置路径）。

.PARAMETER OutDir
    产物输出目录（三份）。

.PARAMETER OutFile
    单份产物输出文件路径。

.PARAMETER Kind
    单份产物种类（与 -OutFile 联用）。

.EXAMPLE
    .\Generate-DeclaredBundle.ps1 -OutDir <outDir>
    .\Generate-DeclaredBundle.ps1 -ConfigRoot <rootDir> -OutDir <outDir>
#>
[CmdletBinding()]
param(
    [string]$ConfigRoot = '',
    [string]$OutDir = '',
    [string]$OutFile = '',
    [ValidateSet('manifest', 'roundspec', 'schema', 'keyspace', 'commands', 'ui', 'compute', 'types', 'refs', 'interpretation')][string]$Kind = 'manifest'
)

$ErrorActionPreference = 'Stop'

# 仓库根：本脚本位于 Frame\PowerShellScript\Share\Usharp → 上溯四级。
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path

# 缺省配置根 = 根清单独源（Frame\Declarations\declaration-roots.json 的 root=agent-config）。
if ([string]::IsNullOrWhiteSpace($ConfigRoot)) {
    $rootsPath = Join-Path $root 'Frame\Declarations\declaration-roots.json'
    if (-not (Test-Path -LiteralPath $rootsPath)) {
        Write-Error "未指定 -ConfigRoot 且根清单缺失：$rootsPath"
        exit 2
    }
    $rootsDoc = Get-Content -LiteralPath $rootsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $configEntry = @($rootsDoc.roots | Where-Object { [string]$_.id -eq 'agent-config' }) | Select-Object -First 1
    if ($null -eq $configEntry) {
        Write-Error "根清单缺少 root=agent-config（$rootsPath）"
        exit 2
    }
    $ConfigRoot = [string]$configEntry.path
}

# 工具程序集（须先构建 Frame\Usharp\src\Usharp.Bundle）。
$toolDll = Join-Path $root 'Frame\Usharp\BuildOutput\Debug\Usharp.Bundle.dll'
if (-not (Test-Path -LiteralPath $toolDll)) {
    Write-Error "Usharp.Bundle 未构建：$toolDll（先构建 Frame\Usharp\src\Usharp.Bundle\Usharp.Bundle.csproj）"
    exit 2
}

# ConfigRoot 归一为绝对路径（正斜杠规范形：消除相对/绝对/反斜杠三形态造成冻结产物路径不一致）。
$configAbs = if ([System.IO.Path]::IsPathRooted($ConfigRoot)) { $ConfigRoot } else { Join-Path $root $ConfigRoot }
$configAbs = ([System.IO.Path]::GetFullPath($configAbs)).Replace('\', '/')

$fileName = switch ($Kind) {
    'manifest'  { 'declared-manifest.json' }
    'roundspec' { 'round-spec.generated.json' }
    'schema'    { 'reference-schema.generated.json' }
    'keyspace'  { 'agent.keyspace.generated.json' }
    'commands'  { 'ui-commands.generated.json' }
    'ui'        { 'ui-declaration.generated.json' }
    'compute'   { 'compute.manifest.json' }
    'types'     { 'agent-types.generated.json' }
    'refs'      { 'logical-refs.generated.json' }
    'interpretation' { 'context-interpretation.generated.json' }
}

# 引用快照走专用采集器（声明面 body= → 身份/位置/摘要；判据内核在 C#，本件只采集）。
if ($OutFile -and $Kind -eq 'refs') {
    $refsOut = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $root $OutFile }
    & (Join-Path $PSScriptRoot 'Generate-ReferenceSnapshot.ps1') -ConfigRoot $configAbs -OutFile $refsOut
    exit $LASTEXITCODE
}

# UI 声明走专用闭包（只产 ui-declaration；不并入主 bundle）。
if ($OutFile -and $Kind -eq 'ui') {
    $uiOut = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $root $OutFile }
    & dotnet $toolDll ui $configAbs $uiOut
    exit $LASTEXITCODE
}

# 计算清单走专用闭包（显式装载计算包；不并入主 bundle 的编译包集）。
if ($OutFile -and $Kind -eq 'compute') {
    $computeOut = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $root $OutFile }
    & dotnet $toolDll compute $configAbs $computeOut
    exit $LASTEXITCODE
}

# 类型目录走专用闭包（types/ 目录；三件套不合格 ⇒ 不产出）。
if ($OutFile -and $Kind -eq 'types') {
    $typesOut = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $root $OutFile }
    & dotnet $toolDll types $configAbs $typesOut
    exit $LASTEXITCODE
}

# 帧解释产物走专用子命令（唯一发射器 = UsharpInterpretationEmitter；本件只转发）。
if ($OutFile -and $Kind -eq 'interpretation') {
    $interpretationOut = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $root $OutFile }
    & dotnet $toolDll interpretation $configAbs $interpretationOut
    exit $LASTEXITCODE
}

if ($OutDir) {
    $outAbs = if ([System.IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir }
    & dotnet $toolDll $configAbs $outAbs
    $rc = $LASTEXITCODE
    # keyspace / commands 的权威副本在 Config\keyspaces 与 Config\commands（由单Kind导出维护）；
    # -OutDir 的落点是「冻结产物目录」，不得再生成第二副本（SINGLE-1）。
    if ($rc -eq 0) {
        foreach ($dupName in @('agent.keyspace.generated.json', 'ui-commands.generated.json')) {
            $dupPath = Join-Path $outAbs $dupName
            if (Test-Path -LiteralPath $dupPath) { Remove-Item -LiteralPath $dupPath -Force }
        }
    }
    exit $rc
}

if ($OutFile) {
    $tempDir = Join-Path ([IO.Path]::GetTempPath()) ('declared-bundle-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    try {
        & dotnet $toolDll $configAbs $tempDir | Out-Null
        $rc = if ($null -eq $LASTEXITCODE) { 0 } else { $LASTEXITCODE }
        if ($rc -ne 0) { exit $rc }
        Copy-Item -LiteralPath (Join-Path $tempDir $fileName) -Destination $OutFile -Force
    } finally {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 0
}

Write-Error '须指定 -OutDir 或 -OutFile'
exit 2
