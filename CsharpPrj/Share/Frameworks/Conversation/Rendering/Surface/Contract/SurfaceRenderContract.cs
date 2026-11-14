#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>契约层的 alpha 兑现语义（与载体实现无关的受控词）。</summary>
public enum SurfaceAlphaComposition
{
    /// <summary>保留 alpha，由合成侧决定混合。</summary>
    Preserve,

    /// <summary>预合成为不透明（A=255）；与 <see cref="SurfaceFacePixel.Glass"/> 互斥。</summary>
    PrecompositeOpaque,
}

/// <summary>契约层的背板兑现形态（唯一受控词）。</summary>
public enum SurfaceBackdropPresentation
{
    /// <summary>无背板（实心/不承接 backdrop）。</summary>
    None,

    /// <summary>近似兑现（半透明填充等），不等于模糊。</summary>
    Emulated,

    /// <summary>真模糊（需要像素源）。</summary>
    Blurred,
}

/// <summary>一面最终能画什么的判定（与载体无关）。</summary>
public enum SurfaceFacePixel
{
    /// <summary>按玻璃兑现。</summary>
    Glass,

    /// <summary>玻璃只是近似兑现（能力不足）。</summary>
    EmulatedGlass,

    /// <summary>实心面。</summary>
    Solid,

    /// <summary>载体不支持。</summary>
    Unsupported,
}

/// <summary>一帧活性被阻断的类别（取代单字段 <c>lastBlockedReason</c> 的语义挤压）。</summary>
public enum SurfaceBlockedKind
{
    /// <summary>未被阻断。</summary>
    None,

    /// <summary>排队等待（源在位，只是没轮到）。</summary>
    QueueWait,

    /// <summary>执行超时。</summary>
    ExecTime,

    /// <summary>UI 未给机会（唯一允许升级为「帧源失活」的类别）。</summary>
    NoUiOpportunity,

    /// <summary>无背板内容。</summary>
    NoBackdrop,

    /// <summary>源不可用。</summary>
    SourceUnavailable,
}

/// <summary>选层链上的一步限幅（键 = 取值/上限）。</summary>
/// <param name="Key">限幅键（如 <c>carrier.backdrop</c>）。</param>
/// <param name="Actual">实际取值或档名。</param>
/// <param name="Max">该键的上限。</param>
public sealed record SurfaceClampStepView(string Key, string Actual, string Max);

/// <summary>裁决输入来源（稳定序列化，供跨载体逐字段对拍）。</summary>
/// <param name="Carrier">载体 id。</param>
/// <param name="Channel">通道 id。</param>
/// <param name="FaceKey">面键（槽）。</param>
/// <param name="Declaration">声明来源指纹（未装配 ⇒ <c>-</c>）。</param>
/// <param name="Steps">全部限幅步（不只首个）。</param>
public sealed record SurfaceContractTrace(
    string Carrier,
    string Channel,
    string FaceKey,
    string Declaration,
    IReadOnlyList<SurfaceClampStepView> Steps)
{
    /// <summary>稳定文本（对拍用）。</summary>
    public string Text
    {
        get
        {
            var parts = new string[Steps.Count];
            for (var i = 0; i < Steps.Count; i++)
            {
                parts[i] = Steps[i].Key + "=" + Steps[i].Actual + "/" + Steps[i].Max;
            }

            return Carrier + "|" + Channel + "|" + FaceKey + "|" + Declaration + "|" + string.Join("+", parts);
        }
    }
}

/// <summary>
/// 一次裁决的全部字段（**唯一裁决产物**）：载体只投影，不再各自重算。
/// <para>裁决字段 = 档位/原因/光学/背板形态/alpha/判定；跨载体差异只允许出现在「载体可实现字段」。</para>
/// </summary>
/// <param name="Carrier">载体 id。</param>
/// <param name="Channel">通道 id。</param>
/// <param name="FaceKey">面键（槽）。</param>
/// <param name="DeclaredTier">声明档。</param>
/// <param name="EffectiveTier">生效档。</param>
/// <param name="TierReason">档位原因码（可复算链）。</param>
/// <param name="Steps">全部限幅步。</param>
/// <param name="SupportsBlur">是否允许模糊。</param>
/// <param name="Dispersion">色散强度。</param>
/// <param name="Fallback">降级形态词。</param>
/// <param name="Backdrop">背板兑现形态。</param>
/// <param name="Alpha">alpha 兑现语义。</param>
/// <param name="Pixel">像素判定。</param>
/// <param name="Trace">输入来源。</param>
public sealed record SurfaceRenderContract(
    string Carrier,
    string Channel,
    string FaceKey,
    GlassTier DeclaredTier,
    GlassTier EffectiveTier,
    string TierReason,
    IReadOnlyList<SurfaceClampStepView> Steps,
    bool SupportsBlur,
    float Dispersion,
    string Fallback,
    SurfaceBackdropPresentation Backdrop,
    SurfaceAlphaComposition Alpha,
    SurfaceFacePixel Pixel,
    SurfaceContractTrace Trace);

