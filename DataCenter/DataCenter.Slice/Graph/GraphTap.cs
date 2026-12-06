using System;
using System.Collections.Generic;
using System.Linq;
using Share.DataSlice;

namespace DataCenter.GraphTap;

/// <summary>边操作（受控词）。</summary>
public enum GraphEdgeOp
{
    Put = 0,
    Delete = 1,
}

/// <summary>
/// 图边变更事实（L2 通用适配）：由唯一图写点产出，落虚拟表 <c>graph_edge</c>。
/// <para>键 = <c>&lt;edgeType&gt;|&lt;src&gt;|&lt;tgt&gt;</c>；内容 = JSON（op + 关系元数据）；零 Agent 领域词。</para>
/// </summary>
public sealed record GraphEdgeChange(
    string EdgeType,
    string Source,
    string Target,
    GraphEdgeOp Op,
    string? Cause,
    DateTimeOffset At,
    IReadOnlyDictionary<string, string>? Properties = null)
{
    public string Key => EdgeType + "|" + Source + "|" + Target;

    /// <summary>转成切片草稿（唯一账本：graph_edge 作为逻辑表进账）。</summary>
    public ChangeDraft ToDraft()
    {
        var content = System.Text.Json.JsonSerializer.Serialize(new
        {
            edgeType = EdgeType,
            source = Source,
            target = Target,
            op = Op.ToString(),
            cause = Cause,
            at = At,
            properties = Properties,
        });
        var bytes = System.Text.Encoding.UTF8.GetByteCount(content);
        return new ChangeDraft(
            "graph_edge",
            Key,
            Op == GraphEdgeOp.Delete ? ChangeOp.Delete : ChangeOp.Update,
            Op == GraphEdgeOp.Delete ? null : content,
            bytes,
            At);
    }
}

/// <summary>关系 outbox 状态（同库事务 + 图写成功后收敛）。</summary>
public enum RelationOutboxState
{
    Pending = 0,
    Committed = 1,
    Failed = 2,
}

/// <summary>关系 outbox 条目（与业务写同库；图写失败可见、可重放）。</summary>
public sealed record RelationOutboxEntry(
    string EdgeType,
    string Source,
    string Target,
    GraphEdgeOp Op,
    string ActionId,
    RelationOutboxState State,
    string? Reason,
    DateTimeOffset At)
{
    public string Key => EdgeType + "|" + Source + "|" + Target;
}
