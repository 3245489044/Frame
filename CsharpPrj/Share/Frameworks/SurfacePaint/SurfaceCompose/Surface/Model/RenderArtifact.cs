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

/// <summary>空产物（未装配/投影失败；失败原因在 <see cref="Failures"/> 可见）。</summary>
public sealed record EmptyRenderArtifact(
    RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);
