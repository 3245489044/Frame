#nullable enable

using Modules.CapabilityResolution;

namespace Share.SurfacePaint.Hosting.Composition;

/// <summary>
/// 宿主合成面（本批只做 A=255 的实心玻璃面）：fill 叠到父链不透明底。
/// <para>属性通道不能承载 alpha，所有 alpha 必须在这里单点落成 A=255；绘制通道不经过本类。</para>
/// <para>载体无关：只含整数与封闭枚举；<see cref="Step"/> 的档位词表由能力解析层单源提供。</para>
/// </summary>
/// <param name="Argb">不透明 ARGB。</param>
/// <param name="SourceMaterial">来源材质 id。</param>
/// <param name="Step">回落梯度步。</param>
/// <param name="Revision">宿主链底色/DPI 摘要（变更即失效）。</param>
public sealed record SurfaceSolidFace(
    int Argb,
    string SourceMaterial,
    SurfaceFallbackStep Step,
    int Revision)
{
    /// <summary>
    /// 基色来源层（结构化事实：日志/诊断据此区分「合成图 / 真磨砂 / 磨砂页场 / 父链不透明底」）。
    /// <para>默认 <see cref="SurfaceBehindSource.Opaque"/>：未显式赋值时不得被读成「磨砂生效」。</para>
    /// </summary>
    public SurfaceBehindSource Source { get; init; } = SurfaceBehindSource.Opaque;
}

/// <summary>属性通道基色的来源层（封闭枚举；与磨砂取样链同序）。</summary>
public enum SurfaceBehindSource
{
    /// <summary>父链不透明底 / 页底色（确定性下界）。</summary>
    Opaque = 0,

    /// <summary>本窗合成图局部均值。</summary>
    Composite = 1,

    /// <summary>背板内容层（真磨砂）。</summary>
    Content = 2,

    /// <summary>声明页场（磨砂页场；低频背景，不等于有内容）。</summary>
    PageField = 3,
}
