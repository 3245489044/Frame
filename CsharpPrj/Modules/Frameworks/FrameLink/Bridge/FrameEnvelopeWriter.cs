#nullable enable

using System.Globalization;
using System.Text;
using Modules.Frameworks.FrameLink.Wire;

namespace Modules.Frameworks.FrameLink.Bridge;

/// <summary>
/// 一帧控制面信封的通用字段（**顺序即线格式**）：尺寸/身份/两条共享段名/可选扩展位。
/// <para>字段集合只此一处：单卡与批量卡共用同一序列化，批量只多一个 <c>itemsOffset</c>。</para>
/// </summary>
/// <param name="Width">渲染宽（像素）。</param>
/// <param name="Height">渲染高（像素）。</param>
/// <param name="Dpi">DPI。</param>
/// <param name="FrameToken">帧 token（内容身份）。</param>
/// <param name="LightToken">光 token（光场身份）。</param>
/// <param name="Quality">质量档。</param>
/// <param name="ItemsShm">绘制项段名。</param>
/// <param name="ItemCount">绘制项条数。</param>
/// <param name="OutputShm">预建输出段名（null ⇒ 不写该字段，引擎自建）。</param>
/// <param name="ItemsOffset">批量卡在共用 items 段中的起始下标（null ⇒ 单卡，隐含 0）。</param>
/// <param name="GlassBlurSigmaDip">本帧玻璃声明 σ（null ⇒ 不写该字段）。</param>
public readonly record struct FrameEnvelopeFields(
    int Width,
    int Height,
    int Dpi,
    string FrameToken,
    string LightToken,
    string Quality,
    string ItemsShm,
    int ItemCount,
    string? OutputShm = null,
    int? ItemsOffset = null,
    float? GlassBlurSigmaDip = null)
{
    /// <summary>
    /// 生产者身份（卡级、跨拍稳定；空 ⇒ 不写该字段）。
    /// 有值时引擎把它原样挂在回读帧上，读取方可按 owner 认领，而不必逐字符比对内容 token。
    /// </summary>
    public string Subject { get; init; } = string.Empty;
}

/// <summary>
/// 控制面信封的**唯一序列化点**：拼出 <c>"width":…,"height":…,…</c>（不含首尾大括号，由调用方拼 <c>{…}</c>）。
/// <para>字段名、顺序与数值格式是线格式的一部分：改动即跨 ALC 契约变更，必须同步引擎侧解析器。</para>
/// </summary>
public static class FrameEnvelopeWriter
{
    /// <summary>把信封字段追加到 JSON 构建器（前置逗号约定：第一段不带前导逗号，后续均带）。</summary>
    public static void Append(StringBuilder builder, in FrameEnvelopeFields fields)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Append("\"width\":").Append(fields.Width);
        builder.Append(",\"height\":").Append(fields.Height);
        builder.Append(",\"dpi\":").Append(fields.Dpi);
        builder.Append(",\"frameToken\":\"").Append(JsonText.Escape(fields.FrameToken)).Append('"');
        builder.Append(",\"lightToken\":\"").Append(JsonText.Escape(fields.LightToken)).Append('"');
        builder.Append(",\"quality\":\"").Append(JsonText.Escape(fields.Quality)).Append('"');
        builder.Append(",\"itemsShm\":\"").Append(JsonText.Escape(fields.ItemsShm)).Append('"');
        if (fields.ItemsOffset is { } offset)
        {
            builder.Append(",\"itemsOffset\":").Append(offset);
        }

        builder.Append(",\"itemCount\":").Append(fields.ItemCount);
        if (!string.IsNullOrEmpty(fields.OutputShm))
        {
            // 预建输出段（与批量入口同一协议字段）：省掉引擎侧每帧一次发布段新建。
            builder.Append(",\"outShm\":\"").Append(JsonText.Escape(fields.OutputShm)).Append('"');
        }

        // 玻璃声明 σ 与预算分开：预算是上限，声明是幅度；引擎按 min(两者) 烘焙。
        if (fields.GlassBlurSigmaDip is { } sigma)
        {
            builder.Append(",\"glassBlurSigma\":")
                .Append(sigma.ToString("F2", CultureInfo.InvariantCulture));
        }

        // 生产者身份：只在有值时写，旧调用方与旧黄金样本的线格式逐位不变。
        if (!string.IsNullOrEmpty(fields.Subject))
        {
            builder.Append(",\"subject\":\"").Append(JsonText.Escape(fields.Subject)).Append('"');
        }
    }
}
