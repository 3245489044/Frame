#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling;

/// <summary>
/// 代码/状态/运行时的保护级别（闭集，仅三级）。
/// <para>数值即权限秩：<see cref="Core"/>=2 &gt; <see cref="SemiCore"/>=1 &gt; <see cref="Other"/>=0。</para>
/// <para>两条正交判据：</para>
/// <list type="bullet">
/// <item>引用方向：代码可依赖同级或更高级别（低级别依赖高级别），反向依赖默认拒绝；</item>
/// <item>调用权限：调用方秩必须 ≥ 被调用面要求秩（Core 专属能力只能被 Core 调用）。</item>
/// </list>
/// </summary>
public enum Level
{
    /// <summary>其他级：未受保护的普通业务代码。</summary>
    Other = 0,

    /// <summary>半核心级：受保护但允许被其他级依赖/调用。</summary>
    SemiCore = 1,

    /// <summary>核心级：最高保护，只允许同级调用；不得反向依赖低级别。</summary>
    Core = 2,
}

/// <summary>级别与文本的**唯一**互转（声明解析、诊断文案、门禁参数共用此口径）。</summary>
public static class LevelFacts
{
    /// <summary>全部级别（按秩从高到低）。</summary>
    public static IReadOnlyList<Level> All { get; } = new[] { Level.Core, Level.SemiCore, Level.Other };

    /// <summary>规范名：<c>core</c> / <c>semi-core</c> / <c>other</c>（声明面唯一写法）。</summary>
    public static string Name(Level level) => level switch
    {
        Level.Core => "core",
        Level.SemiCore => "semi-core",
        Level.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "未登记的级别"),
    };

    /// <summary>秩（= 枚举值；比较用，不对外承诺具体数字）。</summary>
    public static int Rank(Level level) => (int)level;

    /// <summary>
    /// 解析级别名（大小写不敏感；接受 <c>semi</c> / <c>semicore</c> 别名，仅用于兼容输入）。
    /// </summary>
    public static bool TryParse(string? text, out Level level)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "core":
                level = Level.Core;
                return true;
            case "semi-core":
            case "semicore":
            case "semi":
                level = Level.SemiCore;
                return true;
            case "other":
                level = Level.Other;
                return true;
            default:
                level = default;
                return false;
        }
    }

    /// <summary>解析级别名；非法 ⇒ 抛（声明面不做兜底）。</summary>
    public static Level Parse(string? text)
        => TryParse(text, out var level)
            ? level
            : throw new ArgumentException($"非法级别名 '{text}'（允许：core / semi-core / other）", nameof(text));
}
