#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// CPU 分层裁片的采样契约产出（**唯一产出点**）：只读 <see cref="SurfaceLayerComposite"/> 的既有面，
/// 不改变累加器语义，也不参与排序。
/// <para>调用方必须传入「本次裁片实际使用的」版本与采样集合（与 <c>Crop</c> 同源），本类不重算几何与版本。</para>
/// </summary>
public static class SurfaceBackdropScopeFactory
{
    /// <summary>
    /// 由累加器当前内容版本 + 已叠入卡键构造可枚举契约；四要素任一缺失或含自身 ⇒ 显式不可用（禁静默）。
    /// </summary>
    /// <param name="composite">分层累加器（只读其版本）。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图键。</param>
    /// <param name="subject">本卡键。</param>
    /// <param name="sampledKeys">本次裁片覆盖到的已叠入卡键（有序）。</param>
    /// <param name="clip">裁剪矩形（屏幕 DIP）。</param>
    /// <param name="dpi">裁剪 DPI。</param>
    /// <param name="freezeStage">冻结时刻（帧级阶段名）。</param>
    public static SurfaceBackdropScope FromComposite(
        SurfaceLayerComposite composite,
        string carrier,
        string view,
        string subject,
        IReadOnlyList<string> sampledKeys,
        SurfaceLightCoverage clip,
        int dpi,
        string freezeStage)
    {
        if (composite is null) throw new ArgumentNullException(nameof(composite));
        if (sampledKeys is null) throw new ArgumentNullException(nameof(sampledKeys));

        return FromLayered(
            carrier, view, subject, composite.Version, sampledKeys, clip, dpi, freezeStage);
    }

    /// <summary>
    /// 纯函数形态（供无累加器句柄的调用方使用）：四要素任一缺失或含自身 ⇒ 显式不可用。
    /// </summary>
    public static SurfaceBackdropScope FromLayered(
        string carrier,
        string view,
        string subject,
        long version,
        IReadOnlyList<string> sampledKeys,
        SurfaceLightCoverage clip,
        int dpi,
        string freezeStage)
    {
        if (sampledKeys is null) throw new ArgumentNullException(nameof(sampledKeys));

        var scope = SurfaceBackdropScope.Cpu(
            carrier, view, subject, version, sampledKeys, clip, dpi, freezeStage);
        if (version <= 0L || !scope.IsDeclared)
        {
            return SurfaceBackdropScope.Unavailable(carrier, view, subject, "backdrop-scope-undeclared");
        }

        return scope.SelfExcluded(subject)
            ? scope
            : SurfaceBackdropScope.Unavailable(carrier, view, subject, "backdrop-scope-self-feedback");
    }
}
