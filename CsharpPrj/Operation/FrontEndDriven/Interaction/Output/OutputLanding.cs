#nullable enable

using FrameworkAbstractions.Controls;
using UiBackend.Abstractions;

namespace FrontEndDriven.ControlInteraction.Output;

/// <summary>函数结果落地形态（单一分类点）。</summary>
public enum OutputKind
{
    /// <summary>可写控件的文本（string 原样，或 IControlValue 的序列化结果）。</summary>
    Text,

    /// <summary>无产物（null / 空文本）：无写语义，不计失败。</summary>
    Empty,

    /// <summary>非文本产物（含需页面写者的 RenderOutput 计划）：不写，由调用方显式归因。</summary>
    Unsupported
}

/// <summary>分类结果；<see cref="Text"/> 仅在 <see cref="Kind"/> = <see cref="OutputKind.Text"/> 时有效。</summary>
public readonly record struct OutputPayload(OutputKind Kind, string? Text);

/// <summary>
/// 函数结果 → 控件写回的**唯一分类点**：exec/init 通道与事件绑定通道共用。
/// 取代「一通道只认 string、另一通道 ToString()」的双契约——同一结果在两条通道得到同一文本或同一失败。
/// </summary>
public static class OutputLanding
{
    /// <summary>
    /// 分类：string 原样；IControlValue 走 Serialize（ListData → \n 连接，listview 内容语义）；
    /// RenderOutput 取 Text（与原 ToString 等价），带计划者归 Unsupported（计划需页面/区域写者，不能降级成文本）；
    /// 其余类型 Unsupported（禁 ToString 兜底出类型名）。
    /// </summary>
    public static OutputPayload Classify(object? output) => output switch
    {
        null => new OutputPayload(OutputKind.Empty, null),
        string text => FromText(text),
        RenderOutput { HasPlan: true } => new OutputPayload(OutputKind.Unsupported, null),
        RenderOutput render => FromText(render.Text),
        IControlValue value => FromText(value.Serialize()),
        _ => new OutputPayload(OutputKind.Unsupported, null)
    };

    private static OutputPayload FromText(string? text)
        => string.IsNullOrEmpty(text)
            ? new OutputPayload(OutputKind.Empty, null)
            : new OutputPayload(OutputKind.Text, text);
}
