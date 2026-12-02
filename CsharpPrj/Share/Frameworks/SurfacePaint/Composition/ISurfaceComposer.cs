#nullable enable

using Share.SurfacePaint.Carrier;

namespace Share.SurfacePaint.Composition;

/// <summary>
/// 单张 face 的像素生产者（载体/后端端口；本层不关心它怎么画）。
/// <para>契约：生产者只返回 Form / 像素 / 材质 / 档位；<see cref="SurfaceFace.Revision"/> 与
/// <see cref="SurfaceFace.Window"/> 由合成器盖章，生产者不得自造第二份修订身份。</para>
/// </summary>
public interface ISurfaceFaceProducer
{
    /// <summary>产一张 face（未命中缓存时调用）。失败必须抛出或返回降级面（降档由 <see cref="SurfaceFace.Step"/> 体现），不得静默返回默认值。</summary>
    SurfaceFace Produce(in SurfaceComposeRequest request);
}

/// <summary>
/// face 修订/缓存层（一个窗口一个实例；接口签名见设计稿 §2）。
/// <para><b>生产入口裁决</b>：本层的唯一生产合成入口是
/// <see cref="Share.SurfacePaint.Hosting.SurfaceFrameComposer"/>；本接口目前**未接入生产链**（仅测试直接调用），
/// 属实验性组件，不得作为第二个窗口合成入口与 <c>SurfaceFrameComposer</c> 并行调用。</para>
/// <para>职责边界：只做 face 身份（修订键）、缓存命中、失效与脏区裁剪；
/// 不采样背板、不算模糊、不解析材质、不落笔。像素由 <see cref="ISurfaceFaceProducer"/> 产出。</para>
/// <para>目标：同一拍里输入等价的 face 直接复用，消除「每拍整窗重建」与「无效合成」。</para>
/// </summary>
public interface ISurfaceComposer
{
    /// <summary>合成（或复用）一张 face；同修订键命中缓存时不调用生产者。</summary>
    /// <param name="request">单张 face 的合成请求。</param>
    SurfaceFace Compose(in SurfaceComposeRequest request);

    /// <summary>失效该窗口的缓存（范围语义见 <see cref="SurfaceInvalidationScope"/> 与本层策略）。</summary>
    /// <param name="window">窗口作用域（必须与合成器所属窗口一致）。</param>
    /// <param name="scope">失效范围。</param>
    void Invalidate(in WindowSurfaceKey window, SurfaceInvalidationScope scope);
}
