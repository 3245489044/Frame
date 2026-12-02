#nullable enable

using Share.Conversation.Rendering.Surface;
using SurfaceMaterial.Framework;

namespace Share.SurfacePaint.Carrier;

/// <summary>内容兑现者：内容像素/文本最终由谁写（载体无关）。</summary>
public enum SurfaceContentOwner
{
    /// <summary>无内容（face/chrome 部件）。</summary>
    None = 0,

    /// <summary>内容由原生产物写（平台控件自身）。</summary>
    Native = 1,

    /// <summary>内容由适配器写。</summary>
    Adapter = 2,

    /// <summary>内容由平台/宿主写（项集合、平台面）。</summary>
    Platform = 3,

    /// <summary>载体能力不足，无法兑现。</summary>
    Unsupported = 4,
}

/// <summary>
/// 内容归属（载体无关唯一判定）：内容种类 × 参与方式 × 载体内容能力 ⇒ 兑现者。
/// <para>为什么必须共享：WinForms 与 HTML 若各判一套，「同一部件在两条载体归谁写」就无法审计；
/// 载体只提供数据行（是否支持原生/适配器内容），不提供判定。</para>
/// </summary>
public static class SurfaceContentOwnership
{
    /// <summary>裁决内容兑现者。</summary>
    /// <param name="content">内容种类。</param>
    /// <param name="participation">参与方式。</param>
    /// <param name="carrierSupportsNativeContent">载体支持原生内容。</param>
    /// <param name="carrierSupportsAdapterContent">载体支持适配器内容。</param>
    public static SurfaceContentOwner Decide(
        SurfaceContentKind content,
        SurfaceParticipation participation,
        bool carrierSupportsNativeContent,
        bool carrierSupportsAdapterContent)
    {
        if (content == SurfaceContentKind.Items) return SurfaceContentOwner.Platform;
        if (participation == SurfaceParticipation.Platform) return SurfaceContentOwner.Platform;
        if (carrierSupportsNativeContent) return SurfaceContentOwner.Native;
        if (carrierSupportsAdapterContent) return SurfaceContentOwner.Adapter;
        return SurfaceContentOwner.Unsupported;
    }
}
