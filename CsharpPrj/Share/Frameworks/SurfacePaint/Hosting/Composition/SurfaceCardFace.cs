#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using Card.Contract.Plan;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint.FramePlan;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>渲染后端类别（同一帧只允许一个）。</summary>
public enum SurfaceBackendKind
{
    /// <summary>GDI+ 离屏合成（始终可用）。</summary>
    Cpu,

    /// <summary>引擎帧泵（就绪才可调用）。</summary>
    Engine,
}

/// <summary>
/// 「本帧是否需要背板」的**唯一判据**（需求轴）。
/// <para>合成器（分层场裁决）与引擎泵（基底项生成）都只调用本方法：同一函数、同一组条件，
/// 因此不存在「开关一关两侧结论相反」。逐卡差异只来自 <see cref="SurfaceGlassSpec"/> 本身
/// （槽裁决会把单卡钳成不透明），不来自条件集。</para>
/// <para>分层总开关（<c>SurfaceLayerComposite.Enabled</c>）**不在**判据内：它决定「要不要建累加器」，
/// 不决定「本帧要不要背板像素」（关闭时仍走窗口级背景的玻璃）。把它并进需求会让同一拍出现两条相反结论。</para>
/// </summary>
public static class SurfaceBackdropDemandRules
{
    /// <summary>需求轴判定（唯一实现）。</summary>
    /// <param name="glass">本卡/本帧玻璃规格（可为 null ⇒ 不放行）。</param>
    /// <param name="backend">本帧载体（引擎与 CPU 两条整窗合成算路都消费背板像素）。</param>
    public static SurfaceBackdropDemand Of(SurfaceGlassSpec? glass, SurfaceBackendKind backend)
        => TransparencyGate.RequiresBackdrop(
            glass is { EmitsBackdrop: true },
            new UiFrameTransparencyFacts(backend == SurfaceBackendKind.Engine ? UiGlassCompute.Engine : UiGlassCompute.Cpu))
            ? SurfaceBackdropDemand.Required
            : SurfaceBackdropDemand.NotRequired;
}

/// <summary>
/// 槽声明 → 本帧玻璃规格的**唯一映射点**：声明要背板 ⇒ 用窗口规格；不要背板 ⇒ 用该材质声明的回退形态。
/// <para>这里不做「玻璃/实心」帧判定，也不构造全局 <see cref="SurfaceGlassSpec.Opaque"/>：
/// 每个槽的形态由自己的声明（槽容量 + 材质层栈 + fallback）决定，混合是合法结果。</para>
/// <para>回退键只取材质声明的 <c>fallback</c>（<see cref="ResolvedMaterial.FallbackUsed"/>）；
/// 缺材质或缺回退键**直接失败**（兜底已删除：`flat` 会把「没声明」伪装成「声明为平面」）。</para>
/// </summary>
public static class SurfaceSlotSpecResolver
{
    /// <summary>
    /// 解析单槽规格（**唯一实现**）。
    /// </summary>
    /// <param name="window">窗口级玻璃规格（声明要背板的槽直接用它）。</param>
    /// <param name="slot">槽声明结论。</param>
    /// <param name="material">该槽已解析材质（null ⇒ 抛；不再回退通用 flat）。</param>
    /// <exception cref="InvalidOperationException">材质或声明的回退键缺失。</exception>
    public static SurfaceGlassSpec Resolve(
        SurfaceGlassSpec window, in UiSurfaceSlotSpec slot, ResolvedMaterial? material)
    {
        if (slot.UsesBackdrop) return window;

        return window.WithoutBackdrop(FallbackKeyOf(material, slot.Slot), BackdropOffReason(window, slot));
    }

    /// <summary>
    /// 槽级「不要背板」的原因（**背板轴唯一措辞点**）。
    /// <para>为什么不能直接搬 <see cref="UiSurfaceSlotSpec.Reason"/>：那个字段由行层裁决产出，
    /// 对玻璃槽在 <c>CompositeSlice</c> 出口下取的是 <b>alpha</b> 码（<c>alpha-preserve:outlet=…</c>），
    /// 是「能保留 alpha」的正面结论，与「本帧不要背板像素」相反。把它当背板原因会把读者引向错误方向，
    /// 并覆盖掉窗口级的真实降级原因（<see cref="SurfaceGlassSpec.Reason"/> 的值域）。
    /// <para>判据只回答一件事：玻璃槽 + 窗口级不放行 ⇒ 记 <see cref="TransparencyGate.ReasonFrameGlassUnsupported"/>；
    /// 其余（非玻璃面 / 已被钳成不透明）沿用它自己的裁决原因——那是它自己的事实，不由本方法改造。</para>
    /// </summary>
    /// <param name="window">窗口级玻璃规格（其 <see cref="SurfaceGlassSpec.EmitsBackdrop"/> 就是本轮否决点）。</param>
    /// <param name="slot">槽声明结论。</param>
    private static string BackdropOffReason(SurfaceGlassSpec window, in UiSurfaceSlotSpec slot)
        => slot.Verdict == UiGlassVerdict.Glass && !window.EmitsBackdrop
            ? TransparencyGate.ReasonFrameGlassUnsupported
            : slot.Reason;

    /// <summary>
    /// 材质回退键（**唯一提取点**）：声明 <c>fallback</c> 优先，其次解析期 <c>FallbackUsed</c>；
    /// 两者皆空 ⇒ 显式失败（兜底已删除：<c>flat</c> 会把「没声明」伪装成「声明为平面」）。
    /// <para>逐槽规格解析与运行期槽禁用共用本方法，避免两份实现随口径漂移（审计 D3）。</para>
    /// </summary>
    /// <param name="material">该槽已解析材质（null ⇒ 抛）。</param>
    /// <param name="slot">材质槽（错误定位用）。</param>
    /// <exception cref="InvalidOperationException">材质或声明的回退键缺失。</exception>
    public static string FallbackKeyOf(ResolvedMaterial? material, string slot)
    {
        if (material is null)
        {
            throw new InvalidOperationException($"surface-slot-material-missing: slot={slot}");
        }

        var fallbackKey = string.IsNullOrWhiteSpace(material.Fallback) ? material.FallbackUsed : material.Fallback;
        if (string.IsNullOrWhiteSpace(fallbackKey))
        {
            throw new InvalidOperationException(
                $"surface-slot-fallback-missing: slot={slot} material={material.MaterialId}");
        }

        return fallbackKey;
    }
}

/// <summary>
/// 一张卡片的**完整面**（Base + Dynamic + Chrome + FrameEdge 已在位图内合成）。
/// <para><see cref="Inherited"/> = 继承父面（不产面）；<see cref="Face"/> 为 null 且非继承 ⇒ 失败。</para>
/// <para>所有权：<see cref="Owned"/> = true（CPU 自有，由 Store 释放）；false = 借用（引擎帧泵）。</para>
/// </summary>
public sealed record SurfaceCardFace(
    string Key,
    Rectangle Bounds,
    string MaterialId,
    string MaterialKey,
    string Role,
    int Depth,
    Bitmap? Face,
    bool Owned,
    bool Inherited,
    string Fingerprint)
{
    /// <summary>
    /// 面矩形（宿主客户区 DIP；卡矩形 + 材质外扩 pad）。
    /// <para>指针影响判定必须用它，而不是 <see cref="Bounds"/>：光斑落到 pad 区同样改变该卡像素。</para>
    /// <para>默认 = <see cref="Bounds"/>（无 pad）；合成器在材质已知处显式给出。</para>
    /// </summary>
    public RectangleF FaceBoundsDip { get; init; } = Bounds;

    /// <summary>
    /// 本卡的**玻璃身份 × 像素承载方式**（显式三态；**由交付结算单写**）。
    /// <para>取值 = 槽规格 <see cref="SurfaceGlassSpec.Identity"/> 与材质像素
    /// <c>ResolvedMaterial.GlassIdentity</c> 的较弱一侧（见 <see cref="SurfaceGlassIdentityRules.Weaker"/>）。
    /// 因此「预合成不透明像素却声称玻璃」在构造期就被收敛为
    /// <see cref="SurfaceGlassIdentity.FlatOnly"/>，不可能出现「Glass=true 而像素是 flat_fill」。</para>
    /// <para>场景合成器据此决定「贴已烘面」还是「按遮罩采样下层」（Underlay）；
    /// 身份轴与需求轴分开：内容为空/平坦时 <c>EmitsBackdrop=false</c>，但本字段仍可为玻璃（染色/润边还要画）。</para>
    /// </summary>
    public SurfaceGlassIdentity Identity { get; init; }

    /// <summary>本卡是否声称玻璃（<see cref="Identity"/> 的兼容只读投影）。</summary>
    public bool Glass => Identity.IsGlass();

    /// <summary>
    /// 本卡像素是否已赶上本拍请求（面回执的投影；<c>false</c> = 引擎回读滞后，像素来自上一拍）。
    /// <para>这是**像素来源事实**，不是「请求规格」：它由交付层按回执唯一写入，
    /// 帧推进/跳过闸据此回答「屏上像素是否还是上一拍的」。</para>
    /// </summary>
    public bool PixelCurrent { get; init; } = true;

    /// <summary>本卡像素来源令牌（回执的 <see cref="SurfaceFacePixelSource"/> 词；诊断/落盘用）。</summary>
    public string PixelSource { get; init; } = "unreported";

    /// <summary>
    /// 缺面环节（**逐卡结构化归因**）：非缺面 = <see cref="SurfaceFaceAbsenceStage.Delivered"/>。
    /// <para>由交付结算唯一写入；快照/日志/恢复判据都读这一份，不再各自从聚合计数反推。</para>
    /// </summary>
    public SurfaceFaceAbsenceStage Absence { get; init; } = SurfaceFaceAbsenceStage.Delivered;

    /// <summary>缺面时的原始原因串（保留 <c>分类码|明细</c> 形态；非缺面为空）。</summary>
    public string AbsenceReason { get; init; } = string.Empty;

    /// <summary>
    /// 该缺面卡是否处于「已被逐槽禁用」的玻璃槽（**正交事实**，不覆盖 <see cref="Absence"/> 的上游环节）。
    /// <para>槽禁用是处置事实，上游是（未提交 / 已提交未读 / 回读被拒 / 建面失败）之一；
    /// 两者分开才能既保留上游分布，又不丢失「槽被禁用」这一恢复判据。</para>
    /// </summary>
    public bool AbsenceSlotDisabled { get; init; }

    /// <summary>缺面时的材质槽（定位用；非缺面为空）。</summary>
    public string AbsenceSlot { get; init; } = string.Empty;

    /// <summary>本面真实执行所用的统一材质文档（仅 CPU/模拟面；引擎面可为 null）。</summary>
    public SurfaceMaterialFrameDocument? FrameDocument { get; init; }


    /// <summary>继承条目（嵌套/叶子不产面）。</summary>
    /// <param name="card">卡片几何。</param>
    /// <param name="entry">装饰条目。</param>
    public static SurfaceCardFace Inherit(SurfaceCardGeometry card, SurfaceDecorEntry entry)
        => new(card.Key, card.BoundsDip, entry.MaterialSlot, entry.MaterialSlot, entry.Role, entry.Depth,
            null, false, true, "inherit:" + card.Key + ":" + entry.Tier);

    /// <summary>释放自有位图（借用帧不得释放）。</summary>
    public void Release()
    {
        if (Owned) Face?.Dispose();
    }
}

/// <summary>
/// 卡面「可见性」判据（R6 落像素契约的像素侧）：面已交付 ≠ 面有像素。
/// <para>把面与页场按固定网格抽样比较：全透明或与页场逐通道相同 ⇒ 视为**不可呈现**，
/// 载体不得把它当成本卡像素（否则就是 R4 双拍 0 差异的「画了等于没画」）。</para>
/// <para>只对 `Glass` 卡生效；非玻璃面允许与页场同色（实色面本来就是页色）。</para>
/// </summary>
public static class SurfaceFaceVisibility
{
    private const int Grid = 8;
    private const int ChannelTolerance = 3;
    private const int AlphaFloor = 8;

    /// <summary>面是否有可呈现像素（非全透明，且相对页场产生可测差异）。</summary>
    /// <param name="card">卡片面（Face 必须非 null）。</param>
    /// <param name="pageField">窗口页场（host 客户区像素；null ⇒ 只判透明度）。</param>
    /// <param name="viewport">视口（提供 DIP→px 比例）。</param>
    public static bool IsPresentable(SurfaceCardFace card, Bitmap? pageField, SurfaceViewport viewport)
    {
        // 面位图的**抽样**已收敛到 SampleOf：每张 Bitmap 只读取一次 GDI+，结果以不可变数组缓存，
        // UI 线程之后只读数组。这样既消除了「10Hz × 每拍 64 次跨线程读」的竞态窗口，
        // 也保证 GDI+ 的并发异常不会第二次出现。
        // 剩余两类失败（帧存储淘汰旧代 / 面被外部释放 / 参数无效）统一在下面一条出口降级为
        // 「不可呈现」，由调用方走模拟面自绘（AX.NoSilentOutlet 的显式降级档），绝不穿透 WmPaint。
        // InvalidOperationException 必须列入：GDI+ 在被另一线程使用时抛的正是
        // "Object is currently in use elsewhere"（Image.get_Width / Bitmap.GetPixel），
        // 漏掉它会让 UI 线程收到未处理异常（2026-12-03 实测 Executor_UIThreadException）。
        try
        {
            return IsPresentableCore(card, pageField, viewport);
        }
        catch (Exception ex) when (IsGdiFailure(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// GDI+ 不可用异常集（**唯一分类点**）：本类抽样与帧存储可用性判定共用。
    /// <para>三者同源：已释放（<see cref="ObjectDisposedException"/>/参数无效）与并发占用
    /// （<c>Object is currently in use elsewhere</c> ⇒ <see cref="InvalidOperationException"/>）
    /// 都表示「此刻不能读这张位图」，不是「面是空的」。禁在调用点各写一份 catch 列表 ——
    /// 2026-12-03 的 UI ThreadException 正是「一处补了、另一处没补」造成的穿透。</para>
    /// </summary>
    public static bool IsGdiFailure(Exception ex)
        => ex is ArgumentException or ObjectDisposedException or InvalidOperationException;

    /// <summary>
    /// 读取位图尺寸（**唯一探测实现**）：已释放 / 并发占用 / 参数无效 ⇒ false。
    /// <para>调用方（面可用性判定、页场可用性判定、WinForms 绘制回调）只读本方法，不得自行
    /// <c>try { _ = bmp.Width }</c> —— 各自实现的 catch 集必然漂移（2026-12-21
    /// <c>SkinDecorator.PaintShadowBands</c> 的 <c>Parameter is not valid.</c> UI 线程异常即由此穿透）。</para>
    /// </summary>
    public static bool TryGetSize(Bitmap? bitmap, out Size size)
    {
        size = Size.Empty;
        if (bitmap is null) return false;
        try
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            if (width <= 0 || height <= 0) return false;
            size = new Size(width, height);
            return true;
        }
        catch (Exception ex) when (IsGdiFailure(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// 位图当前是否可读（**唯一探测实现**）：已释放 / 并发占用 / 参数无效 ⇒ false。
    /// <para>调用方（面可用性判定、页场可用性判定）只读本方法，不得自行
    /// <c>try { _ = bmp.Width }</c> —— 各自实现的 catch 集必然漂移。</para>
    /// </summary>
    internal static bool IsUsable(Bitmap? bitmap) => TryGetSize(bitmap, out _);

    /// <summary>
    /// 面像素的不可变抽样（**每 Bitmap 只产一次**）。
    /// <para>为什么是抽样缓存而不是每次直接读：<c>Bitmap.Width/GetPixel</c> 是跨线程不安全的 GDI+ 调用，
    /// 合成线程还在使用面位图时，UI 线程的 WmPaint 里读它就会得到
    /// <c>Object is currently in use elsewhere</c>。把读取压到「面首次被判定时一次」，
    /// 之后所有帧都只读 <see cref="Grid"/> 数组，跨线程共享的是值而不是 GDI 对象。</para>
    /// <para>失败（并发/已释放/参数无效）⇒ <see cref="Ok"/> = false；调用方按「不可判定 ⇒ 不可呈现」处理，
    /// 不得把失败当成「面是空的」以外的任何结论（不猜、不默认通过）。</para>
    /// </summary>
    private sealed class FacePixels
    {
        internal FacePixels(bool ok, Color[] grid)
        {
            Ok = ok;
            Grid = grid;
        }

        internal bool Ok { get; }

        internal Color[] Grid { get; }
    }

    private static readonly ConditionalWeakTable<Bitmap, FacePixels> PixelSamples = new();

    private static FacePixels SampleOf(Bitmap bitmap)
    {
        if (PixelSamples.TryGetValue(bitmap, out var cached)) return cached;

        FacePixels sample;
        try
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            if (width < 2 || height < 2)
            {
                sample = new FacePixels(false, Array.Empty<Color>());
            }
            else
            {
                var grid = new Color[Grid * Grid];
                for (var gy = 0; gy < Grid; gy++)
                {
                    var fy = 1 + (gy * (height - 2)) / (Grid - 1);
                    for (var gx = 0; gx < Grid; gx++)
                    {
                        var fx = 1 + (gx * (width - 2)) / (Grid - 1);
                        grid[gy * Grid + gx] = bitmap.GetPixel(fx, fy);
                    }
                }

                sample = new FacePixels(true, grid);
            }
        }
        catch (Exception)
        {
            // 并发（Object is currently in use elsewhere）/ 已释放 / 参数无效：面不可判定。
            sample = new FacePixels(false, Array.Empty<Color>());
        }

        PixelSamples.AddOrUpdate(bitmap, sample);
        return sample;
    }

    private static bool IsPresentableCore(SurfaceCardFace card, Bitmap? pageField, SurfaceViewport viewport)
    {
        var face = card.Face;
        if (face is null) return false;

        var pixels = SampleOf(face);
        if (!pixels.Ok) return false;

        var scale = viewport.Scale > 0f ? viewport.Scale : 1f;
        var pageX = (int)Math.Round(card.Bounds.X * scale);
        var pageY = (int)Math.Round(card.Bounds.Y * scale);
        var pageW = (int)Math.Round(card.Bounds.Width * scale);
        var pageH = (int)Math.Round(card.Bounds.Height * scale);
        var comparable = pageField is not null && pageW > 0 && pageH > 0;

        var anyAlpha = false;
        var differs = false;

        for (var gy = 0; gy < Grid; gy++)
        {
            for (var gx = 0; gx < Grid; gx++)
            {
                var faceColor = pixels.Grid[(gy * Grid) + gx];
                if (faceColor.A > AlphaFloor) anyAlpha = true;

                if (!comparable) continue;

                var px = pageX + (gx * pageW) / (Grid - 1);
                var py = pageY + (gy * pageH) / (Grid - 1);
                if (px < 0 || py < 0 || px >= pageField!.Width || py >= pageField.Height) continue;

                var pageColor = pageField.GetPixel(px, py);
                if (Math.Abs(faceColor.R - pageColor.R) > ChannelTolerance
                    || Math.Abs(faceColor.G - pageColor.G) > ChannelTolerance
                    || Math.Abs(faceColor.B - pageColor.B) > ChannelTolerance)
                {
                    differs = true;
                }
            }
        }

        // 有页场可比较 ⇒ 以「相对页场有差异」为准；否则退化为「非全透明」。
        return comparable ? differs : anyAlpha;
    }
}

/// <summary>
/// 单卡合成请求（唯一输入形态；Composer 构造，后端只读）。
/// </summary>
/// <param name="Card">卡片几何。</param>
/// <param name="Decor">装饰条目。</param>
/// <param name="Plan">计划产物（材质唯一来源）。</param>
/// <param name="Light">窗口级光态。</param>
/// <param name="Facts">本帧渲染事实。</param>
/// <param name="Viewport">窗口视口。</param>
/// <param name="Budget">帧预算。</param>
/// <param name="Backdrop">窗口级背后纹理（可空）。</param>
/// <param name="WindowId">窗口标识。</param>
/// <param name="Plans">本帧计划会话（同卡同后端同背板事实只构建一次；null ⇒ 调用方未开帧会话，计划本地构建）。</param>
/// <param name="Materials">窗口级材质源（null ⇒ 回落进程级目录，迁移期行为不变）。</param>
public sealed record SurfaceBackendRequest(
    SurfaceCardGeometry Card,
    SurfaceDecorEntry Decor,
    SurfacePlanBundle Plan,
    SurfaceLightState? Light,
    SurfaceRenderFacts? Facts,
    SurfaceViewport Viewport,
    SurfaceFrameBudget Budget,
    SurfaceTextureFrame? Backdrop = null,
    string WindowId = "",
    SurfaceFramePlanSession? Plans = null,
    ISurfaceMaterialSource? Materials = null);

/// <summary>
/// 渲染后端（CPU / Engine 二选一；同一帧不得双跑）。
/// </summary>
public interface ISurfaceRenderBackend
{
    /// <summary>后端类别。</summary>
    SurfaceBackendKind Kind { get; }

    /// <summary>就绪态（未 Ready 不得调用）。</summary>
    PortStatus Status { get; }

    /// <summary>
    /// 产整窗页面场（前置条件不满足 ⇒ null；落笔抛异常 ⇒ 释放后上抛，调用方必须记账）。
    /// <para>null 与「抛异常」是两件事实：前者是「本后端不产页场」，后者是「产页场失败」，不得压成同一个空态。</para>
    /// </summary>
    Bitmap? RenderPageField(
        SurfaceDecorBundle decor,
        SurfaceViewport viewport,
        SurfaceLightState? light,
        SurfaceRenderFacts facts,
        SurfaceFrameBudget budget);

    /// <summary>产单卡完整面（失败 ⇒ false + reason）。</summary>
    bool TryRender(SurfaceBackendRequest request, out Bitmap? face, out string reason);

    /// <summary>
    /// 产单卡完整面并带回**缺面环节**（缺省实现按原因码分类；引擎后端覆盖为带帧泵账本结论的分类）。
    /// <para>成功时 <paramref name="absence"/> = <see cref="SurfaceFaceAbsenceStage.Delivered"/>。</para>
    /// </summary>
    bool TryRender(
        SurfaceBackendRequest request, out Bitmap? face, out string reason,
        out SurfaceFaceAbsenceStage absence)
    {
        var ok = TryRender(request, out face, out reason);
        absence = ok
            ? SurfaceFaceAbsenceStage.Delivered
            : SurfaceFaceAbsence.Classify(reason);
        return ok;
    }

    /// <summary>
    /// 产单卡完整面并带回**像素来源回执**（像素由哪一次请求渲染）。
    /// <para>缺省实现按「未上报」处理（内容等价）：只有能区分异步回读落后的后端才覆盖本方法。</para>
    /// </summary>
    bool TryRender(
        SurfaceBackendRequest request, out Bitmap? face, out string reason,
        out SurfaceFaceAbsenceStage absence, out SurfaceFaceReceipt receipt)
    {
        var ok = TryRender(request, out face, out reason, out absence);
        receipt = ok ? SurfaceFaceReceipt.Unreported(string.Empty) : SurfaceFaceReceipt.None;
        return ok;
    }

    /// <summary>
    /// 批量产面（**新增路径**）：与 <paramref name="requests"/> 同序，失败位为 null + 原因。
    /// <para>缺省实现逐卡调 <see cref="TryRender"/>（语义一致）；引擎后端覆盖为一次跨边界调用。</para>
    /// </summary>
    void TryRenderMany(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons)
    {
        for (var i = 0; i < requests.Count; i++)
        {
            TryRender(requests[i], out faces[i], out reasons[i]);
        }
    }

    /// <summary>
    /// 批量产面并带回逐卡缺面环节（缺省实现按原因码分类；引擎后端覆盖为带账本结论的分类）。
    /// <para>两个数组都与 <paramref name="requests"/> 同序；成功位为 <see cref="SurfaceFaceAbsenceStage.Delivered"/>。</para>
    /// </summary>
    void TryRenderMany(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons,
        SurfaceFaceAbsenceStage[] absences)
    {
        TryRenderMany(requests, faces, reasons);
        for (var i = 0; i < requests.Count; i++)
        {
            absences[i] = faces[i] is not null
                ? SurfaceFaceAbsenceStage.Delivered
                : SurfaceFaceAbsence.Classify(reasons[i]);
        }
    }

    /// <summary>
    /// 批量产面并带回逐卡**像素来源回执**（缺省实现逐卡取「未上报」，内容等价）。
    /// <para>三个数组都与 <paramref name="requests"/> 同序；失败位为 <see cref="SurfaceFaceReceipt.None"/>。</para>
    /// </summary>
    void TryRenderMany(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons,
        SurfaceFaceAbsenceStage[] absences, SurfaceFaceReceipt[] receipts)
    {
        TryRenderMany(requests, faces, reasons, absences);
        for (var i = 0; i < requests.Count; i++)
        {
            receipts[i] = faces[i] is not null
                ? SurfaceFaceReceipt.Unreported(string.Empty)
                : SurfaceFaceReceipt.None;
        }
    }
}

/// <summary>
/// 一轮聚拢溢出的帧级事实（Composer 的唯一输入集合）。
/// </summary>
/// <param name="Plan">计划产物。</param>
/// <param name="Decor">装饰产物。</param>
/// <param name="Light">窗口级光态。</param>
/// <param name="Pointer">指针输入。</param>
/// <param name="Budget">帧预算。</param>
/// <param name="Facts">渲染事实。</param>
/// <param name="Composition">合成能力。</param>
/// <param name="Viewport">窗口视口。</param>
public sealed record SurfaceGatherFrame(
    SurfacePlanBundle Plan,
    SurfaceDecorBundle Decor,
    SurfaceLightState? Light,
    SurfacePointerState Pointer,
    SurfaceFrameBudget Budget,
    SurfaceRenderFacts? Facts,
    SurfaceCompositionCapability Composition,
    SurfaceViewport Viewport)
{
    /// <summary>空帧事实（未装配；显式降级）。</summary>
    public static SurfaceGatherFrame Empty(SurfaceViewport viewport) => new(
        SurfacePlanBundle.Empty,
        SurfaceDecorBundle.Empty,
        null,
        SurfacePointerState.Unavailable,
        SurfaceFrameBudget.Default,
        null,
        SurfaceCompositionCapability.Unavailable,
        viewport);

    /// <summary>
    /// 回填本帧事实（**唯一回填点**：合成入口解析出 facts 后调用一次）。
    /// <para>为什么必须回填：窗口玻璃规格的唯一来源是本帧事实；若本帧事实只在局部变量里而 gather 仍为空，
    /// 逐卡规格会退回 <see cref="SurfaceGlassSpec.Opaque"/>，整帧静默失去玻璃（旧入口即此路径）。</para>
    /// </summary>
    /// <param name="facts">本帧渲染事实（不得为 null）。</param>
    public SurfaceGatherFrame WithFacts(SurfaceRenderFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return this with { Facts = facts };
    }

}
