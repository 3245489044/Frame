#nullable enable

using System.Collections.Generic;
using Card.Surface.Composition;
using Card.Surface.Contract.Scene;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 场景合成器的**唯一装配点**（组合根）：把 <c>Card.Surface</c> 的实现装配成
/// <see cref="ISurfaceCompositor"/> 交给载体。
/// <para>为什么装配点在本层：载体（<c>FrontEndDriven</c>）不得直接引用 <c>Card.Surface</c>
/// （门禁 SF9：只允许 <c>Card.Surface.Contract</c>），而 Share 层出口规则也不允许引实现工程；
/// 本层是两者都能看见的最近公共点，对外只暴露契约类型 ⇒ 「谁产像素」仍只有一处实现。</para>
/// <para>为什么默认返回 CPU：CPU 是行为真源；GPU 后端缺席时返回 <c>gpu-unavailable</c>，
/// 不得让装配层悄悄用 CPU 冒充 GPU（那会让健康面显示 GPU 已接管）。</para>
/// </summary>
public static class SurfaceSceneCompositorFactory
{
    /// <summary>CPU 参考实现（行为真源）。</summary>
    public static ISurfaceCompositor CreateCpu() => new CpuSurfaceSceneCompositor();

    /// <summary>GPU 合成器（后端为 null ⇒ 每次合成返回 <see cref="SurfaceSceneCodes.GpuUnavailable"/>）。</summary>
    /// <param name="backend">设备后端。</param>
    public static ISurfaceCompositor CreateGpu(ISurfaceGpuBackend? backend)
        => new GpuSurfaceSceneCompositor(backend);

    /// <summary>首选实现（当前 = CPU；GPU 就绪后在此切换，调用方不变）。</summary>
    public static ISurfaceCompositor CreatePreferred() => CreateCpu();

    /// <summary>
    /// 文本排版入口（**委托**，不新增第二份实现）：换行/对齐/行高/省略号唯一实现仍在
    /// <c>Card.Surface.Text.SurfaceTextLayout</c>。
    /// <para>为什么放在本层：载体不得引用 <c>Card.Surface</c>（SF9），而文字入层必须先排版；
    /// 本层是唯一同时看得见实现与载体的地方。</para>
    /// </summary>
    /// <param name="shaper">整形端口。</param>
    /// <param name="run">文本段（含可用宽度）。</param>
    /// <param name="lineHeightPx">行高（像素；&lt;=0 ⇒ 取字形高）。</param>
    /// <param name="alignment">对齐。</param>
    /// <param name="scale">DIP → 像素缩放。</param>
    /// <param name="glyphs">结果字形。</param>
    /// <param name="code">原因码。</param>
    public static bool TryLayoutText(
        ITextShaper shaper, SurfaceTextRun run, float lineHeightPx,
        SurfaceTextAlignment alignment, float scale,
        out IReadOnlyList<SurfaceTextGlyph> glyphs, out string code)
        => Card.Surface.Text.SurfaceTextLayout.TryLayout(
            shaper, run, run.MaxWidthPx, lineHeightPx, alignment, scale, out glyphs, out code);
}
