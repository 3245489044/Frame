#nullable enable

using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 渲染项中立契约（机制侧唯一输入口）：域记录实现本接口即可被合成/分组消费。
/// <para>
/// 框架不引用任何域枚举与域记录：角色/通道一律以**词面**传入（词形口径同 <c>Modules.Node.Frame.FramePresentation</c>）。
/// 域侧负责把自身枚举投影成词（示例：<c>Share.Conversation.Rendering.ConversationRenderItem</c>）。
/// </para>
/// </summary>
public interface IFrameRenderItem
{
    /// <summary>产生方角色词（<c>user/assistant/tool/system/error/unknown</c>）。</summary>
    string RoleWord { get; }

    /// <summary>呈现通道词（<c>dialogue/operation/process</c>）；null = 未声明（旧数据，禁猜）。</summary>
    string? ChannelWord { get; }

    /// <summary>生效帧类别（kind 口径；禁消费方改读 Stage）。</summary>
    string Kind { get; }

    /// <summary>正文（已塑形摘要）。</summary>
    string Text { get; }

    /// <summary>轮次（0 = 非轮段）。</summary>
    int Round { get; }

    /// <summary>投喂目标（可空）。</summary>
    IReadOnlyList<string>? Targets { get; }

    /// <summary>终答事实（null = 未知，禁默认 false）。</summary>
    bool? Terminal { get; }

    /// <summary>归档事实（null = 未知）。</summary>
    bool? Archived { get; }

    /// <summary>写侧呈现词（null = 未声明）。</summary>
    string? PresentationWord { get; }

    /// <summary>帧字段袋（null = 无字段）。</summary>
    IReadOnlyDictionary<string, string>? Fields { get; }
}
