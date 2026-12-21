using System;
using System.Collections.Generic;
using System.Linq;

using Modules.Foundations.Collections.Keyed;
using Share.Conversation.ContextBinding;

namespace Share.Conversation;

/// <summary>
/// 会话消息「去重 + 轮次/角色序」唯一实现（跨层复用：读投影 / 读执行器 / 补位合并 / UI 观测归位）。
/// <para>去重键 = <c>(Round, Role, Kind, SubAgent, Hash(Text))</c>；<c>includeBinding=true</c> 时并入锚点键
/// （同一文本不同锚点视为不同事实）。</para>
/// <para>
/// **胜出方向裁决（唯一）**：<b>先出现者胜（first-wins）</b>，其含义是**源序优先级**（调用方声明 spine &gt; supplement），
/// 不是「较新者胜」。理由（结构事实）：<see cref="ConversationMessage"/> 不携带修订号/序号；
/// <c>AtUtc</c> 是墙钟且可回退为投影时刻（<c>ConversationFrame.ToMessage</c> / <c>ObservabilityMessageSource.FrameAtUtc</c>
/// 均在缺失时取当前时刻），故「同一身份的两条谁更新」**不可判定**。
/// ⇒ 禁以到达顺序或 <c>AtUtc</c> 裁决新旧；同一锚点但内容不同者**不是同一身份**（键含 Hash(Text)），
/// 两条都保留（不裁新旧 ⇒ 不丢内容），该情形由 <see cref="AnchorConflicts"/> 显式化以便判红。
/// 同身份的重复项只做「字段并集」（先非空者胜，见 <see cref="MergeSameKey"/>），恒不丢字段。
/// </para>
/// <para>放置依据：键语义只依赖 <see cref="ConversationMessage"/> 自身，属平台层能力，消费方禁各自重写。</para>
/// </summary>
public static class ConversationOrdering
{
    /// <summary>轮内角色优先级（User &lt; Tool &lt; Assistant &lt; 其它）。</summary>
    public static int RolePriority(ConversationRole role) => role switch
    {
        ConversationRole.User => 0,
        ConversationRole.Tool => 1,
        ConversationRole.Assistant => 2,
        _ => 3,
    };

    /// <summary>稳定序：Round 升序 → 轮内角色序（同序保持源序）。单源 = <see cref="KeyedMerge.StableOrder{T}"/>。</summary>
    public static IReadOnlyList<ConversationMessage> Order(IEnumerable<ConversationMessage> messages)
        => KeyedMerge.StableOrder(
            messages,
            static (left, right) =>
            {
                var round = left.Round.CompareTo(right.Round);
                return round != 0 ? round : RolePriority(left.Role).CompareTo(RolePriority(right.Role));
            });

    /// <summary>
    /// 按源序去重（**先出现者胜 = 源序优先级**，非新旧）；**重复项合并事实字段袋**（先非空者胜），
    /// 防「同一事实多源到达时先到者字段少 ⇒ 后到者的事实被整条丢弃」。
    /// <para>去重原语单源 = <see cref="KeyedMerge.DistinctMerge{T}"/>（与会话帧合并共用）。</para>
    /// <para>同一锚点、不同文本/类别者键不同 ⇒ 两者都保留（见类型级裁决说明）。</para>
    /// </summary>
    public static List<ConversationMessage> Distinct(
        IEnumerable<ConversationMessage> messages, bool includeBinding = false)
        => KeyedMerge.DistinctMerge(
            messages,
            message => Key(message, includeBinding),
            MergeSameKey);

    /// <summary>
    /// 同键消息的字段合并唯一实现（左 = 高优先级；补齐后到源的全部非空字段 + 字段袋并集）。
    /// <para>消费方（如 UI 观测归位、补位合并）须经本方法合并，禁各自写 <c>with { … ?? … }</c> 的第二套口径。</para>
    /// </summary>
    public static ConversationMessage MergeSameKey(ConversationMessage winner, ConversationMessage other)
    {
        var winnerFacts = ConversationFacts.From(winner.Fields);
        var mergedFacts = winnerFacts.Merge(ConversationFacts.From(other.Fields));
        return winner with
        {
            Stage = winner.Stage ?? other.Stage,
            SubAgent = winner.SubAgent ?? other.SubAgent,
            Channel = winner.Channel ?? other.Channel,
            Targets = winner.Targets ?? other.Targets,
            Terminal = winner.Terminal ?? other.Terminal,
            Archived = winner.Archived ?? other.Archived,
            Presentation = winner.Presentation ?? other.Presentation,
            Binding = winner.Binding ?? other.Binding,
            Kind = winner.Kind ?? other.Kind ?? mergedFacts.Text("kind"),
            Fields = mergedFacts.Values,
        };
    }

    /// <summary>去重 + 稳定排序（合并语义唯一实现）。</summary>
    public static IReadOnlyList<ConversationMessage> Merge(
        IEnumerable<ConversationMessage> messages, bool includeBinding = false)
        => Order(Distinct(messages, includeBinding));

    /// <summary>
    /// 单写者身份收敛（<c>conflictPolicy=single-writer</c>）：有绑定的消息按**锚点键**去重（先出现/源优先级胜出，
    /// 同锚重复项仅合并事实袋，不允许同锚多内容并存）；无绑定消息仍按全文身份键去重。结果稳定排序。
    /// </summary>
    public static IReadOnlyList<ConversationMessage> MergeByAnchor(IEnumerable<ConversationMessage> messages)
        => Order(DistinctByAnchor(messages));

    /// <summary>单写者身份去重原语（键 = 锚点键；无绑定回退 <see cref="Key"/>）。</summary>
    public static List<ConversationMessage> DistinctByAnchor(IEnumerable<ConversationMessage> messages)
        => KeyedMerge.DistinctMerge(
            messages,
            message =>
            {
                var anchor = message.Binding?.Key.Value;
                return string.IsNullOrEmpty(anchor) ? Key(message, includeBinding: true) : "anchor:" + anchor;
            },
            MergeSameKey);

    /// <summary>去重键（唯一键口径；禁各消费方自拼键串）。</summary>
    public static string Key(ConversationMessage message, bool includeBinding = false)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));
        var key = $"{message.Round}|{message.Role}|{KindOf(message)}|{message.SubAgent}|{PromptSnapshotBuilder.Hash(message.Text)}";
        return includeBinding ? key + "|" + message.Binding?.Key.Value : key;
    }

    /// <summary>
    /// 同锚点冲突（**「新旧不可判定」的唯一判据载体**）：同一 <see cref="Share.Conversation.ContextBinding.AnchorKey"/>
    /// 下存在被判为**不同身份**（<see cref="Key"/> 不同）的消息。
    /// <para>
    /// 语义：该情形下「哪条更新」在数据上不可判定（消息无修订号；<c>AtUtc</c> 可回退为投影时刻，非事实），
    /// 故 <see cref="Distinct"/> **不裁决新旧**——两条都保留（身份不同即两条事实）。
    /// 本方法不做选择，只把该情形显式化：空集 = 无冲突；非空 = 存量载荷出现「同锚点不同内容」，
    /// 应由写侧修复（帧身份 + 合并键），并在读侧以本判据判红/可见化。
    /// </para>
    /// </summary>
    /// <param name="messages">待判定消息（源序；无绑定锚点者不参与）。</param>
    public static IReadOnlyList<ConversationAnchorConflict> AnchorConflicts(
        IEnumerable<ConversationMessage>? messages)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<ConversationMessage>>(StringComparer.Ordinal);
        var identities = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var message in messages ?? Array.Empty<ConversationMessage>())
        {
            if (message is null || message.Binding is not { } binding) continue;
            var anchor = binding.Key.Value;
            if (string.IsNullOrEmpty(anchor)) continue;

            if (!groups.TryGetValue(anchor, out var group))
            {
                group = new List<ConversationMessage>();
                groups[anchor] = group;
                identities[anchor] = new HashSet<string>(StringComparer.Ordinal);
                order.Add(anchor);
            }

            group.Add(message);
            identities[anchor].Add(Key(message, includeBinding: true));
        }

        var conflicts = new List<ConversationAnchorConflict>();
        foreach (var anchor in order)
        {
            if (identities[anchor].Count <= 1) continue;
            conflicts.Add(new ConversationAnchorConflict(anchor, groups[anchor]));
        }

        return conflicts;
    }

    /// <summary>
    /// 生效帧类别（唯一口径）：显式 <see cref="ConversationMessage.Kind"/> → 字段袋 <c>kind</c> → 旧 Stage。
    /// 去重/分组/呈现一律经本方法，禁直接以 Stage 当类别。
    /// </summary>
    public static string KindOf(ConversationMessage message)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));
        if (!string.IsNullOrWhiteSpace(message.Kind)) return message.Kind!;
        if (message.Fields is not null
            && message.Fields.TryGetValue("kind", out var kind)
            && !string.IsNullOrWhiteSpace(kind))
        {
            return kind;
        }

        return message.Stage ?? string.Empty;
    }
}

/// <summary>
/// 同锚点冲突组：同一锚点键下被判为不同身份（<see cref="ConversationOrdering.Key"/> 不同）的消息集合。
/// <para>「哪条更新」不可判定，故不产生胜者；本类型仅作可见化/判红载体（见 <see cref="ConversationOrdering.AnchorConflicts"/>）。</para>
/// </summary>
/// <param name="BindingKey">锚点键（组内相同）。</param>
/// <param name="Messages">该锚点下的消息（源序；≥2 且身份互异）。</param>
public sealed record ConversationAnchorConflict(string BindingKey, IReadOnlyList<ConversationMessage> Messages);
