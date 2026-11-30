#nullable enable

using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 一次载体渲染的类型化产物（载体无关形态；禁 <c>object?</c> 跨层返回）。
/// <para>归属 = SurfacePaint（与 <see cref="RenderPlan"/>/<see cref="RenderDiagnostics"/> 同程序集、同命名空间）；
/// 本层只承载**不依赖 UI 节点类型**的三型（Text / Headless / Empty）。节点树与 WinForms 产物分别在
/// <c>UiBackend</c> 与宿主侧派生（依赖方向：SurfacePaint 不引用 Plate.HtmlViewer / FrontEndDriven）。</para>
/// </summary>
public abstract record RenderArtifact(
    RenderPlan Plan,
    RenderDiagnostics Diagnostics,
    IReadOnlyList<string> Failures);

/// <summary>文本载体产物。</summary>
public sealed record TextRenderArtifact(
    string Text, RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);

/// <summary>Headless 载体产物（报告文本）。</summary>
public sealed record HeadlessRenderArtifact(
    string Report, RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);

/// <summary>
/// 家族载体产物（scene 等非节点/非 WinForms 形态的唯一跨层点）。
/// <para>本层只承载「已由家族纯投影产出」的载荷；消费方必须模式匹配 <see cref="Payload"/>
/// （匹配不到 ⇒ 回退，禁把任意 object 当已解析产物）。</para>
/// <para>为什么不在本层拆成强类型：家族由宿主注册（<c>RegisterFamily</c>），
/// 机制层不得反向依赖具体家族类型；强类型在注册边界由委托签名保证。</para>
/// </summary>
public sealed record FamilyRenderArtifact(
    string Family, object? Payload, RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);

/// <summary>空产物（未装配/投影失败；失败原因在 <see cref="Failures"/> 可见）。</summary>
public sealed record EmptyRenderArtifact(
    RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);
