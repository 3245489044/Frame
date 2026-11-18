#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;
using FrontEndDriven.Diagnostics;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>场景合成模式（受控词；由环境变量 <c>WF_SURFACE_SCENE_MODE</c> 选择）。</summary>
internal enum SurfaceSceneMode
{
    /// <summary>沿用既有卡面合成（默认；零行为变化）。</summary>
    Legacy = 0,

    /// <summary>新旧并行：旧路径出屏，新路径只比对。</summary>
    Shadow = 1,

    /// <summary>场景合成器出屏（需已注册 <see cref="ISurfaceCompositor"/>）。</summary>
    Takeover = 2,
}

/// <summary>
/// 整窗上屏与场景合成之间的**唯一接缝**（F5）：模式判定 / 合成器注册 / 合成 + 回填 / 影子比对。
/// <para>为什么需要接缝而不是把合成器 new 在宿主里：载体工程不允许引用 <c>Card.Surface</c>
/// （门禁 SF9：只允许 <c>Card.Surface.Contract</c>）。合成器必须由组合根注入，
/// 本类只持契约引用，因此「谁产像素」仍只有一个实现。</para>
/// <para>未注册合成器 ⇒ <see cref="SurfaceSceneCodes.CompositorAbsent"/> 并回退既有路径：
/// 「没接线」是可见事实，不是静默降级。</para>
/// </summary>
internal static class SurfaceScenePresentBridge
{
    private const string ModeVariable = "WF_SURFACE_SCENE_MODE";

    private static ISurfaceCompositor? _compositor;
    private static long _composedFrames;
    private static long _shadowFrames;
    private static long _shadowMaxDelta;
    private static long _absentReports;

    /// <summary>注册合成器（组合根调用一次；null = 注销）。</summary>
    /// <param name="compositor">合成器实现（CPU 参考实现或 GPU 后端）。</param>
    internal static void Register(ISurfaceCompositor? compositor) => Volatile.Write(ref _compositor, compositor);

    /// <summary>
    /// 解析合成器：显式注册优先；否则按组合根（<c>Share.SurfacePaint</c>）装配一次并缓存。
    /// <para>为什么允许自动装配：载体不得引用 <c>Card.Surface</c>（SF9），装配点只能在 <c>Share.SurfacePaint</c>；
    /// 若要求「先 Register」则每个宿主都要记得调一次，漏调即静默回退（正是要消灭的接线缺口）。</para>
    /// </summary>
    private static ISurfaceCompositor? ResolveCompositor()
    {
        var current = Volatile.Read(ref _compositor);
        if (current is not null) return current;

        var created = Strategy.SurfaceHosting.SurfaceSceneCompositorFactory.CreatePreferred();
        if (created is null) return null;

        var raced = Interlocked.CompareExchange(ref _compositor, created, null);
        return raced ?? created;
    }

    /// <summary>是否已装配合成器（诊断/门禁用；未显式注册时按组合根解析一次）。</summary>
    internal static bool HasCompositor => ResolveCompositor() is not null;

    /// <summary>本拍模式（每次读环境变量：运行期切换不需要重启，也不新增配置面）。</summary>
    internal static SurfaceSceneMode Mode => ParseMode(Environment.GetEnvironmentVariable(ModeVariable));

    /// <summary>场景合成上屏帧数（只增）。</summary>
    internal static long ComposedFrames => Interlocked.Read(ref _composedFrames);

    /// <summary>影子比对次数（只增）。</summary>
    internal static long ShadowFrames => Interlocked.Read(ref _shadowFrames);

    /// <summary>最近一次影子比对的最大通道差（诊断用）。</summary>
    internal static long ShadowMaxDelta => Interlocked.Read(ref _shadowMaxDelta);

    /// <summary>解析模式串（未知值 ⇒ <see cref="SurfaceSceneMode.Legacy"/>，不猜）。</summary>
    /// <param name="value">环境变量值。</param>
    internal static SurfaceSceneMode ParseMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return SurfaceSceneMode.Legacy;
        if (value.Trim().Equals("takeover", StringComparison.OrdinalIgnoreCase)) return SurfaceSceneMode.Takeover;
        if (value.Trim().Equals("shadow", StringComparison.OrdinalIgnoreCase)) return SurfaceSceneMode.Shadow;
        return SurfaceSceneMode.Legacy;
    }

    /// <summary>
    /// 由场景合成器产出整窗像素（takeover 模式）。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">合成输入（顺序即 Z 序）。</param>
    /// <param name="target">整窗目标位图（本拍将被整帧覆盖）。</param>
    /// <param name="pageBase">页底色。</param>
    /// <param name="code">失败原因码（成功为空串）。</param>
    /// <returns>是否已用场景合成器产出像素。</returns>
    internal static bool TryCompose(
        SurfaceFrameSnapshot? snapshot,
        IReadOnlyList<SurfaceComposedCard>? cards,
        Bitmap? target,
        Color pageBase,
        out string code)
        => TryCompose(snapshot, cards, target, pageBase, controlOf: null, out code);

    /// <summary>
    /// 由场景合成器产出整窗像素（含卡键→控件映射，用于文字入层）。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">合成输入（顺序即 Z 序）。</param>
    /// <param name="target">整窗目标位图。</param>
    /// <param name="pageBase">页底色。</param>
    /// <param name="controlOf">卡键 → 控件（灰度文字入层用；null ⇒ 不收集）。</param>
    /// <param name="code">失败原因码（成功为空串）。</param>
    internal static bool TryCompose(
        SurfaceFrameSnapshot? snapshot,
        IReadOnlyList<SurfaceComposedCard>? cards,
        Bitmap? target,
        Color pageBase,
        Func<string, Control?>? controlOf,
        out string code)
    {
        code = string.Empty;
        if (Mode != SurfaceSceneMode.Takeover)
        {
            code = "scene-mode-legacy";
            return false;
        }

        var compositor = ResolveCompositor();
        if (compositor is null || target is null)
        {
            code = SurfaceSceneCodes.CompositorAbsent;
            Interlocked.Increment(ref _absentReports);
            return false;
        }

        var warnings = new List<string>();
        var scene = WinFormsSceneBuilder.Build(snapshot, cards, target.Size, pageBase, warnings, controlOf);
        if (scene is null)
        {
            code = warnings.Count > 0 ? warnings[0] : SurfaceSceneCodes.SceneBuildIncomplete;
            return false;
        }

        var result = compositor.Compose(scene, new SurfaceComposeOptions());
        if (!result.IsUsable || result.Frame is null)
        {
            code = result.Warnings.Count > 0 ? result.Warnings[0] : SurfaceSceneCodes.SceneInvalid;
            return false;
        }

        if (!SurfaceRasterFrames.Blit(result.Frame, target, out var blitCode))
        {
            code = blitCode;
            return false;
        }

        Interlocked.Increment(ref _composedFrames);
        FrontEndDrivenLog.Log("surface.scene.takeover", new
        {
            layers = scene.Layers.Count,
            version = scene.SceneVersion,
            width = target.Width,
            height = target.Height,
            warnings = warnings.Count,
            composedFrames = ComposedFrames,
        });

        return true;
    }

    /// <summary>
    /// 影子比对（shadow 模式）：新合成与旧路径整窗图逐点抽样比较，**不写屏幕**。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">合成输入。</param>
    /// <param name="legacyTarget">旧路径刚产出的整窗图。</param>
    /// <param name="pageBase">页底色。</param>
    internal static void TryShadow(
        SurfaceFrameSnapshot? snapshot,
        IReadOnlyList<SurfaceComposedCard>? cards,
        Bitmap? legacyTarget,
        Color pageBase)
        => TryShadow(snapshot, cards, legacyTarget, pageBase, controlOf: null);

    /// <summary>
    /// 影子比对（shadow 模式，含卡键→控件映射）：新合成与旧路径整窗图逐点抽样比较，**不写屏幕**。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">合成输入。</param>
    /// <param name="legacyTarget">旧路径刚产出的整窗图。</param>
    /// <param name="pageBase">页底色。</param>
    /// <param name="controlOf">卡键 → 控件。</param>
    internal static void TryShadow(
        SurfaceFrameSnapshot? snapshot,
        IReadOnlyList<SurfaceComposedCard>? cards,
        Bitmap? legacyTarget,
        Color pageBase,
        Func<string, Control?>? controlOf)
    {
        if (Mode != SurfaceSceneMode.Shadow || legacyTarget is null) return;

        var compositor = ResolveCompositor();
        if (compositor is null)
        {
            if (Interlocked.Exchange(ref _absentReports, 1) == 0)
            {
                FrontEndDrivenLog.Log(
                    "surface.scene.shadow_unavailable",
                    SurfaceSceneCodes.CompositorAbsent + ":shadow");
            }

            return;
        }

        var warnings = new List<string>();
        var scene = WinFormsSceneBuilder.Build(snapshot, cards, legacyTarget.Size, pageBase, warnings, controlOf);
        if (scene is null) return;

        var result = compositor.Compose(scene, new SurfaceComposeOptions());
        if (!result.IsUsable || result.Frame is null) return;

        var report = SurfaceSceneShadowComparer.Compare(legacyTarget, result.Frame);
        Interlocked.Increment(ref _shadowFrames);
        Interlocked.Exchange(ref _shadowMaxDelta, report.MaxChannelDelta);

        FrontEndDrivenLog.Log("surface.scene.shadow", new
        {
            layers = scene.Layers.Count,
            samples = report.SampleCount,
            maxDelta = report.MaxChannelDelta,
            meanDelta = Math.Round(report.MeanDelta, 3),
            detail = report.Detail,
            shadowFrames = ShadowFrames,
        });
    }
}
