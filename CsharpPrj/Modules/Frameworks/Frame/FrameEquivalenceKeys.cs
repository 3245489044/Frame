#nullable enable

using System;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 合成输入等价键（不透明）：内核只比较相等，不解释内容。
/// <para>键的内容属域；键的位置与比较时机属帧，因此形状进内核、取值不回读。</para>
/// </summary>
/// <param name="Medium">介质键（域自定义内容）。</param>
/// <param name="Subject">主体集合键（域自定义内容）。</param>
public readonly record struct FrameEquivalenceKeys(string Medium, string Subject)
{
    // 键是不透明标识：文化相关比较会让同一标识在不同区域下被判不等。
    private const StringComparison KeyComparison = StringComparison.Ordinal;

    /// <summary>显式空键（未声明键的帧；只与另一个空键等价）。</summary>
    public static readonly FrameEquivalenceKeys Empty = new(string.Empty, string.Empty);

    /// <summary>显式构造（唯一带校验的入口）。</summary>
    /// <param name="medium">介质键。</param>
    /// <param name="subject">主体集合键。</param>
    public static FrameEquivalenceKeys Create(string medium, string subject)
    {
        if (medium is null) throw new ArgumentNullException(nameof(medium));
        if (subject is null) throw new ArgumentNullException(nameof(subject));
        return new FrameEquivalenceKeys(medium, subject);
    }

    /// <summary>两键在 Ordinal 口径下是否等价；null 视为不完整并抛异常（禁静默按空键比较）。</summary>
    /// <param name="other">对比键。</param>
    public bool EquivalentTo(in FrameEquivalenceKeys other)
        => MediumEquals(other) && SubjectEquals(other);

    /// <summary>介质分量是否等价（与 <see cref="EquivalentTo"/> 共用同一比较口径）。</summary>
    /// <param name="other">对比键。</param>
    internal bool MediumEquals(in FrameEquivalenceKeys other)
    {
        EnsureComplete();
        other.EnsureComplete();
        return string.Equals(Medium, other.Medium, KeyComparison);
    }

    /// <summary>主体分量是否等价（与 <see cref="EquivalentTo"/> 共用同一比较口径）。</summary>
    /// <param name="other">对比键。</param>
    internal bool SubjectEquals(in FrameEquivalenceKeys other)
    {
        EnsureComplete();
        other.EnsureComplete();
        return string.Equals(Subject, other.Subject, KeyComparison);
    }

    // record struct 的主构造器拦不住 new(...)，不完整键只能在读取点（比较）与工厂显式失败。
    private void EnsureComplete()
    {
        if (Medium is null) throw new ArgumentNullException(nameof(Medium), "键不完整：介质键为 null。");
        if (Subject is null) throw new ArgumentNullException(nameof(Subject), "键不完整：主体键为 null。");
    }
}
