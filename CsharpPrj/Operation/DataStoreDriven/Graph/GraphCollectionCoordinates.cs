using System;
using System.Collections.Generic;
using System.Linq;

namespace Operation.DataStoreDriven.Graph;

/// <summary>图库三类集合的**实际名**（含组合根前缀；未装配/缺集合为 null）。</summary>
public sealed record GraphCollectionNames(string? Endpoints, string? References, string? Relations)
{
    /// <summary>集合坐标前缀（<c>{集合}:</c>；仅非空集合）。</summary>
    public IReadOnlyList<string> Prefixes
        => new[] { Endpoints, References, Relations }
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(static name => name + GraphCollectionCoordinates.Separator)
            .ToArray();
}

/// <summary>
/// 图库集合坐标的**唯一解析原语**：集合名 → 三类实际名；<c>{集合}:{真键}</c> → 集合 + 真键。
/// <para>纪律：集合名与顺序只在协调器（组合根前缀）；禁在行端口/表读端口/UI 各写一套后缀匹配。</para>
/// </summary>
public static class GraphCollectionCoordinates
{
    /// <summary>集合坐标分隔符（写身份 <c>{集合}:{真主键}</c>）。</summary>
    public const string Separator = ":";

    /// <summary>按集合名后缀解析三类实际名（一次遍历；同名多命中取最长者，防前缀家族误配）。</summary>
    public static GraphCollectionNames Resolve(IReadOnlyList<string> collections)
    {
        ArgumentNullException.ThrowIfNull(collections);
        static string? Pick(IReadOnlyList<string> names, string suffix)
            => names
                .Where(name => !string.IsNullOrWhiteSpace(name) && name.EndsWith(suffix, StringComparison.Ordinal))
                .OrderByDescending(static name => name.Length)
                .FirstOrDefault();

        return new GraphCollectionNames(
            Pick(collections, "endpoints"),
            Pick(collections, "references"),
            Pick(collections, "relations"));
    }

    /// <summary>
    /// 切分写身份：优先按**实际集合名**最长前缀剥掉集合坐标；未命中 ⇒ 集合为 null、真键 = 原文（裸主键）。
    /// </summary>
    public static (string? Collection, string RawKey) Split(IReadOnlyList<string> collections, string key)
    {
        ArgumentNullException.ThrowIfNull(collections);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        foreach (var name in collections.OrderByDescending(static n => n.Length))
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var prefix = name + Separator;
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                return (name, key.Substring(prefix.Length));
        }

        return (null, key);
    }
}
