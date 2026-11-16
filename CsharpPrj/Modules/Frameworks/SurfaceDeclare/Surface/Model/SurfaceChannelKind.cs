#nullable enable

namespace Share.Conversation.Rendering.Surface;

/// <summary>换肤通道（**载体无关**的判据取值域；绘制、断言、日志共用）。</summary>
/// <remarks>
/// 取值域保留在机制层（对外词/台账/诊断载荷仍读它），但**判定**已迁到
/// <see cref="Card.Contract.Plan.UiChannelPolicy"/>：本枚举不再携带任何 <c>ChannelOf</c> 规则。
/// </remarks>
public enum SurfaceChannelKind
{
    /// <summary>owner-draw：像素由窗口帧/合成器提供，材质必须挂载。</summary>
    OwnerDraw = 0,

    /// <summary>属性通道：材质投影器接管 BackColor 等属性，不要求绘制材质。</summary>
    Property = 1,

    /// <summary>不在任何换肤通道（永不换肤）。</summary>
    Unsupported = 2,
}
