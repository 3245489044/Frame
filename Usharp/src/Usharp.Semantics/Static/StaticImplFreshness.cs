using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Usharp.Semantics;

/// <summary>
/// 实现面事实的**新鲜度校验**（框架里唯一允许读磁盘的判据前置）。
/// <para>
/// 为什么必须有这一层：<c>functions.facts.json</c> 是外部产物，靠人手动重抽。没有这一层时，
/// 「改了实现代码忘了重抽」会拿旧事实给出绿灯 —— 这是最难发现的失败模式（静默假绿）。
/// 因此校验的对象不是「代码对不对」，而是「判据读的是不是当前代码」。
/// </para>
/// <para>
/// 判定三项，任一命中即报（US1027）：① 已入事实的源文件内容哈希变了；② 源文件已不存在；
/// ③ 源码根下有源文件**不在事实里**（新函数没被抽 ⇒ 判据对它完全瞎）。
/// 文件发现口径与抽取器逐字一致（<c>*.cs</c>，排除 <c>obj/</c>、<c>bin/</c>），否则会互相误报。
/// </para>
/// </summary>
internal static class StaticImplFreshness
{
    /// <summary>返回 null = 新鲜（或不可判：无源清单 / 旧版事实）；返回非空 = 过期说明（须报出）。</summary>
    public static string? Check(StaticImplFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        // 无源清单（旧版事实）：新鲜度不可判。此处不静默「通过」，而是由调用方在事实装载期
        // 提示重抽；判据本身不乱猜（不能把「没清单」当成「一致」）。
        if (facts.Sources.Count == 0) return null;

        var root = facts.SourceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return $"事实声明了源码根但不可访问：'{root}'，无法重算源哈希（判据可能读的不是当前代码）";

        var current = Discover(root);
        var changed = new List<string>();
        var removed = new List<string>();
        var added = new List<string>();
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in facts.Sources)
        {
            declared.Add(source.File);
            if (!current.TryGetValue(source.File, out var hash))
            {
                removed.Add(source.File);
                continue;
            }

            if (!string.Equals(hash, source.Hash, StringComparison.OrdinalIgnoreCase)) changed.Add(source.File);
        }

        foreach (var file in current.Keys)
            if (!declared.Contains(file)) added.Add(file);

        if (changed.Count == 0 && removed.Count == 0 && added.Count == 0) return null;

        var parts = new List<string>();
        if (changed.Count > 0) parts.Add($"{changed.Count} 个源文件内容已变（示例 {Sample(changed)}）");
        if (added.Count > 0) parts.Add($"{added.Count} 个源文件不在事实里（示例 {Sample(added)}，新函数的判据完全缺失）");
        if (removed.Count > 0) parts.Add($"{removed.Count} 个事实登记的源文件已不存在（示例 {Sample(removed)}）");

        return $"实现面事实已过期（{facts.SourcePath}）：{string.Join("；", parts)} ⇒ 须重抽 functions.facts.json";
    }

    private static string Sample(IReadOnlyList<string> items)
        => string.Join(", ", items.Take(3)) + (items.Count > 3 ? "…" : string.Empty);

    /// <summary>与抽取器同一口径：<c>*.cs</c> 递归，排除 <c>obj/</c> 与 <c>bin/</c>，键 = 相对根的正斜杠路径。</summary>
    private static Dictionary<string, string> Discover(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (IsGenerated(path)) continue;
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            map[relative] = Hash(File.ReadAllText(path));
        }

        return map;
    }

    private static bool IsGenerated(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
           || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>内容哈希口径（与 <c>Usharp.Facts</c> 抽取器一致）：SHA-256(UTF8 文本) 前 16 位小写十六进制。</summary>
    private static string Hash(string text)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(digest).ToLowerInvariant()[..16];
    }
}
