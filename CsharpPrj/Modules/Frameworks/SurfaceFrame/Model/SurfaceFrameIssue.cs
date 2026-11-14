#nullable enable

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 帧计划级问题（稳定码 + 明细）：替代载体侧各自的降级结构，保证执行器零载体依赖。
/// </summary>
/// <param name="Code">稳定码（受控词；空串不允许）。</param>
/// <param name="Detail">明细（上下文/参数名/原因文本）。</param>
/// <param name="Subject">主体（槽/卡键；帧级 ⇒ null）。</param>
public sealed record SurfaceFrameIssue(string Code, string Detail, string? Subject = null);
