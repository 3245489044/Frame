using System;

namespace Share.Conversation.Rendering;

/// <summary>
/// 会话角色展示映射（单一实现）——「角色 → 结构样式 token / 展示标签」的唯一口径。
/// <para>
/// 供气泡渲染器与卡片/窗口列表共用，消除两处各写一份 role switch。
/// 样式 token 为框架类名词表（user/assistant/proc/system/error），不含领域负词。
/// </para>
/// </summary>
public static class ConversationRolePresentation
{
    /// <summary>角色 → 结构样式 token（<c>user/assistant/proc/system/error</c>）。单源 = <see cref="ConversationRoleWordingMap"/>。
    /// <para><see cref="ConversationRole.Unknown"/> 的 token = <c>unknown</c>，声明面**故意不提供** <c>.unknown</c> 装饰类：
    /// 该角色只可能来自无法识别的外部词，保持可见（标签「未知」、正文原样渲染）但**不加任何装饰**，
    /// 以免把数据问题美化成正常气泡；这不是遗漏，是既定处置（如需装饰须显式新增声明类）。</para></summary>
    public static string ClassOf(ConversationRole role) => ConversationRoleWordingMap.Of(role).Class;

    /// <summary>角色 → 展示标签（中文标签为会话域默认文案，可由上层覆盖）。单源 = <see cref="ConversationRoleWordingMap"/>。</summary>
    public static string LabelOf(ConversationRole role) => ConversationRoleWordingMap.Of(role).Label;
}
