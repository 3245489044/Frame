using System;

namespace Modules.Governance;

/// <summary>
/// 执行凭证：一次外部工作（LLM 轮 / 工具调用 / 委派 / 信号分发）的不可变身份与预算边界。
/// <para>单一来源：由根会话创建，子任务只能 <see cref="Child"/> 派生（Depth+1 / Hop+1 / MaxNodes-1），
/// 禁止在入口处「缺省为 0」重建；缺凭证由 <see cref="AdmissionGate"/> 拒绝。</para>
/// <para>持久化：随 <c>AgentEnvelope.ParentKey/Hop</c> 与任务载荷透传，不新增传输面。</para>
/// </summary>
/// <param name="RootId">根会话/根 run 键（唯一）。</param>
/// <param name="ParentTaskKey">父任务键（环检测与取消传播用；根为 null）。</param>
/// <param name="Depth">委派深度（根=0）。</param>
/// <param name="Hop">因果跳数（根=0）。</param>
/// <param name="MaxDepth">深度上限（有界）。</param>
/// <param name="MaxNodes">剩余节点预算（每派生一次减 1）。</param>
/// <param name="BudgetScopeId">预算作用域键（跨 Task.Run / Detach 显式传，禁依赖 AsyncLocal）。</param>
/// <param name="DeadlineUtc">整体截止（可空 = 用宿主缺省）。</param>
/// <param name="OriginTraceId">自触发因果链键（去重 / 总轮次归集）。</param>
/// <param name="Ancestry">委派祖先链（agent 标签逗号分隔；环检测结构事实，只增不删）。</param>
public sealed record ExecutionTicket(
    string RootId,
    string? ParentTaskKey = null,
    int Depth = 0,
    int Hop = 0,
    int MaxDepth = 2,
    int MaxNodes = 64,
    string? BudgetScopeId = null,
    DateTimeOffset? DeadlineUtc = null,
    string? OriginTraceId = null,
    string? Ancestry = null)
{
    /// <summary>缺省深度上限（与 Config/model/orchestration/collaboration.ushar 的 MaxDepth 同义）。</summary>
    public const int DefaultMaxDepth = 2;

    /// <summary>缺省节点预算（单棵调用树；只用于兜底，权威值来自 limits.json）。</summary>
    public const int DefaultMaxNodes = 64;

    /// <summary>根凭证（唯一创建点；根会话/根 run 各一次）。</summary>
    public static ExecutionTicket Root(
        string rootId, int maxDepth = DefaultMaxDepth, int maxNodes = DefaultMaxNodes, TimeSpan? lifetime = null)
    {
        if (string.IsNullOrWhiteSpace(rootId))
            throw new ArgumentException("rootId 不能为空", nameof(rootId));

        return new ExecutionTicket(
            rootId,
            MaxDepth: Math.Max(0, maxDepth),
            MaxNodes: Math.Max(1, maxNodes),
            BudgetScopeId: rootId,
            DeadlineUtc: lifetime is { } ttl && ttl > TimeSpan.Zero ? DateTimeOffset.UtcNow + ttl : null,
            OriginTraceId: rootId);
    }

    /// <summary>派生子凭证（只减不增；ParentTaskKey 缺省沿用当前值）。</summary>
    public ExecutionTicket Child(string? parentTaskKey = null)
        => this with
        {
            ParentTaskKey = string.IsNullOrWhiteSpace(parentTaskKey) ? ParentTaskKey : parentTaskKey,
            Depth = Depth + 1,
            Hop = Hop + 1,
            MaxNodes = MaxNodes - 1,
        };

    /// <summary>追加祖先标签（环检测用；只增不删，禁重排）。</summary>
    public ExecutionTicket WithAncestor(string? agentTag)
        => string.IsNullOrWhiteSpace(agentTag)
            ? this
            : this with
            {
                Ancestry = string.IsNullOrWhiteSpace(Ancestry) ? agentTag!.Trim() : Ancestry + "," + agentTag!.Trim(),
            };

    /// <summary>祖先链是否已含该标签（命中 ⇒ 委派成环，必须拒绝）。</summary>
    public bool AncestryContains(string? agentTag)
    {
        if (string.IsNullOrWhiteSpace(agentTag) || string.IsNullOrWhiteSpace(Ancestry)) return false;
        foreach (var part in Ancestry!.Split(','))
        {
            if (string.Equals(part.Trim(), agentTag!.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>绑定预算作用域（已绑定则不变；供任务/会话边界显式下传）。</summary>
    public ExecutionTicket WithScope(string? scopeId)
        => string.IsNullOrWhiteSpace(scopeId) || string.Equals(scopeId, BudgetScopeId, StringComparison.Ordinal)
            ? this
            : this with { BudgetScopeId = scopeId };

    /// <summary>结构校验：返回原因码；null = 合法。</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(RootId)) return AdmissionCodes.TicketMissing;
        if (Depth < 0 || Hop < 0) return AdmissionCodes.CounterInvalid;
        if (Depth > MaxDepth) return AdmissionCodes.DepthExceeded;
        if (MaxNodes <= 0) return AdmissionCodes.NodesExhausted;
        if (DeadlineUtc is { } deadline && deadline <= DateTimeOffset.UtcNow) return AdmissionCodes.DeadlineExceeded;
        return null;
    }
}
