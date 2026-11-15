#nullable enable

using System;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 指针样本（域无关）：只描述「变没变」，不含坐标与几何。
/// </summary>
/// <param name="InsideChanged">指针是否进入/离开视口。</param>
/// <param name="HitSetChanged">指针命中的主体集合是否变。</param>
/// <param name="MovedDips">相对上一次完整合成所用样本的位移（DIP，须有限且非负）。</param>
/// <param name="TouchesAnySubject">当前指针是否命中至少一个主体。</param>
public readonly record struct FramePointerSample(
    bool InsideChanged,
    bool HitSetChanged,
    float MovedDips,
    bool TouchesAnySubject)
{
    /// <summary>无指针变化（键判定专用样本）。</summary>
    public static readonly FramePointerSample None = new(false, false, 0f, false);
}

/// <summary>
/// 合成闸（**无状态**）：把键与指针样本映射到 <see cref="FrameNecessityCriterion"/>，不另立判据顺序。
/// <para>键差异只喂「介质 / 主体集合」两项，指针样本喂其余四项，保证判据实现仍只有一处。</para>
/// </summary>
public static class ComposeGate
{
    /// <summary>仅按键判定（等价于指针样本为 <see cref="FramePointerSample.None"/>）。</summary>
    /// <param name="current">本帧键。</param>
    /// <param name="previous">上一次完整合成所用键。</param>
    public static FrameNecessity Evaluate(in FrameEquivalenceKeys current, in FrameEquivalenceKeys previous)
        => Evaluate(current, previous, FramePointerSample.None);

    /// <summary>键 + 指针样本判定。</summary>
    /// <param name="current">本帧键。</param>
    /// <param name="previous">上一次完整合成所用键。</param>
    /// <param name="pointer">本帧指针样本。</param>
    public static FrameNecessity Evaluate(
        in FrameEquivalenceKeys current,
        in FrameEquivalenceKeys previous,
        in FramePointerSample pointer)
    {
        // 位移是距离：负值/非有限值说明样本算错，静默按 0 会吞掉真实移动。
        if (!float.IsFinite(pointer.MovedDips) || pointer.MovedDips < 0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pointer),
                pointer.MovedDips,
                "指针位移必须是有限非负值。");
        }

        return FrameNecessityCriterion.Evaluate(
            mediumChanged: !current.MediumEquals(previous),
            subjectSetChanged: !current.SubjectEquals(previous),
            pointerInsideChanged: pointer.InsideChanged,
            pointerHitSetChanged: pointer.HitSetChanged,
            pointerMovedDips: pointer.MovedDips,
            pointerTouchesAnySubject: pointer.TouchesAnySubject);
    }
}
