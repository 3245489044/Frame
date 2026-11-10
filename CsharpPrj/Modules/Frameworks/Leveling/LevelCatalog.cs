#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Modules.Leveling;

/// <summary>路径归类结果：级别 + 命中的规则 + 载体来源；未命中时 <see cref="Level"/> 为 <c>null</c>。</summary>
/// <param name="Path">归一化后的文件路径（<c>/</c> 分隔）。</param>
/// <param name="Level">判定级别；<c>null</c> = 未定级或声明冲突。</param>
/// <param name="RuleId">胜出规则 id；未命中为 <c>null</c>。</param>
/// <param name="Origin">规则的载体来源（声明文件 / 外部登记表键）。</param>
/// <param name="ConflictingRuleIds">同特异度且级别不同的规则集合（非空 ⇒ 声明冲突）。</param>
public sealed record LevelResolution(
    string Path,
    Level? Level,
    string? RuleId,
    string? Origin,
    IReadOnlyList<string>? ConflictingRuleIds = null);

/// <summary>
/// 不可变级别快照（装配期构建、运行期只读）。
/// <para>
/// 回答四问：<see cref="LevelOf"/>（属哪级）、<see cref="Resolve"/>（依据哪条规则）、
/// <see cref="ReferenceChecker"/>（引用是否越级）、<see cref="LevelGuard"/>（调用/状态是否越权）。
/// </para>
/// <para>
/// **未定级即报错**：<see cref="LevelOf"/> 抛 <see cref="LevelingViolationException"/>，
/// <see cref="Scan"/> 产出 <c>G-001</c>；绝不静默归入 <see cref="Level.Other"/>。
/// </para>
/// </summary>
public sealed class LevelCatalog
{
    private readonly RuleBinding[] _rules;

    private LevelCatalog(LevelSpec spec, LevelRule[] rules)
    {
        Spec = spec;
        Policy = spec.EffectivePolicy;
        _rules = rules
            .Select(rule => new RuleBinding(
                rule,
                CanonicalOrNull(rule.Directory),
                CanonicalOrNull(rule.Glob)))
            .ToArray();

        string? CanonicalOrNull(string? target)
            => string.IsNullOrWhiteSpace(target) ? null : LevelPath.Canonical(target!, spec.Root);
    }

    /// <summary>构建所用声明（保留来源，便于审计）。</summary>
    public LevelSpec Spec { get; }

    /// <summary>生效许可策略。</summary>
    public LevelPolicy Policy { get; }

    /// <summary>构建快照；声明非法 ⇒ 抛（不返回半可用对象）。</summary>
    public static LevelCatalog Build(LevelSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var issues = LevelSpecValidator.Validate(spec);
        if (issues.Count > 0)
        {
            throw new LevelingViolationException(issues, "分级声明不可用：\n" + string.Join("\n", issues.Select(static v => v.ToString())));
        }

        return new LevelCatalog(spec, spec.Rules.ToArray());
    }

    /// <summary>非抛式构建（门禁/诊断用）；失败时 <paramref name="catalog"/> 为 <c>null</c>。</summary>
    public static bool TryBuild(LevelSpec spec, out LevelCatalog? catalog, out IReadOnlyList<LevelingViolation> issues)
    {
        issues = LevelSpecValidator.Validate(spec);
        if (issues.Count > 0)
        {
            catalog = null;
            return false;
        }

        catalog = new LevelCatalog(spec, spec.Rules.ToArray());
        return true;
    }

    /// <summary>解析文件级别（纯函数，不碰文件系统）。</summary>
    public LevelResolution Resolve(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var path = LevelPath.Canonical(filePath, Spec.Root);
        LevelRule? best = null;
        var bestScore = -1;
        var ties = new List<LevelRule>();

        foreach (var binding in _rules)
        {
            if (!LevelPath.MatchesBinding(binding.Directory, binding.Glob, path, out var score))
            {
                continue;
            }

            if (score > bestScore)
            {
                best = binding.Rule;
                bestScore = score;
                ties.Clear();
                ties.Add(binding.Rule);
            }
            else if (score == bestScore)
            {
                ties.Add(binding.Rule);
            }
        }

        if (best is null)
        {
            return new LevelResolution(path, null, null, null);
        }

        if (ties.Select(static r => r.Level).Distinct().Count() > 1)
        {
            return new LevelResolution(
                path,
                null,
                null,
                null,
                ties.Select(static r => r.Id).ToArray());
        }

        return new LevelResolution(path, best.Level, best.Id, best.Origin);
    }

    /// <summary>取级别；未定级/声明冲突 ⇒ 抛（fail-closed，无默认级别）。</summary>
    public Level LevelOf(string filePath)
    {
        var resolution = Resolve(filePath);
        if (resolution.Level is null)
        {
            throw new LevelingViolationException(CreateUnclassifiedViolation(resolution));
        }

        return resolution.Level.Value;
    }

    /// <summary>尝试取级别；未定级返回 <c>false</c>（不抛）。</summary>
    public bool TryLevelOf(string filePath, out Level level)
    {
        var resolution = Resolve(filePath);
        level = resolution.Level ?? default;
        return resolution.Level is not null;
    }

    /// <summary>未定级/冲突的违规对象（供门禁与守卫复用同一文案与码）。</summary>
    public LevelingViolation CreateUnclassifiedViolation(LevelResolution resolution, int line = 0)
    {
        ArgumentNullException.ThrowIfNull(resolution);

        if (resolution.ConflictingRuleIds is { Count: > 1 })
        {
            return new LevelingViolation(
                LevelingCodes.DeclarationConflict,
                LevelingViolationKind.DeclarationConflict,
                LevelingSeverity.Error,
                string.Join(" | ", resolution.ConflictingRuleIds),
                resolution.Path,
                line,
                $"同一文件被多条同特异度规则判成不同级别：{string.Join(", ", resolution.ConflictingRuleIds)}");
        }

        return new LevelingViolation(
            LevelingCodes.UnclassifiedFile,
            LevelingViolationKind.UnclassifiedFile,
            LevelingSeverity.Error,
            "(unclassified)",
            resolution.Path,
            line,
            "文件未命中任何级别声明；新增文件夹必须显式定级（禁静默归入 other）");
    }

    /// <summary>扫描给定文件集合，返回全部未定级/冲突违规。</summary>
    public IReadOnlyList<LevelingViolation> Scan(IEnumerable<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var violations = new List<LevelingViolation>();
        foreach (var file in filePaths)
        {
            var resolution = Resolve(file);
            if (resolution.Level is null)
            {
                violations.Add(CreateUnclassifiedViolation(resolution));
            }
        }

        return violations;
    }

    /// <summary>扫描目录下的源码文件（默认 <c>*.cs</c>，跳过 bin/obj/.git 等）。</summary>
    public IReadOnlyList<LevelingViolation> ScanDirectory(
        string rootDirectory,
        string searchPattern = "*.cs",
        IReadOnlyCollection<string>? excludedSegments = null)
        => Scan(LevelScanner.EnumerateFiles(rootDirectory, searchPattern, excludedSegments));

    /// <summary>
    /// 检查声明指向的目录是否仍然存在（规则腐烂检测，门禁期调用）。
    /// <para>目录不存在 ⇒ <c>G-011</c> Error；目录存在但无源码 ⇒ <c>G-011</c> Warning。
    /// glob 规则不做存在性断言（无法静态还原其目录集）。</para>
    /// </summary>
    /// <param name="rootDirectory">基准目录；缺省用 <see cref="LevelSpec.Root"/>。</param>
    public IReadOnlyList<LevelingViolation> ScanDeclarationTargets(string? rootDirectory = null)
    {
        var root = string.IsNullOrWhiteSpace(rootDirectory)
            ? Spec.Root
            : rootDirectory!;
        root = Path.GetFullPath(root);

        var violations = new List<LevelingViolation>();
        foreach (var binding in _rules)
        {
            var rule = binding.Rule;
            if (string.IsNullOrWhiteSpace(rule.Directory))
            {
                continue;
            }

            var path = Path.IsPathRooted(rule.Directory)
                ? Path.GetFullPath(rule.Directory!)
                : Path.GetFullPath(rule.Directory!, root);

            if (!Directory.Exists(path))
            {
                violations.Add(new LevelingViolation(
                    LevelingCodes.DeclarationTargetMissing,
                    LevelingViolationKind.DeclarationTargetMissing,
                    LevelingSeverity.Error,
                    rule.Id,
                    path,
                    0,
                    $"声明目录不存在：'{rule.Target}'（载体：{rule.Origin ?? "声明"}；规则腐烂或拼写错误）",
                    rule.Level));
                continue;
            }

            if (!Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories).Any())
            {
                violations.Add(new LevelingViolation(
                    LevelingCodes.DeclarationTargetMissing,
                    LevelingViolationKind.DeclarationTargetMissing,
                    LevelingSeverity.Warning,
                    rule.Id,
                    path,
                    0,
                    $"声明目录存在但无任何 .cs 源码：'{rule.Target}'（空目录规则）",
                    rule.Level));
            }
        }

        return violations;
    }

    private sealed record RuleBinding(LevelRule Rule, string? Directory, string? Glob);
}

/// <summary>路径归一化与匹配（目录前缀 / 段 glob）。</summary>
internal static class LevelPath
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string Normalize(string path)
    {
        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.Contains("//", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        }

        return normalized.StartsWith("./", StringComparison.Ordinal) ? normalized[2..] : normalized;
    }

    /// <summary>
    /// 把路径重定基到声明 Root：Root 内的绝对路径 → Root 相对路径；Root 外/相对路径保持原样。
    /// 这样"门禁扫出的绝对路径"与"声明里的相对规则"同口径。
    /// </summary>
    public static string Canonical(string path, string root)
    {
        if (!Path.IsPathRooted(path))
        {
            return Normalize(path);
        }

        var full = Path.GetFullPath(path);
        var normalizedRoot = Path.GetFullPath(root);
        var relative = Path.GetRelativePath(normalizedRoot, full);
        var isOutside = relative == ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || relative.StartsWith("..\\", StringComparison.Ordinal)
            || Path.IsPathRooted(relative);

        return isOutside ? Normalize(full) : Normalize(relative);
    }

    /// <summary>把模式重定基到 Root（保留通配符；不做 Path.GetFullPath，避免 Windows 对 <c>*</c> 的校验）。</summary>
    public static string CanonicalPattern(string pattern, string root)
    {
        var normalized = Normalize(pattern);
        if (!Path.IsPathRooted(pattern))
        {
            return normalized;
        }

        var prefix = Normalize(Path.GetFullPath(root)).TrimEnd('/') + "/";
        return normalized.StartsWith(prefix, Comparison)
            ? normalized[prefix.Length..]
            : normalized;
    }

    public static bool MatchesBinding(string? directory, string? glob, string normalizedPath, out int score)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            var dir = directory!.TrimEnd('/');
            var isUnder = normalizedPath.Equals(dir, Comparison)
                || normalizedPath.StartsWith(dir + "/", Comparison);
            score = isUnder ? LiteralCount(dir) : -1;
            return isUnder;
        }

        var pattern = glob!;
        var isMatch = MatchSegments(
            normalizedPath.Split('/'),
            0,
            pattern.Split('/'),
            0);
        score = isMatch ? LiteralCount(pattern) : -1;
        return isMatch;
    }

    /// <summary>
    /// 按路径模式匹配（豁免等使用）：无 <c>*</c>/<c>?</c> = 目录段前缀；含通配符 = 段 glob。
    /// </summary>
    public static bool MatchesPattern(string path, string pattern)
    {
        var normalized = Normalize(path);
        var normalizedPattern = Normalize(pattern);
        if (normalizedPattern.IndexOfAny(new[] { '*', '?' }) < 0)
        {
            var dir = normalizedPattern.TrimEnd('/');
            return normalized.Equals(dir, Comparison)
                || normalized.StartsWith(dir + "/", Comparison);
        }

        return MatchSegments(normalized.Split('/'), 0, normalizedPattern.Split('/'), 0);
    }

    private static int LiteralCount(string pattern)
    {
        var count = 0;
        foreach (var ch in pattern)
        {
            if (ch is not ('*' or '?' or '/'))
            {
                count++;
            }
        }

        return count;
    }

    private static bool MatchSegments(string[] path, int pathIndex, string[] pattern, int patternIndex)
    {
        if (patternIndex == pattern.Length)
        {
            return pathIndex == path.Length;
        }

        var segment = pattern[patternIndex];
        if (segment == "**")
        {
            if (patternIndex == pattern.Length - 1)
            {
                return true;
            }

            for (var skip = pathIndex; skip <= path.Length; skip++)
            {
                if (MatchSegments(path, skip, pattern, patternIndex + 1))
                {
                    return true;
                }
            }

            return false;
        }

        if (pathIndex >= path.Length || !MatchSegment(path[pathIndex], segment))
        {
            return false;
        }

        return MatchSegments(path, pathIndex + 1, pattern, patternIndex + 1);
    }

    private static bool MatchSegment(string text, string pattern)
    {
        var textIndex = 0;
        var patternIndex = 0;
        var starIndex = -1;
        var starTextIndex = -1;

        while (textIndex < text.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?' || EqualsChar(pattern[patternIndex], text[textIndex])))
            {
                textIndex++;
                patternIndex++;
                continue;
            }

            if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                starTextIndex = textIndex;
                continue;
            }

            if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                textIndex = ++starTextIndex;
                continue;
            }

            return false;
        }

        while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private static bool EqualsChar(char left, char right)
        => Comparison == StringComparison.OrdinalIgnoreCase
            ? char.ToUpperInvariant(left) == char.ToUpperInvariant(right)
            : left == right;
}

/// <summary>源码文件枚举（门禁用；跳过构建产物目录）。</summary>
public static class LevelScanner
{
    private static readonly string[] DefaultExcluded = { "bin", "obj", ".git", ".vs", "node_modules" };

    /// <summary>递归枚举文件；<paramref name="excludedSegments"/> 为空时使用默认排除集。</summary>
    public static IReadOnlyList<string> EnumerateFiles(
        string rootDirectory,
        string searchPattern = "*.cs",
        IReadOnlyCollection<string>? excludedSegments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        if (!Directory.Exists(rootDirectory))
        {
            throw new DirectoryNotFoundException($"扫描根目录不存在：{rootDirectory}");
        }

        var excluded = new HashSet<string>(
            excludedSegments ?? DefaultExcluded,
            StringComparer.OrdinalIgnoreCase);

        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(rootDirectory, searchPattern, SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(rootDirectory, file).Replace('\\', '/');
            if (relative.Split('/').Any(excluded.Contains))
            {
                continue;
            }

            files.Add(file);
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }
}
