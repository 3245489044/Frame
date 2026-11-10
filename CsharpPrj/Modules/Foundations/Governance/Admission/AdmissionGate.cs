using System;
using System.Collections.Concurrent;

namespace Modules.Governance;

/// <summary>
/// 准入唯一实现：凭证 → 重复抑制 → 预算预留 → 裁决。
/// <para>单一接缝：所有「发起一次外部工作」的入口（LLM 轮 / 工具 / 委派 / 信号 / 触发器）经本类，
/// 不再各自在调用点写判断（避免主通道绕过守门人）。</para>
/// <para>计数权威仍是 <see cref="ILimitKernel"/>（本类不另立账本）；本类只做「凭证 + 幂等 + 预留 + 拒绝原因」。</para>
/// <para>shadow 模式：裁决仍产出（账本可见化），但不阻断调用；翻档 = 改构造参数一行。</para>
/// </summary>
public sealed class AdmissionGate
{
    /// <summary>进程共享准入门（缺省 shadow：只记账、不阻断；宿主可注入 enforce 实例覆盖）。</summary>
    public static AdmissionGate Shared { get; } = new();

    /// <summary>重复键表容量上限（有界：超限整体清空，只保留近期事实）。</summary>
    public const int MaxTrackedKeys = 4096;

    private readonly ILimitKernel _limits;
    private readonly AdmissionMode _mode;
    private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.Ordinal);

    public AdmissionGate(ILimitKernel? limits = null, AdmissionMode mode = AdmissionMode.Shadow)
    {
        _limits = limits ?? LimitKernelHost.Current;
        _mode = mode;
    }

    /// <summary>当前模式（审计用）。</summary>
    public AdmissionMode Mode => _mode;

    /// <summary>
    /// 申请准入。放行时通过 <paramref name="lease"/> 返回两相预留租约（调用方必须 Commit/Abort/Dispose）；
    /// 拒绝或 shadow 记账时 lease = null。
    /// </summary>
    public AdmissionDecision TryAdmit(AdmissionRequest request, out ILimitLease? lease)
    {
        ArgumentNullException.ThrowIfNull(request);
        lease = null;

        var reason = request.Ticket?.Validate() ?? AdmissionCodes.TicketMissing;

        // 预算先行（NEXT-ERR-01）：预算拒绝时不得占用逻辑键，否则同一逻辑调用的重试会被判
        // duplicate-suppressed（原因码错位，且重复抑制先于预算 —— 判据顺序即语义）。
        ILimitLease? admitted = null;
        if (reason is null)
        {
            var decision = _limits.Begin(request.Resource, request.Estimated, request.ScopeId);
            if (decision.Decision.IsAllowed)
            {
                admitted = decision;
            }
            else
            {
                decision.Dispose();
                reason = AdmissionCodes.BudgetDenied;
            }
        }

        if (reason is null && !string.IsNullOrWhiteSpace(request.LogicalKey))
        {
            if (!TryRegister(request.LogicalKey!))
            {
                // 幂等冲突：释放本次预留（不改已用），不留半占额度。
                admitted?.Abort();
                reason = AdmissionCodes.DuplicateSuppressed;
            }
        }

        if (reason is null)
        {
            lease = admitted;
            return AdmissionDecision.Admit(request.LogicalKey, admitted?.Decision);
        }

        return _mode == AdmissionMode.Enforce
            ? AdmissionDecision.Deny(reason, request.LogicalKey)
            : AdmissionDecision.Deny(reason, request.LogicalKey, observed: true);
    }

    /// <summary>仅判定不占额度（预检）。</summary>
    public AdmissionDecision Precheck(AdmissionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reason = request.Ticket?.Validate() ?? AdmissionCodes.TicketMissing;
        if (reason is null && request.LogicalKey is not null && _seen.ContainsKey(request.LogicalKey))
            reason = AdmissionCodes.DuplicateSuppressed;

        return reason is null
            ? AdmissionDecision.Admit(request.LogicalKey, null)
            : (_mode == AdmissionMode.Enforce
                ? AdmissionDecision.Deny(reason, request.LogicalKey)
                : AdmissionDecision.Deny(reason, request.LogicalKey, observed: true));
    }

    /// <summary>登记逻辑键（返回 false = 已存在）。有界：达上限先清空再登记。</summary>
    private bool TryRegister(string logicalKey)
    {
        if (_seen.Count >= MaxTrackedKeys) _seen.Clear();
        return _seen.TryAdd(logicalKey, 0);
    }
}
