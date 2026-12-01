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
    IGatherModule HostModule);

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
            new SurfaceFoundationGatherModule(view, BuildFoundationSources()),
            new SurfaceComposeGatherModule(
                view,
                point.State,
                () => point.LastInput()?.Viewport ?? SurfaceViewport.Empty,
                () => SurfaceAmbientScene.Enabled));
    }

    /// <summary>
    /// 宿主事实取数源（**只读基础层**）。
    /// <para>本聚拢点归 Strategy 持有，拿不到窗口覆盖层（<see cref="SurfaceHostFactOverlay"/> 属 Operation）；
    /// 因此这里读 <see cref="SurfaceHostFacts.Current"/> 即「进程级声明」，不含窗口运行期覆盖。
    /// 让本点位注入窗口事实源 = 待协调项（不在本批事实层重构范围）。</para>
    /// </summary>
    private static SurfaceFoundationSources BuildFoundationSources()
        => new(
            static () => SurfaceHostFacts.Current.Composition,
            static () => SurfaceHostFacts.Current.Backdrop.FromTextureFrame(),
            static () => SurfaceHostFacts.Current.Budget,
            static () => SurfaceLightReader.Read().Frame,
            static () => SurfaceHostFacts.Glass(),
            SurfaceLightReader.LastReason,
            static () => SurfaceLightReader.Read());
}
