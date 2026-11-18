#nullable enable

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 深度化简的三档（**明确分支，不是优化开关**）：档位由候选与深度上界唯一确定。
/// <para>D=0 <see cref="PageField"/>：无体积项 ⇒ 已烘图即结果（页场；零写，恒等非近似）。</para>
/// <para>D=1 <see cref="BakedFaces"/>：候选互不共程 ⇒ 体积分退化为按 z 序逐个 SourceOver，
/// 已烘卡面即同一结果（等价定理 E-a/E-b/E-c，设计 §8.1）——零写，同一算式的另一条求值路径。</para>
/// <para>D≥2 <see cref="Composite"/>：存在共程段（唯一非交换项出现），必须真求值并覆写，任何复用都会丢信息。</para>
/// </summary>
public enum SurfaceEvalDepthTier
{
    /// <summary>D=0：无候选体积，保留已烘页场（零写）。</summary>
    PageField = 0,

    /// <summary>D=1：复用已烘卡面（零写，不重算光学）。</summary>
    BakedFaces = 1,

    /// <summary>D≥2：调用求值端口并覆写该 tile。</summary>
    Composite = 2,
}

/// <summary>档位判定的原因（可复算；禁「视情况而定」）。</summary>
public enum SurfaceEvalTierReason
{
    /// <summary>该 tile 无候选体积 ⇒ D=0。</summary>
    NoCandidate = 0,

    /// <summary>候选非空但深度上界 ≤1（无共程）⇒ D=1。</summary>
    NoSharedDepth = 1,

    /// <summary>深度上界 ≥2（存在共程段）⇒ D≥2。</summary>
    OverlappingDepth = 2,

    /// <summary>声明上界 ≥2 但事件表证明实际无共程 ⇒ 精确降为 D=1（非近似，不丢共程项）。</summary>
    ExactNoSharedDepth = 3,
}
