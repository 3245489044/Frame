#nullable enable

using System;
using System.Drawing;
using Modules.Frameworks.Frame;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Geometry;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 「本拍必须重新合成」的判据原因（可数、可日志；枚举值只增）。
/// <para><see cref="Medium"/> / <see cref="CardSet"/> 是**输入等价性**失败（介质/卡片集合变了），
/// <see cref="PointerCrossing"/> / <see cref="PointerHit"/> 是**指针**这一条动态失效面。</para>
/// </summary>
public enum SurfaceComposeCause
{
    /// <summary>无需重合成（全部判据都指向「等价」）。</summary>
    None = 0,

    /// <summary>介质参数变了（光态静态令牌/画质/预算/合成能力/背板版本/玻璃事实/后端就绪/分层候选/视口）。</summary>
    Medium = 1,

    /// <summary>卡片集合变了（增删卡、卡矩形、材质、角色、深度、继承关系、面矩形）。</summary>
    CardSet = 2,

    /// <summary>指针进入/离开窗口客户区（权重 0↔峰值，所有镜面一起变）。</summary>
    PointerCrossing = 3,

    /// <summary>指针与卡面的关系变了：命中集变化（进入/离开某张卡），或位移超阈值且仍命中卡面。</summary>
    PointerHit = 4,
}

/// <summary>判据结果：<see cref="MustCompose"/> 为 false 时才允许沿用上一帧。</summary>
/// <param name="MustCompose">本拍是否必须重新合成。</param>
/// <param name="Cause">必须合成的首个原因（判定顺序固定，见 <see cref="SurfaceComposeNecessityCriterion.Evaluate"/>）。</param>
public readonly record struct SurfaceComposeNecessity(bool MustCompose, SurfaceComposeCause Cause)
{
    /// <summary>无需重合成（唯一「允许跳过」的返回值）。</summary>
    public static readonly SurfaceComposeNecessity NotRequired = new(false, SurfaceComposeCause.None);
}

/// <summary>
/// 前置跳过闸的**唯一判据**：本拍是否必须重新合成。
/// <para>替代旧口径「页场装饰开启 ⇒ 一律合成」（<c>SurfaceFrameComposer</c> 里两条 <c>SurfaceAmbientScene.Enabled</c>
/// 无条件返回 false 的分支）。旧口径的成因是页场引擎请求 token 含 <c>P{PointerToken}</c>，指针一动页场必 miss；
/// 现在页场光态显式剥离指针成员（页场图元不含指针光斑，见 <c>SurfacePointerComposeSample.WithoutPointer</c>），
/// 于是页场不必再因指针失效，也就没有「一律合成」的理由。</para>
/// <para>判据只看五件事：① 指针是否进出窗口；② 指针命中集是否变（离开/进入某张卡）；
/// ③ 指针位移是否达到阈值且命中卡面；④ 卡片集合是否变；⑤ 介质参数是否变。
/// 判定顺序固定（PointerCrossing → PointerHitSet → PointerHit → CardSet → Medium）：指针先判，因为「指针进出」会同时
/// 改写镜面权重（<see cref="SurfaceComposeCause.Medium"/> 也会变），如果不先归因，指针计数会恒为 0。</para>
/// <para>② 必须独立于 ③：指针「离开某张卡的命中区」时位移可能不足阈值（或仍命中另一张卡），
/// 但那张卡的像素必须回到无光斑状态；只看「移动且仍命中」会漏掉这条，光斑会冻在卡上。</para>
/// </summary>
public static class SurfaceComposeNecessityCriterion
{
    /// <summary>
    /// 指针位移阈值（DIP）：小于它视为「没动」，不因指针触发重合成。
    /// <para>取值依据：指针成员在 <c>SurfaceLightRegistry.PublishPointer</c> 侧已按 &lt;0.5 DIP 去重
    /// （同一位置不递增代数），发射体令牌又按 0.1 DIP 量化；0.5 DIP 与去重口径同一量级，
    /// 保证「判据认为动了」与「指针令牌确实变了」不会互相矛盾。</para>
    /// </summary>
    public const float PointerMoveThresholdDips = FrameNecessityCriterion.PointerMoveThresholdDips;

    /// <summary>
    /// 求本拍是否需要重新合成。
    /// </summary>
    /// <param name="mediumChanged">介质参数（窗口级等价键）是否变。</param>
    /// <param name="cardSetChanged">卡片集合（逐卡等价键）是否变。</param>
    /// <param name="pointerInsideChanged">指针是否进入/离开窗口客户区。</param>
    /// <param name="pointerHitSetChanged">指针命中的卡集合是否变（进入/离开某张卡）。</param>
    /// <param name="pointerMovedDips">指针相对「上一次完整合成所用样本」的位移（DIP）。</param>
    /// <param name="pointerTouchesAnyCard">当前指针是否命中至少一张卡面（唯一判定 = <c>SurfacePointerInfluence.Touches</c>）。</param>
    /// <returns>必须合成时给出原因；否则返回 <see cref="SurfaceComposeNecessity.NotRequired"/>。</returns>
    public static SurfaceComposeNecessity Evaluate(
        bool mediumChanged,
        bool cardSetChanged,
        bool pointerInsideChanged,
        bool pointerHitSetChanged,
        float pointerMovedDips,
        bool pointerTouchesAnyCard)
    {
        // 判定顺序与阈值单源在内核（FrameNecessityCriterion）：本方法只把域枚举映射回来。
        // 复制一份顺序即两个实现，任一侧改动都会让「为什么合成」的计数归因分叉。
        var decision = FrameNecessityCriterion.Evaluate(
            mediumChanged, cardSetChanged, pointerInsideChanged, pointerHitSetChanged,
            pointerMovedDips, pointerTouchesAnyCard);
        return decision.MustCompose
            ? new SurfaceComposeNecessity(true, CauseOf(decision.Cause))
            : SurfaceComposeNecessity.NotRequired;
    }

    /// <summary>内核原因 → 本域原因（一一对应；<see cref="FrameChangeCause.None"/> 只与 MustCompose=false 同现）。</summary>
    /// <param name="cause">内核原因。</param>
    private static SurfaceComposeCause CauseOf(FrameChangeCause cause) => cause switch
    {
        FrameChangeCause.PointerCrossing => SurfaceComposeCause.PointerCrossing,
        FrameChangeCause.PointerHit => SurfaceComposeCause.PointerHit,
        FrameChangeCause.SubjectSet => SurfaceComposeCause.CardSet,
        FrameChangeCause.Medium => SurfaceComposeCause.Medium,
        _ => SurfaceComposeCause.None,
    };

    /// <summary>两点距离（DIP；<paramref name="x0"/>/<paramref name="y0"/> → <paramref name="x1"/>/<paramref name="y1"/>）。</summary>
    public static float Distance(float x0, float y0, float x1, float y1)
        => FrameNecessityCriterion.Distance(x0, y0, x1, y1);

    /// <summary>
    /// 指针是否处于「可能命中卡面」的状态（唯一实现）：未进窗 / 权重为 0 / 无指针发射体，三者任一 ⇒ 不可能命中。
    /// <para>合成侧（指纹与命中集令牌）与载体侧（脏区统计）都必须走这一处：三条件各写一遍就会出现
    /// 「一侧认为没指针、另一侧仍在算命中」的分叉。</para>
    /// </summary>
    public static bool IsPointerActive(SurfacePointerState pointer, SurfaceLightState? light)
        => pointer.Inside
           && light is { PointerWeight: > 0f, Emitters.Count: > 0 };

    /// <summary>
    /// 面矩形（宿主客户区 DIP）→ 屏幕 DIP 的**唯一换算点**。
    /// <para>必须唯一：发射体坐标是屏幕 DIP（<c>BuildPointerEmitter</c> 用 origin + client），面矩形是宿主客户区 DIP；
    /// 调用方各加一次宿主原点时，窗口不在 (0,0) 就会整体偏移一个原点，命中集全错。</para>
    /// </summary>
    public static RectangleF FaceBoundsOnScreen(RectangleF faceBoundsDip, SurfaceViewport viewport)
        => new(
            faceBoundsDip.X + (float)viewport.HostOriginXDip,
            faceBoundsDip.Y + (float)viewport.HostOriginYDip,
            faceBoundsDip.Width,
            faceBoundsDip.Height);

    /// <summary>
    /// 指针是否命中该卡面（**唯一实现**：原点换算 → <see cref="SurfacePointerInfluence.Touches(RectangleF, in SurfaceLightEmitter)"/>）。
    /// <para>入参必须是**面矩形**（卡矩形 + 材质 pad）：光斑落在 pad 上同样改像素，用控件矩形会漏判。</para>
    /// </summary>
    public static bool TouchesFace(RectangleF faceBoundsDip, SurfaceViewport viewport, in SurfaceLightEmitter emitter)
        => SurfacePointerInfluence.Touches(FaceBoundsOnScreen(faceBoundsDip, viewport), in emitter);
}
