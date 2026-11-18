#nullable enable

namespace Share.Conversation.Rendering;

/// <summary>分组/摘要文案与格式（宿主经 loc 声明注入；未注入取零领域词的 ASCII 默认）。</summary>
public sealed record FrameGroupLabels(
    string Lead,
    string Iteration,
    string Trailer,
    string Trace,
    string PostTrailer,
    string Other,
    string SessionScope = "session",
    string RoundTitleFormat = "round {0}",
    string OperationPanelTitle = "operations",
    string LeadSummaryFormat = "{0} · {1} items",
    string AttachLabel = "process",
    string AttachSummaryFormat = "{0} · {1} items ({2})",
    string AttachGroupCountFormat = "{0} {1}",
    string AttachSummaryFramesFormat = " · {0} frames",
    string AttachSummaryTextFormat = " · {0} text",
    string PostTrailerFormat = "{0} (post)",
    string DegradedFormat = "render degraded: {0}")
{
    /// <summary>通用默认（零领域词；领域标签/中文由宿主覆盖）。</summary>
    public static readonly FrameGroupLabels Default =
        new("lead", "iteration {0}", "trailer", "trace", "post", "other");
}
