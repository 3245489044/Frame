<#
.SYNOPSIS
    声明常量生成器（G2）—— 从冻结产物 manifest 生成 C# 常量视图（GeneratedDeclaredContracts.g.cs）。

.DESCRIPTION
    真源 = Config\**\*.ushar（经 DeclaredBundleBuilder 单点编译 → declared-manifest.json）。
    本器把 manifest 的 functions / flowIds / ports 展开为 C# 常量视图，供编译期引用与手抄漂移检测；
    生成物禁手改（新鲜度由 Check-GeneratedArtifactsDrift 兜底）。

.PARAMETER Manifest
    declared-manifest.json 路径（仓库相对或绝对）。

.PARAMETER OutFile
    输出 .cs 路径（缺省 = Agent.Contract\WorkflowFunction\GeneratedDeclaredContracts.g.cs）。
#>
[CmdletBinding()]
param(
    [string]$Manifest = 'Projects\Plug\Agent\src\Agent.Core\Runtime\Declared\declared-manifest.json',
    [string]$OutFile = ''
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path

$manifestAbs = if ([System.IO.Path]::IsPathRooted($Manifest)) { $Manifest } else { Join-Path $root $Manifest }
if (-not (Test-Path -LiteralPath $manifestAbs)) { Write-Error "manifest 缺失：$manifestAbs"; exit 2 }

if (-not $OutFile) { $OutFile = Join-Path $root 'Projects\Plug\Agent\src\Agent.Contract\WorkflowFunction\GeneratedDeclaredContracts.g.cs' }

$m = Get-Content -LiteralPath $manifestAbs -Raw -Encoding UTF8 | ConvertFrom-Json

function Format-ValueArray([string[]]$Values) {
    # 数组项：共享值 → 池引用；独占值 → 字面量（与常量类同一取值规则）。
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($value in $Values) {
        $lines.Add(('            {0},' -f (Format-ValueExpr $value)))
    }
    return ($lines -join "`r`n")
}

$fn = @($m.functions)
$flowIds = @($m.flows | ForEach-Object { $_.flowId } | Sort-Object -Unique)
$ports = @(@($m.ports.inports) + @($m.ports.outports) | Sort-Object -Unique)

function ConvertTo-MemberName([string]$raw) {
    $name = $raw.Replace('.', '__').Replace('-', '_')
    $name = [regex]::Replace($name, '[^A-Za-z0-9_]', '_')
    if ($name -match '^[0-9]') { $name = 'F_' + $name }
    return $name
}

function Get-RefMemberNames([string[]]$Values, [string]$ClassName) {
    # 归一化碰撞即 fail-fast（禁「后来者追加 _」式静默改名：新增声明会改写已发布成员名）。
    $seen = New-Object System.Collections.Specialized.OrderedDictionary
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($value in $Values) {
        $name = ConvertTo-MemberName $value
        if ($seen.Contains($name)) {
            throw ("[GD-C1] {0}: 归一化碰撞 —— '{1}' 与 '{2}' 同为成员名 '{3}'（禁静默改名）" -f $ClassName, $seen[$name], $value, $name)
        }
        $seen[$name] = $value
        $names.Add($name)
    }
    return $names
}

function Format-ConstRefs([string[]]$Values, [string]$ClassName) {
    $names = Get-RefMemberNames -Values $Values -ClassName $ClassName
    $lines = New-Object System.Collections.Generic.List[string]
    for ($i = 0; $i -lt $Values.Count; $i++) {
        $lines.Add(('        public const string {0} = {1};' -f $names[$i], (Format-ValueExpr $Values[$i])))
    }
    return ($lines -join "`r`n")
}

function Format-RefArray([string[]]$Values, [string]$ClassName, [string]$OwnerClass) {
    # 集合视图引用常量（单一字面量写面：字面量只留在 *Refs 类，数组不再复写一份）。
    $names = Get-RefMemberNames -Values $Values -ClassName $ClassName
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($name in $names) {
        $lines.Add(('            {0}.{1},' -f $OwnerClass, $name))
    }
    return ($lines -join "`r`n")
}

# ---- 标识符 / 字面量工具 ----
$csKeywords = @(
    'abstract', 'as', 'base', 'bool', 'break', 'byte', 'case', 'catch', 'char', 'checked', 'class', 'const',
    'continue', 'decimal', 'default', 'delegate', 'do', 'double', 'else', 'enum', 'event', 'explicit', 'extern',
    'false', 'finally', 'fixed', 'float', 'for', 'foreach', 'goto', 'if', 'implicit', 'in', 'int', 'interface',
    'internal', 'is', 'lock', 'long', 'namespace', 'new', 'null', 'object', 'operator', 'out', 'override',
    'params', 'private', 'protected', 'public', 'readonly', 'ref', 'return', 'sbyte', 'sealed', 'short',
    'sizeof', 'stackalloc', 'static', 'string', 'struct', 'switch', 'this', 'throw', 'true', 'try', 'typeof',
    'uint', 'ulong', 'unchecked', 'unsafe', 'ushort', 'using', 'virtual', 'void', 'volatile', 'while')

function ConvertTo-CSharpIdentifier([string]$Raw, [string]$What) {
    if ($Raw -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') {
        throw ("[GD-C2] {0}: '{1}' 不是合法 C# 标识符（生成器不可表达）" -f $What, $Raw)
    }
    if ($csKeywords -contains $Raw) { return '@' + $Raw }
    return $Raw
}

function ConvertTo-CSharpLiteral([string]$Raw) {
    return '"' + $Raw.Replace('\', '\\').Replace('"', '\"') + '"'
}

# ---- [Space] 词表预处理（表示层去重，不改声明语义）----
$vocabulary = @($m.vocabulary)
$spaceIds = New-Object System.Collections.Specialized.OrderedDictionary
foreach ($space in $vocabulary) {
    $name = [string]$space.space
    $id = ConvertTo-CSharpIdentifier -Raw $name -What 'space 名'
    if ($spaceIds.Contains($id)) { throw ("[GD-C2] space 名重复：'{0}'" -f $name) }
    $spaceIds[$name] = $id
}

$tokenList = New-Object System.Collections.Generic.List[string]
$tokenSeen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
foreach ($space in $vocabulary) {
    foreach ($key in @($space.keys)) {
        $key = [string]$key
        if ($tokenSeen.Add($key)) { $tokenList.Add($key) }
    }
}
$tokenList.Sort([System.StringComparer]::Ordinal)
$tokenIds = [System.Collections.Generic.Dictionary[string, string]]::new([System.StringComparer]::Ordinal)
foreach ($token in $tokenList) {
    $tokenIds[$token] = ConvertTo-CSharpIdentifier -Raw $token -What 'token'
}

$listIndexBySig = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
$distinctLists = New-Object System.Collections.Generic.List[object]
$spaceListIndex = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
foreach ($space in $vocabulary) {
    $keys = @($space.keys | ForEach-Object { [string]$_ })
    $sig = $keys -join [char]1
    if (-not $listIndexBySig.ContainsKey($sig)) {
        $listIndexBySig[$sig] = $distinctLists.Count
        $distinctLists.Add($keys)
    }
    $spaceListIndex[[string]$space.space] = $listIndexBySig[$sig]
}

# ---- 跨域共享字面量池：一个值只允许一处字面量写点 ----
# 域内独占值 → 留在各域常量类；跨域共享值（出现域数 >= 2）→ 入 GeneratedDeclaredLiterals，各域引用池。
$domainValues = [ordered]@{
    'FunctionRefs' = $fn
    'FlowRefs'     = $flowIds
    'Ports'        = $ports
    'SpaceNames'   = @($vocabulary | ForEach-Object { [string]$_.space })
    'Tokens'       = $tokenList
}
$domainCount = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
foreach ($dv in $domainValues.Values) {
    foreach ($v in $dv) {
        $v = [string]$v
        if ($domainCount.ContainsKey($v)) { $domainCount[$v] = $domainCount[$v] + 1 } else { $domainCount[$v] = 1 }
    }
}
$sharedList = New-Object System.Collections.Generic.List[string]
foreach ($k in $domainCount.Keys) { if ($domainCount[$k] -ge 2) { $sharedList.Add($k) } }
$sharedList.Sort([System.StringComparer]::Ordinal)

$poolIds = [System.Collections.Generic.Dictionary[string, string]]::new([System.StringComparer]::Ordinal)
$poolIdSeen = [System.Collections.Generic.Dictionary[string, string]]::new([System.StringComparer]::Ordinal)
foreach ($value in $sharedList) {
    $id = ConvertTo-CSharpIdentifier -Raw $value -What 'pool 成员'
    if ($poolIdSeen.ContainsKey($id)) {
        throw ("[GD-C3] 池标识符碰撞：'{0}' 与 '{1}' 同为 '{2}'（生成器不可表达）" -f $poolIdSeen[$id], $value, $id)
    }
    $poolIdSeen[$id] = $value
    $poolIds[$value] = $id
}

function Format-ValueExpr([string]$Value) {
    # 共享值 → 池引用；独占值 → 字面量。
    if ($poolIds.ContainsKey($Value)) { return 'GeneratedDeclaredLiterals.' + $poolIds[$Value] }
    return (ConvertTo-CSharpLiteral $Value)
}

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine('// <auto-generated/>')
[void]$sb.AppendLine('// 此文件由 Generate-DeclaredConstants.ps1 从 declared-manifest.json 生成，禁止手工编辑。')
[void]$sb.AppendLine('// 真源 = Config\**\*.ushar（经 DeclaredBundleBuilder 单点编译）。')
[void]$sb.AppendLine('namespace Agent.Contract.WorkflowFunction')
[void]$sb.AppendLine('{')
[void]$sb.AppendLine('    /// <summary>冻结声明的编译期常量视图（G2）：fn 集 / 流号集 / 端口集（从产物生成，登记手抄漂移）。</summary>')
[void]$sb.AppendLine('    public static class GeneratedDeclaredContracts')
[void]$sb.AppendLine('    {')
[void]$sb.AppendLine('        /// <summary>源指纹（declared-manifest 的 SourceFingerprint）。</summary>')
[void]$sb.AppendLine('        public const string SourceFingerprint = "' + $m.fingerprint + '";')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>全部 [Node] fn= 集（manifest.functions）。</summary>')
[void]$sb.AppendLine('        public static readonly string[] Functions =')
[void]$sb.AppendLine('        {')
[void]$sb.AppendLine((Format-RefArray -Values $fn -ClassName 'GeneratedDeclaredFunctionRefs' -OwnerClass 'GeneratedDeclaredFunctionRefs'))
[void]$sb.AppendLine('        };')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>全部 [Flow] 流号集（manifest.flows[].flowId）。</summary>')
[void]$sb.AppendLine('        public static readonly string[] FlowIds =')
[void]$sb.AppendLine('        {')
[void]$sb.AppendLine((Format-RefArray -Values $flowIds -ClassName 'GeneratedDeclaredFlowRefs' -OwnerClass 'GeneratedDeclaredFlowRefs'))
[void]$sb.AppendLine('        };')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>全部端口键集（inports ∪ outports）。</summary>')
[void]$sb.AppendLine('        public static readonly string[] Ports =')
[void]$sb.AppendLine('        {')
[void]$sb.AppendLine((Format-ValueArray $ports))
[void]$sb.AppendLine('        };')
[void]$sb.AppendLine('    }')
[void]$sb.AppendLine('')

# ---- 跨域共享字面量池（G1）：一个值一处字面量写点；域内独占值仍在各域常量类 ----
[void]$sb.AppendLine('    /// <summary>跨域共享字面量池（一个值一处字面量写点；域内独占值仍在各域常量类）。</summary>')
[void]$sb.AppendLine('    internal static class GeneratedDeclaredLiterals')
[void]$sb.AppendLine('    {')
foreach ($value in $sharedList) {
    [void]$sb.AppendLine(('        public const string {0} = {1};' -f $poolIds[$value], (ConvertTo-CSharpLiteral $value)))
}
[void]$sb.AppendLine('    }')
[void]$sb.AppendLine('')

# ---- 流号 / fn 引用常量：从 manifest 生成，避免 State/Workflows 手抄字符串 ----
[void]$sb.AppendLine('    /// <summary>[Flow] 流号编译期引用（成员名 = flowId 中 . → __、- → _ 归一）。</summary>')
[void]$sb.AppendLine('    public static class GeneratedDeclaredFlowRefs')
[void]$sb.AppendLine('    {')
[void]$sb.AppendLine((Format-ConstRefs -Values $flowIds -ClassName 'GeneratedDeclaredFlowRefs'))
[void]$sb.AppendLine('    }')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('    /// <summary>[Node] fn= 编译期引用（成员名 = fn 中 . → __、- → _ 归一）。</summary>')
[void]$sb.AppendLine('    public static class GeneratedDeclaredFunctionRefs')
[void]$sb.AppendLine('    {')
[void]$sb.AppendLine((Format-ConstRefs -Values $fn -ClassName 'GeneratedDeclaredFunctionRefs'))
[void]$sb.AppendLine('    }')
[void]$sb.AppendLine('')

# ---- [Space] 词表段渲染（预处理见上；本段只按既有顺序渲染）----

[void]$sb.AppendLine('    /// <summary>[Space] 词表视图（键 = 声明面 space 名，逐字；值 = 声明键序）。</summary>')
[void]$sb.AppendLine('    public static class GeneratedDeclaredVocabulary')
[void]$sb.AppendLine('    {')
[void]$sb.AppendLine('        /// <summary>词表空间名常量（= 声明面 space 名，逐字；调用 Get 时经此传参）。</summary>')
[void]$sb.AppendLine('        public static class SpaceNames')
[void]$sb.AppendLine('        {')
foreach ($space in $vocabulary) {
    $name = [string]$space.space
    [void]$sb.AppendLine(('            public const string {0} = {1};' -f $spaceIds[$name], (Format-ValueExpr $name)))
}
[void]$sb.AppendLine('        }')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>词表 token 池（去重视图；禁在声明面合并 [Space]）。</summary>')
[void]$sb.AppendLine('        private static class Tokens')
[void]$sb.AppendLine('        {')
foreach ($token in $tokenList) {
    [void]$sb.AppendLine(('            public const string {0} = {1};' -f $tokenIds[$token], (Format-ValueExpr $token)))
}
[void]$sb.AppendLine('        }')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>去重后的键集实例（内容相同者共享同一数组）。</summary>')
for ($i = 0; $i -lt $distinctLists.Count; $i++) {
    $refs = @($distinctLists[$i] | ForEach-Object { 'Tokens.' + $tokenIds[$_] }) -join ', '
    [void]$sb.AppendLine(('        private static readonly string[] _keys{0} = new string[] {{ {1} }};' -f $i, $refs))
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>全部词表空间（Ordinal 字典；未声明空间不在表内）。</summary>')
[void]$sb.AppendLine('        public static readonly System.Collections.Generic.IReadOnlyDictionary<string, System.Collections.Generic.IReadOnlyList<string>> Spaces =')
[void]$sb.AppendLine('            new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlyList<string>>(System.StringComparer.Ordinal)')
[void]$sb.AppendLine('            {')
foreach ($space in $vocabulary) {
    $name = [string]$space.space
    [void]$sb.AppendLine(('                [SpaceNames.{0}] = _keys{1},' -f $spaceIds[$name], $spaceListIndex[$name]))
}
[void]$sb.AppendLine('            };')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('        /// <summary>取某词表的键集（未声明 ⇒ 空集；调用方自行判「未声明 ≠ 空词表」）。</summary>')
[void]$sb.AppendLine('        public static System.Collections.Generic.IReadOnlyList<string> Get(string space)')
[void]$sb.AppendLine('            => space is not null && Spaces.TryGetValue(space, out var keys) ? keys : System.Array.Empty<string>();')
[void]$sb.AppendLine('    }')
[void]$sb.AppendLine('}')

$dir = Split-Path $OutFile -Parent
if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
[System.IO.File]::WriteAllText($OutFile, $sb.ToString(), $utf8NoBom)
Write-Host ("[OK] 已生成 GeneratedDeclaredContracts：fn={0} flowIds={1} ports={2}" -f $fn.Count, $flowIds.Count, $ports.Count) -ForegroundColor Green
Write-Host ("  写出: {0}" -f $OutFile) -ForegroundColor Green
exit 0
