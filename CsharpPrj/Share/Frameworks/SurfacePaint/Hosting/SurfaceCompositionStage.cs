#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Share.SurfacePaint.Geometry;
using Share.SurfaceVolume;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 窗口级合成阶段（显式顺序，载体无关）。
/// <para>与面内 5 相位正交：本枚举只描述「整窗如何成一张图、如何上屏」，
/// 不重复面内相位（Underlay/Fill/Edge/Overlay/Sheen）的语义。</para>
/// </summary>
public enum SurfaceCompositionStage
{
    /// <summary>几何/材质/深度/光 → 提交记录（UI 线程只交事实，不画像素）。</summary>
    Collect,

    /// <summary>逐卡产面（静态基面 / 动态叠加；由 Composer 在后台线程完成）。</summary>
    Faces,

    /// <summary>页场 + 各卡面 + 外阴影带 → 一张整窗位图（深度序单点）。</summary>
    Window,

    /// <summary>整窗一次上屏（每窗口每帧一次）。</summary>
    Present,
}

/// <summary>
/// 窗口像素所有权：整窗合成与逐控件自绘是**两个可迁移的模型**，不是一次性开关。
/// <para>取值域只有两个：<see cref="Composed"/> = 像素由窗体一次贴图产出；<see cref="Legacy"/> = 像素由各控件
/// 自己的绘制回调产出。任何时刻必须恰有一个所有者——「谁都不画」在结构上不允许出现（那正是纯黑）。</para>
/// </summary>
public enum SurfacePresentModel
{
    /// <summary>逐控件自绘（默认；控件绘制回调写像素）。</summary>
    Legacy = 0,

    /// <summary>整窗合成（窗体一次贴图写像素，控件退化为命中区）。</summary>
    Composed = 1,
}

/// <summary>驱动呈现模型迁移的**唯一事件集**（全部由呈现段实拍产出，不由配置推导）。</summary>
public enum SurfacePresentModelEvent
{
    /// <summary>本拍整窗合成已落笔并上屏（进入 composed 的唯一证据）。</summary>
    ComposeSucceeded = 0,

    /// <summary>本拍没有合成产出（无快照/无内容），像素由页底色承接。</summary>
    ComposeMissing = 1,

    /// <summary>自挂载起超过就绪时限，期间一次成功合成都没有（未产出 ⇒ 不得接管自绘）。</summary>
    ReadyExpired = 2,

    /// <summary>已进入 composed 后，距上次成功合成超过停滞时限（已接管却无产出 ⇒ 必须退回）。</summary>
    Stalled = 3,
}

/// <summary>迁移动作（<see cref="None"/> = 状态不变，只带原因码）。</summary>
public enum SurfacePresentModelTransition
{
    /// <summary>不迁移。</summary>
    None = 0,

    /// <summary>legacy → composed：控件退化为命中区。</summary>
    EnterComposed = 1,

    /// <summary>composed → legacy：控件归还自绘。</summary>
    FallBackLegacy = 2,
}

/// <summary>一次裁决结果（目的态 + 动作 + 原因码；原因码是证据面，不得为空）。</summary>
/// <param name="Model">裁决后的模型。</param>
/// <param name="Transition">需要执行的迁移动作。</param>
/// <param name="Code">原因码（稳态也给出，供「为什么停在这里」复算）。</param>
public readonly record struct SurfacePresentModelDecision(
    SurfacePresentModel Model,
    SurfacePresentModelTransition Transition,
    string Code);

/// <summary>
/// 呈现模型状态机（**纯函数**：无时钟、无 UI、无副作用）。
/// <para>dim: D2 —— 把「谁写像素」收敛为 (当前态, 事件) → (目的态, 动作) 的单一表，禁止在 Paint 里写 if。</para>
/// <para>crit: 每条迁移都以呈现段实拍事件为输入；入 composed 需「成功合成过一帧」，退出需「停滞超时」。</para>
/// <para>default: 未列事件 ⇒ 保持当前态 + <see cref="SurfacePresentModelTransition.None"/>（不猜、不静默改道）。</para>
/// <para>为什么退出条件只有「停滞」：缺一帧只说明本拍没产出（页底承接即可），持续无产出才说明
/// composed 已不可能兑现像素，此时必须把自绘还给控件，否则控件处于「不擦底 + 不自绘 + 无人贴图」的三重真空。</para>
/// </summary>
public static class SurfacePresentModelMachine
{
    /// <summary>就绪时限（毫秒）：挂载后这么久仍无一次成功合成 ⇒ 判定 composed 不可兑现。</summary>
    public const long ReadyTimeoutMs = 4000;

    /// <summary>停滞时限（毫秒）：已进入 composed 后连续这么久无成功合成 ⇒ 退回 legacy。</summary>
    public const long StallTimeoutMs = 4000;

    /// <summary>已成功合成过一帧（进入 composed 的唯一证据码）。</summary>
    public const string CodeComposedEvidence = "compose-succeeded";

    /// <summary>本拍无合成产出（仍由页底色承接）。</summary>
    public const string CodeComposeMissing = "compose-missing";

    /// <summary>就绪期超时（从未产出过）。</summary>
    public const string CodeReadyTimeout = "ready-timeout";

    /// <summary>停滞超时（已接管却无产出）。</summary>
    public const string CodeStallTimeout = "stall-timeout";

    private const string CodeUnknownEvent = "unknown-event";

    /// <summary>
    /// 裁决下一次迁移（纯函数）。
    /// </summary>
    /// <param name="current">当前模型。</param>
    /// <param name="evt">本拍实拍事件。</param>
    /// <returns>目的态 + 动作 + 原因码。</returns>
    public static SurfacePresentModelDecision Decide(
        SurfacePresentModel current, SurfacePresentModelEvent evt)
        => (current, evt) switch
        {
            // 证据到齐：无论当前在 legacy 还是已 composed，目的态都是 composed（重入同态即为 None）。
            (_, SurfacePresentModelEvent.ComposeSucceeded) => current == SurfacePresentModel.Composed
                ? new SurfacePresentModelDecision(SurfacePresentModel.Composed, SurfacePresentModelTransition.None, CodeComposedEvidence)
                : new SurfacePresentModelDecision(SurfacePresentModel.Composed, SurfacePresentModelTransition.EnterComposed, CodeComposedEvidence),

            // 已接管却持续无产出：必须退回，控件恢复自绘。
            (SurfacePresentModel.Composed, SurfacePresentModelEvent.Stalled) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.FallBackLegacy, CodeStallTimeout),

            // 就绪超时：composed 从未兑现过，保持 legacy（动作是「不再尝试接管」而不是迁移）。
            (SurfacePresentModel.Legacy, SurfacePresentModelEvent.ReadyExpired) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.None, CodeReadyTimeout),

            // 已 composed 时的就绪超时没有语义（就绪早已通过）。
            (SurfacePresentModel.Composed, SurfacePresentModelEvent.ReadyExpired) => new SurfacePresentModelDecision(
                SurfacePresentModel.Composed, SurfacePresentModelTransition.None, CodeComposeMissing),

            // 缺一帧：保持当前态；legacy 下由页底色承接，composed 下同样由页底色承接（不是黑）。
            (_, SurfacePresentModelEvent.ComposeMissing) => new SurfacePresentModelDecision(
                current, SurfacePresentModelTransition.None, CodeComposeMissing),

            _ => new SurfacePresentModelDecision(current, SurfacePresentModelTransition.None, CodeUnknownEvent),
        };
}

/// <summary>
/// 合成期构造参数（**只是组合根的只读视图，不是开关**）。
/// <para><see cref="ComposedPresent"/> = true 表示该窗口**申请**走整窗合成；实际模型由
/// <see cref="SurfacePresentModelMachine"/> 依实拍证据迁移（申请 ≠ 接管）。</para>
/// <para>唯一决策源是 <see cref="SurfaceCompositionRoot"/>：本类型不再读环境变量，也不得被别的线当作第二处开关。</para>
/// </summary>
public sealed record SurfaceCompositionOptions(bool ComposedPresent)
{
    /// <summary>默认（逐控件自绘；02/03 状态线未接通前不得翻转）。</summary>
    public static readonly SurfaceCompositionOptions Legacy = new(false);

    /// <summary>
    /// 当前组合根派生值（每次读取都看 <see cref="SurfaceCompositionRoot.Mode"/>，不做进程级缓存）。
    /// </summary>
    public static SurfaceCompositionOptions Default => new(SurfaceCompositionRoot.Mode.ComposedPresent);
}

/// <summary>
/// 一张卡在**窗体客户区像素空间**里的合成输入（载体侧采集，合成器只读）。
/// </summary>
/// <param name="Key">卡片键（与 <see cref="SurfaceCardFace.Key"/> 同源）。</param>
/// <param name="CardPx">卡矩形（窗体客户区像素）。</param>
/// <param name="ClipPx">祖先裁剪矩形（窗体客户区像素；null ⇒ 只受窗体客户区约束）。</param>
/// <param name="ClientSize">控件客户区尺寸（像素；期望面尺寸的输入）。</param>
/// <param name="Scale">像素 / DIP（与载体视口 Scale 同值）。</param>
public readonly record struct SurfaceComposedCard(
    string Key,
    Rectangle CardPx,
    Rectangle? ClipPx,
    Size ClientSize,
    float Scale);

/// <summary>
/// 整窗合成器（**窗口像素唯一生产点**）：页场一次、每卡面一次、外阴影带一次，按深度序落一张位图。
/// <para>顺序真源 = <see cref="SurfaceFrameSnapshot.OrderedKeys"/>（由 Composer 输出），
/// 本类不自算排序、不读载体 z-order。</para>
/// </summary>
public static class SurfaceWindowComposition
{
    private static readonly object Gate = new();
    private static readonly Dictionary<(int Width, int Height), Bitmap> Targets = new();

    private static long _composes;
    private static long _facesDrawn;
    private static long _cardsSkipped;
    private static long _poolMisses;

    /// <summary>整窗合成次数（判据：每次上屏恰一次合成）。</summary>
    public static long ComposeCount => System.Threading.Interlocked.Read(ref _composes);

    /// <summary>累计落笔的卡面数（判据：不随控件重绘次数增长）。</summary>
    public static long FacesDrawn => System.Threading.Interlocked.Read(ref _facesDrawn);

    /// <summary>因面缺失/尺寸不匹配跳过的卡数（不伪造像素）。</summary>
    public static long CardsSkipped => System.Threading.Interlocked.Read(ref _cardsSkipped);

    /// <summary>目标缓冲未命中池的次数（稳态应为 0）。</summary>
    public static long PoolMisses => System.Threading.Interlocked.Read(ref _poolMisses);

    /// <summary>
    /// 把一帧合成到整窗目标（复用池化缓冲）：页底 → 页场 → 深度序卡面，各落一次。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">载体侧合成输入（键与快照一致；可缺 = 该卡跳过）。</param>
    /// <param name="target">整窗目标（由 <see cref="Rent"/> 取得，绘制后归还 <see cref="Return"/>）。</param>
    /// <param name="pageBase">页面底色（载体解析的不透明值，与 legacy 窗体底色同源）。
    /// 页场是**叠加层**（后端以透明初值开始画）；未覆盖处必须由底色承接，否则透明像素经
    /// <c>DrawImage</c> 上屏时 alpha 被丢弃、RGB=0 呈现为纯黑。</param>
    /// <returns>实际落笔的卡数。</returns>
    public static int Compose(
        SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards, Bitmap target,
        Color pageBase)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(target);

        System.Threading.Interlocked.Increment(ref _composes);

        using var graphics = Graphics.FromImage(target);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.CompositingMode = CompositingMode.SourceOver;
        // 底色是不透明事实：页场缺失/透明时露出的就是它（legacy 由窗体 BackColor 承接同一层）。
        PaintPageBase(graphics, target.Size, pageBase);

        // 页场整窗一次（不再按控件数切片重贴）。
        if (snapshot.PageField is { } pageField
            && pageField.Width > 0 && pageField.Height > 0)
        {
            graphics.DrawImageUnscaled(pageField, 0, 0);
        }

        var drawn = 0;
        foreach (var card in cards)
        {
            if (!snapshot.Cards.TryGetValue(card.Key, out var face) || face.Inherited) continue;
            if (face.Face is not { } bitmap || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                System.Threading.Interlocked.Increment(ref _cardsSkipped);
                continue;
            }

            var expectedFace = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                face.FaceBoundsDip, face.Bounds, card.ClientSize, card.Scale);
            var fit = SurfaceFaceGeometry.FitOfFace(card.CardPx, bitmap.Size, expectedFace);
            if (!fit.Matches)
            {
                // 与贴图门同一判据：面与当前几何不匹配 ⇒ 不落笔（宁露底色不错位）。
                System.Threading.Interlocked.Increment(ref _cardsSkipped);
                continue;
            }

            var saved = graphics.Save();
            try
            {
                if (card.ClipPx is { } clip)
                {
                    if (clip.Width <= 0 || clip.Height <= 0) continue;
                    graphics.SetClip(clip, CombineMode.Intersect);
                }

                // 面位图本身已含 pad 外圈阴影（02 §3.4：band 再画一次 = 2a−a²，band 内沿出现硬跳变）。
                graphics.DrawImageUnscaled(bitmap, fit.OuterPx.Location);
                drawn++;
            }
            finally
            {
                graphics.Restore(saved);
            }
        }

        System.Threading.Interlocked.Add(ref _facesDrawn, drawn);
        return drawn;
    }

    /// <summary>
    /// 铺页底色（**页底的唯一实现**：合成目标与实时窗体上屏共用同一条落笔）。
    /// <para>用 <c>FillRectangle</c> + <see cref="CompositingMode.SourceCopy"/> 而不是 <c>Graphics.Clear</c>：
    /// Clear 无视裁剪区，在 <c>WM_PRINT</c> 局部绘制时会把客户区外的像素一起刷掉；
    /// SourceCopy 保持 Clear 的「直接替换」语义（半透明页底也不会与旧像素混合）。</para>
    /// </summary>
    /// <param name="graphics">落笔面（离屏合成目标，或窗体 Paint 给出的 Graphics）。</param>
    /// <param name="size">落笔范围（像素）。</param>
    /// <param name="pageBase">页面底色（不透明）。</param>
    public static void PaintPageBase(Graphics graphics, Size size, Color pageBase)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (size.Width <= 0 || size.Height <= 0) return;

        var saved = graphics.CompositingMode;
        graphics.CompositingMode = CompositingMode.SourceCopy;
        try
        {
            using var brush = new SolidBrush(pageBase);
            graphics.FillRectangle(brush, 0, 0, size.Width, size.Height);
        }
        finally
        {
            graphics.CompositingMode = saved;
        }
    }

    /// <summary>取得整窗目标（按尺寸分桶复用；稳态零分配）。</summary>
    /// <param name="size">整窗客户区像素尺寸。</param>
    public static Bitmap Rent(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) size = new Size(1, 1);
        lock (Gate)
        {
            if (Targets.TryGetValue((size.Width, size.Height), out var cached)) return cached;

            System.Threading.Interlocked.Increment(ref _poolMisses);
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            Targets[(size.Width, size.Height)] = bitmap;
            return bitmap;
        }
    }

    /// <summary>归还目标（池化缓冲不在此释放；生命周期跟随进程，尺寸桶有界）。</summary>
    /// <param name="bitmap">由 <see cref="Rent"/> 取得的缓冲。</param>
    public static void Return(Bitmap? bitmap)
    {
        // 复用模型：缓冲区常驻池，归还为语义占位（禁止调用方 Dispose 池内缓冲）。
        _ = bitmap;
    }

    /// <summary>清空池（卸载/测试）。</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            foreach (var bitmap in Targets.Values) bitmap.Dispose();
            Targets.Clear();
        }
    }
}
