#nullable enable

using System;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 必须重新合成的首个原因（**域无关**；枚举值只增）。
/// <para>判定顺序即归因优先级：指针先判，因为「指针进出」会同时改写介质参数，
/// 若先判介质，指针计数会恒为 0（原因被吞）。</para>
/// </summary>
public enum FrameChangeCause
{
    /// <summary>无需重合成（全部判据都指向等价）。</summary>
    None = 0,

    /// <summary>指针进入/离开视口。</summary>
    PointerCrossing = 1,

    /// <summary>指针与主体的关系变了（命中集变化，或位移达阈值且仍命中）。</summary>
    PointerHit = 2,

    /// <summary>主体集合变了（增删主体 / 主体的等价键变了）。</summary>
    SubjectSet = 3,

    /// <summary>介质参数变了（光态/画质/预算/载体能力/背板版本/视口）。</summary>
    Medium = 4,
}

/// <summary>判据结果：<see cref="MustCompose"/> 为 false 时才允许沿用上一帧。</summary>
/// <param name="MustCompose">本帧是否必须重新合成。</param>
/// <param name="Cause">必须合成的首个原因。</param>
public readonly record struct FrameNecessity(bool MustCompose, FrameChangeCause Cause)
{
    /// <summary>无需重合成（唯一「允许跳过」的返回值）。</summary>
    public static readonly FrameNecessity NotRequired = new(false, FrameChangeCause.None);
}

/// <summary>
/// 合成必要性判据（**唯一实现**，帧原语级）：只看五件事并按固定顺序归因。
/// <para>① 指针是否进出视口；② 指针命中集是否变；③ 位移是否达阈值且仍命中主体；
/// ④ 主体集合是否变；⑤ 介质是否变。② 必须独立于 ③：离开某主体的命中区时位移可能不足阈值，
/// 但该主体像素必须回到无光斑状态。</para>
/// </summary>
public static class FrameNecessityCriterion
{
    /// <summary>指针位移阈值（DIP）：小于它视为「没动」。</summary>
    public const float PointerMoveThresholdDips = 0.5f;

    /// <summary>求本帧是否需要重新合成。</summary>
    /// <param name="mediumChanged">介质参数是否变。</param>
    /// <param name="subjectSetChanged">主体集合是否变。</param>
    /// <param name="pointerInsideChanged">指针是否进入/离开视口。</param>
    /// <param name="pointerHitSetChanged">指针命中的主体集合是否变。</param>
    /// <param name="pointerMovedDips">指针相对上一次完整合成所用样本的位移（DIP）。</param>
    /// <param name="pointerTouchesAnySubject">当前指针是否命中至少一个主体。</param>
    public static FrameNecessity Evaluate(
        bool mediumChanged,
        bool subjectSetChanged,
        bool pointerInsideChanged,
        bool pointerHitSetChanged,
        float pointerMovedDips,
        bool pointerTouchesAnySubject)
    {
        if (pointerInsideChanged) return new FrameNecessity(true, FrameChangeCause.PointerCrossing);
        if (pointerHitSetChanged) return new FrameNecessity(true, FrameChangeCause.PointerHit);
        if (pointerMovedDips >= PointerMoveThresholdDips && pointerTouchesAnySubject)
        {
            return new FrameNecessity(true, FrameChangeCause.PointerHit);
        }

        if (subjectSetChanged) return new FrameNecessity(true, FrameChangeCause.SubjectSet);
        if (mediumChanged) return new FrameNecessity(true, FrameChangeCause.Medium);

        // 指针在空白处移动（不命中任何主体）且其余输入等价 ⇒ 像素逐位不变，允许跳过。
        return FrameNecessity.NotRequired;
    }

    /// <summary>两点距离（DIP）。</summary>
    /// <param name="x0">起点 x。</param>
    /// <param name="y0">起点 y。</param>
    /// <param name="x1">终点 x。</param>
    /// <param name="y1">终点 y。</param>
    public static float Distance(float x0, float y0, float x1, float y1)
    {
        var dx = x1 - x0;
        var dy = y1 - y0;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}
