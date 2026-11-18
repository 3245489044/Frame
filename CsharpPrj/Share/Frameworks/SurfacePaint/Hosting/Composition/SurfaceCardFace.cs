#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Card.Contract.Plan;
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

        if (material is null)
        {
            throw new InvalidOperationException($"surface-slot-material-missing: slot={slot.Slot}");
        }

        var fallbackKey = string.IsNullOrWhiteSpace(material.Fallback) ? material.FallbackUsed : material.Fallback;
        if (string.IsNullOrWhiteSpace(fallbackKey))
        {
            throw new InvalidOperationException(
                $"surface-slot-fallback-missing: slot={slot.Slot} material={material.MaterialId}");
        }

        return window.WithoutBackdrop(fallbackKey, slot.Reason);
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
    /// 本卡是否为玻璃面（**由合成器单写**：该槽解析出的 <c>SurfaceGlassSpec</c> 非空 ⇒ true）。
    /// <para>为什么必须由合成器写：玻璃判定读的是逐槽材质/档位声明，载体侧再判一次就是第二实现；
    /// 场景合成器据此决定「贴已烘面」还是「按遮罩采样下层」（Underlay）。</para>
    /// </summary>
    public bool Glass { get; init; }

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
