#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Geometry;

/// <summary>面相对目标矩形的缺口方向（面按 pad 居中 ⇒ 只可能缺右/下，左/上永不缺）。</summary>
public enum SurfaceFaceGap
{
    /// <summary>无缺口（面覆盖目标矩形）。</summary>
    None = 0,

    /// <summary>右侧缺像素（面比目标窄）。</summary>
    Right = 1,

    /// <summary>下侧缺像素（面比目标矮）。</summary>
    Bottom = 2,

    /// <summary>右与下同时缺像素。</summary>
    RightAndBottom = Right | Bottom,
}

/// <summary>面尺寸与「目标矩形 + 两侧期望外扩」的比较结果（贴图门的尺寸维度）。</summary>
public enum SurfaceFaceSizeMatch
{
    /// <summary>面尺寸符合期望（容差内）。</summary>
    Exact = 0,

    /// <summary>面比期望大（控件缩小后仍是旧面）。</summary>
    Larger = 1,

    /// <summary>面比期望小（控件放大后仍是旧面）。</summary>
    Smaller = 2,
}

/// <summary>
/// 面 ↔ 目标矩形的**匹配契约**（贴图门唯一判据）：面尺寸是否等于「本拍应有的面尺寸」、
/// 缺口在哪个方向、缺多少像素，并给出面在目标坐标系里的落笔位置。
/// <para>为什么必须唯一：面是**上一拍几何**渲染的位图，控件 resize 后到新面到达之间（一拍 tick + 合成耗时）
/// 面与控件矩形不再匹配。放大 ⇒ 面比控件窄（右/下露 PageField、pad 亮带内移）；
/// 缩小 ⇒ 面比控件大（内容整体平移半个尺寸差）。两种都是同一类错位，方向相反，必须用同一条判据拒贴。
/// 贴图侧若各自用 <see cref="SurfaceFaceGeometry.PadOfFace"/> 反推 pad 后直接
/// <c>DrawImageUnscaled(face, -pad, -pad)</c>，两种错位都会被静默掩盖。</para>
/// <para>口径：<see cref="TargetPx"/>、<see cref="OuterPx"/>、<see cref="ExpectedFacePx"/> 同一坐标系
/// （通常是控件客户区，原点 0,0）。pad 一律来自 <see cref="SurfaceFaceGeometry.PadOfFace"/>
/// （全仓库唯一的「面 − 卡」减法），本类型不写第二份反推。</para>
/// <para><see cref="SurfaceFaceSizeMatch.Exact"/> 只承诺「容差内等尺寸」，不承诺逐像素对齐；容差见
/// <see cref="SizeTolerancePx"/>。覆盖不足（<see cref="Covers"/>）只作诊断：非整数 DPI 的采集量化会让
/// 「本拍最新鲜的面」也窄 1px，不能据此拒贴。</para>
/// </summary>
public readonly record struct SurfaceFaceFit
{
    /// <summary>
    /// 尺寸容差（每轴像素；**唯一取值点**）。取值 **0**：期望面尺寸由
    /// <see cref="SurfaceFaceGeometry.ExpectedFaceSizeOfCard"/> 生成，而它逐字复刻了组合器的取整链
    /// （<c>Round(Round(px × 96/dpi) × dpi/96) + 2·Round(padDip × scale)</c>），静态时「面 = 期望」精确成立，
    /// 不存在需要吸收的取整残差。
    /// <para>为什么不取 ±1：±1 会把「旧面差 1 px」判成 <see cref="SurfaceFaceSizeMatch.Exact"/>，而那正是要拒的
    /// 最小错位；px↔DIP 往返的取整抖动已由期望值自身走同一条链吸收，不需要容差兜底。容差一旦有值，必须能说出
    /// 它来自哪一次取整，否则就是掩盖。</para>
    /// </summary>
    public const int SizeTolerancePx = 0;

    private SurfaceFaceFit(
        Rectangle targetPx, Size facePx, Point padPx, Rectangle outerPx, Size expectedFacePx)
    {
        TargetPx = targetPx;
        FacePx = facePx;
        PadPx = padPx;
        OuterPx = outerPx;
        ExpectedFacePx = expectedFacePx;
        SizeMatch = Classify(facePx, expectedFacePx);
        ShortfallPx = new Point(
            Math.Clamp(targetPx.Right - outerPx.Right, 0, Math.Max(0, targetPx.Width)),
            Math.Clamp(targetPx.Bottom - outerPx.Bottom, 0, Math.Max(0, targetPx.Height)));
    }

    /// <summary>目标矩形（像素；与 <see cref="OuterPx"/> 同一坐标系）。</summary>
    public Rectangle TargetPx { get; }

    /// <summary>面位图尺寸（像素）。</summary>
    public Size FacePx { get; }

    /// <summary>单边外扩（像素；来自 <see cref="SurfaceFaceGeometry.PadOfFace"/>，负数已夹 0）。</summary>
    public Point PadPx { get; }

    /// <summary>面映射到目标坐标系后的矩形（落笔位置与尺寸；= 目标左上角 − pad）。</summary>
    public Rectangle OuterPx { get; }

    /// <summary>按期望外扩推出的面尺寸（像素；= 目标尺寸 + 2·期望 pad）。</summary>
    public Size ExpectedFacePx { get; }

    /// <summary>面尺寸与 <see cref="ExpectedFacePx"/> 的比较结果（判定点唯一：<see cref="Classify"/>）。</summary>
    public SurfaceFaceSizeMatch SizeMatch { get; }

    /// <summary>右侧/下侧缺口像素（0 ⇒ 该轴无缺口）。</summary>
    public Point ShortfallPx { get; }

    /// <summary>缺口方向（由 <see cref="ShortfallPx"/> 派生，不存第二份状态）。</summary>
    public SurfaceFaceGap Gap
    {
        get
        {
            var right = ShortfallPx.X > 0;
            var bottom = ShortfallPx.Y > 0;
            if (!right) return bottom ? SurfaceFaceGap.Bottom : SurfaceFaceGap.None;
            return bottom ? SurfaceFaceGap.RightAndBottom : SurfaceFaceGap.Right;
        }
    }

    /// <summary>
    /// 面是否覆盖目标矩形（缺 0 像素；**诊断量，不参与贴图门判定**）。
    /// <para>非整数 DPI 下「采集存 DIP→渲染回像素」会丢亚像素：例如 120 DPI 的 3px 控件被存成 2 DIP，
    /// 组合器给它的面就是 2px。这种「最新鲜的面仍窄 1px」是采集量化残差，不是旧面；若拿它当拒贴判据，
    /// 该尺寸的卡会每帧 stale→每帧补面（比 1px 缝更糟）。旧面与新面的区分只由
    /// <see cref="SizeMatch"/> 承担——旧面尺寸必然偏离期望，新面尺寸必然等于期望。</para>
    /// </summary>
    public bool Covers => ShortfallPx.X == 0 && ShortfallPx.Y == 0;

    /// <summary>
    /// 贴图门结论：**尺寸与期望一致**才允许落笔。
    /// <para>为什么不用 <see cref="Covers"/> 兜底：期望面尺寸就是组合器为当前控件尺寸产出的尺寸，
    /// 与之一致即「本拍最新鲜的面」；覆盖不足只可能是组合器的 DIP 采集量化（见 <see cref="Covers"/>），
    /// 拒贴会变成永久补面风暴。未通过时调用方只允许走同一条出口（拒贴 + 请求补面），不得按
    /// <see cref="SurfaceFaceSizeMatch.Larger"/>/<see cref="SurfaceFaceSizeMatch.Smaller"/> 分出多条路径。</para>
    /// </summary>
    public bool Matches => SizeMatch == SurfaceFaceSizeMatch.Exact;

    /// <summary>
    /// 按面尺寸、目标矩形与**期望面尺寸**构造契约（贴图门的唯一构造入口）。
    /// </summary>
    /// <param name="targetPx">目标矩形（像素；控件客户区）。</param>
    /// <param name="facePx">面位图尺寸（像素）。</param>
    /// <param name="expectedFacePx">
    /// 期望面尺寸（像素）。由调用方用「卡面自报几何 + 当前控件像素尺寸 + 当前 DIP 比」经
    /// <see cref="SurfaceFaceGeometry.ExpectedFaceSizeOfCard"/> 求出——**不要**在这里传
    /// <c>targetPx + 2·PadOfFace(facePx, targetPx)</c>，那等于用面自身定义期望值（恒 Exact，永远发现不了旧面）。
    /// </param>
    public static SurfaceFaceFit Of(Rectangle targetPx, Size facePx, Size expectedFacePx)
    {
        var pad = SurfaceFaceGeometry.PadOfFace(facePx, targetPx.Size);
        return new SurfaceFaceFit(
            targetPx,
            facePx,
            pad,
            new Rectangle(targetPx.Left - pad.X, targetPx.Top - pad.Y, facePx.Width, facePx.Height),
            expectedFacePx);
    }

    /// <summary>
    /// 尺寸三态判定的**唯一实现**。
    /// <para>两轴都在 <see cref="SizeTolerancePx"/> 内 ⇒ Exact；否则按净差方向分类
    /// （一轴大一轴小的病态输入不可能来自居中贴图，此时按「任意轴超出即 Larger」归类，
    /// 方向只用于诊断——只要不是 Exact 就必须拒贴）。</para>
    /// </summary>
    /// <param name="facePx">面尺寸（像素）。</param>
    /// <param name="expectedPx">期望面尺寸（像素）。</param>
    private static SurfaceFaceSizeMatch Classify(Size facePx, Size expectedPx)
    {
        var dx = facePx.Width - expectedPx.Width;
        var dy = facePx.Height - expectedPx.Height;
        if (Math.Abs(dx) <= SizeTolerancePx && Math.Abs(dy) <= SizeTolerancePx)
        {
            return SurfaceFaceSizeMatch.Exact;
        }

        return dx > 0 || dy > 0 ? SurfaceFaceSizeMatch.Larger : SurfaceFaceSizeMatch.Smaller;
    }

    /// <summary>一行证据（诊断用；不参与判定）。</summary>
    public string Describe()
        => string.Format(
            "face={0}x{1} expected={2}x{3} target={4}x{5} pad={6},{7} size={8} gap={9} shortfall={10},{11}",
            FacePx.Width, FacePx.Height, ExpectedFacePx.Width, ExpectedFacePx.Height,
            TargetPx.Width, TargetPx.Height, PadPx.X, PadPx.Y, SizeMatch, Gap,
            ShortfallPx.X, ShortfallPx.Y);
}
