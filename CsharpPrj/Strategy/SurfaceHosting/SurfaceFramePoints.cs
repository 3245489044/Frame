#nullable enable

using System;
using Modules.Gather;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Gather;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace Strategy.SurfaceHosting;

/// <summary>窗口帧聚拢点上下文（Frame 侧装配依赖：采集/指针/宿主子模块）。</summary>
internal sealed record SurfaceFramePointContext(
    SurfaceFrameContext State,
    Func<SurfaceFrameInput?> Capture,
    Func<SurfaceFrameInput?> LastInput,
    ISurfacePointerSource PointerSource,
    IGatherModule HostModule,
    ISurfaceHostFactSource? Facts);

/// <summary>
/// 窗口帧视图契约（跨宿主单源常量；真源仍是 <c>gather-views.ushar</c> 的 <c>render-frame</c>）。
/// <para>宿主与 Frame 都引用本常量，禁各自再写字面量（否则视图键漂移只在运行期以 0 帧暴露）。</para>
/// </summary>
public static class SurfaceFrameContract
{
    /// <summary>窗口帧视图键。</summary>
    public const string ViewId = "render-frame";
}

/// <summary>
/// Frame 侧聚拢点登记（**窗口帧唯一装配表**）：<c>ui.render-frame</c> 的子模块组合在此闭合。
/// <para>宿主子模块（plan/policy/caps）由 <see cref="ISurfaceFrameModuleSource"/> 提供——
/// 其依赖（声明面 Provider / 选择态）在 Projects 侧，Exception 不搬进 Frame（避免新中间层）。</para>
/// </summary>
internal static class SurfaceFramePoints
{
    /// <summary>聚拢点身份。</summary>
    internal const string PointId = "ui.render-frame";

    /// <summary>窗口帧视图键（单源 = <see cref="SurfaceFrameContract.ViewId"/>）。</summary>
    internal const string ViewId = SurfaceFrameContract.ViewId;

    /// <summary>全部登记（当前仅窗口帧一个点）。</summary>
    internal static GatherPointCatalog All { get; } = new(new[]
    {
        new GatherPointRegistration(
            PointId,
            new[] { ViewId },
            "Strategy.SurfaceHosting",
            null,
            static (view, context) => Create(view, context)),
    });

    private static IGatherModule Create(GatherViewSpec view, object? context)
    {
        var point = context as SurfaceFramePointContext
                    ?? throw new GatherClosureViolationException(
                        $"聚拢点 '{PointId}' 上下文类型不匹配（期望 {nameof(SurfaceFramePointContext)}，实际 {context?.GetType().Name ?? "null"}）");

        return new CompositeGatherModule(
            "surface-window-frame",
            point.HostModule,
            new SurfaceFrameGatherModule(view, point.Capture, point.State),
            new SurfacePointerGatherModule(view, point.PointerSource),
            new SurfaceFoundationGatherModule(view, BuildFoundationSources(point.Facts)),
            new SurfaceComposeGatherModule(
                view,
                point.State,
                () => point.LastInput()?.Viewport ?? SurfaceViewport.Empty,
                () => SurfaceAmbientScene.Enabled));
    }

    /// <summary>
    /// 宿主事实取数源（**同一寻址入口**）：注入窗口源后三域与帧事实同源；
    /// 未注入时由 <see cref="SurfaceFactReader"/> 回落进程级基础层。
    /// </summary>
    private static SurfaceFoundationSources BuildFoundationSources(ISurfaceHostFactSource? facts)
        => new(
            static () => SurfaceCompositionCapability.Unavailable,
            static () => SurfaceBackdropFrame.Unavailable,
            static () => SurfaceFrameBudget.Default,
            static () => SurfaceLightReader.Read().Frame,
            SurfaceLightReader.LastReason,
            static () => SurfaceLightReader.Read(),
            () =>
            {
                // 一次读合并快照，三域切片共用（同一 gather 阶段只读一次）。
                var snapshot = SurfaceFactReader.Read(facts);
                return new SurfaceFoundationFacts(
                    snapshot.Composition, snapshot.Backdrop.FromTextureFrame(), snapshot.Budget);
            });
}
