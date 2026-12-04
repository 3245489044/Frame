namespace Modules.Threading.Orchestration;

/// <summary>
/// 工作项准入（纯函数，判据载体 = 票据字段结构事实，不读执行者叙述）：
/// 七条规则表驱动，结果为「放行 / 拒绝 + 原因码」。
/// <para>成本档唯一准入判定都在这里：UI 车道只收最低档（有序判据）；<see cref="WorkCost.High"/>
/// 必须带执行预算；<see cref="WorkCost.MustDeliver"/> 不得带执行预算。调用点不得另打补丁。</para>
/// <para><b>AllowDrop 边界</b>：只表达「可被容量/新鲜度挤占」（DropOldest 与陈旧丢弃），
/// 不承担「可否按同键代际合并」——合并是键 + 代次的独立机制（<see cref="WorkTicket.MergeKey"/>）。</para>
/// </summary>
public static class WorkTicketAdmission
{
    /// <summary>准入判定；<paramref name="options"/> 提供 UI 预算与车道声明。</summary>
    public static AdmissionDecision Evaluate(in WorkTicket ticket, ThreadingRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(ticket.Id))
            return AdmissionDecision.Reject(WorkReasonCode.IdMissing);

        if (string.IsNullOrWhiteSpace(ticket.Purpose))
            return AdmissionDecision.Reject(WorkReasonCode.PurposeMissing);

        if (ticket.Lane == ThreadLane.Ui)
        {
            // 有序判据：UI 车道只收最低档。写成 > Low 而不是 == High，第三档才不会漏判。
            if (ticket.Cost > WorkCost.Low)
                return AdmissionDecision.Reject(WorkReasonCode.UiCostHigh);

            var declared = ticket.ExecutionDeadline?.TotalMilliseconds;
            if (declared is { } ms && ms > options.UiBudgetMs)
                return AdmissionDecision.Reject(WorkReasonCode.UiBudgetExceeded);
        }

        if (ticket.Affinity == WorkAffinity.Ui && ticket.Lane != ThreadLane.Ui)
            return AdmissionDecision.Reject(WorkReasonCode.AffinityMismatch);

        if (!ticket.AllowDrop && ticket.MergeKey is not null && ticket.Cost == WorkCost.MustDeliver)
            return AdmissionDecision.Reject(WorkReasonCode.CoalesceNotDroppable);

        // 车道可要求有效的领域类型键：无 Key、显式 Legacy、default/残缺键都等于未分域，拒绝执行。
        if (options.Lanes.TryGetValue(ticket.Lane, out var laneOptions)
            && laneOptions.RequireTypedKey
            && ticket.Key is not { IsTyped: true })
            return AdmissionDecision.Reject(WorkReasonCode.KeyClassMissing);

        if (ticket.Cost == WorkCost.High && ticket.ExecutionDeadline is null)
            return AdmissionDecision.Reject(WorkReasonCode.DeadlineMissing);

        // 必交档的定义就是「不可被超界取消」：声明执行截止与档位自相矛盾（截止的唯一用途是超界取消）。
        if (ticket.Cost == WorkCost.MustDeliver && ticket.ExecutionDeadline is not null)
            return AdmissionDecision.Reject(WorkReasonCode.DeadlineForbidden);

        return AdmissionDecision.Allow();
    }

    /// <summary>
    /// 按运行时模式应用准入：<c>Off</c> 不判；<c>Shadow</c> 放行但回传违规码（可见化）；
    /// <c>Enforce</c> 拒绝并给出可直接返回的 <see cref="WorkResult"/>。
    /// </summary>
    public static bool TryAdmit(
        in WorkTicket ticket,
        ThreadingRuntimeOptions options,
        ThreadingRuntimeMode mode,
        out WorkResult rejected,
        out WorkReasonCode? shadowViolation)
    {
        rejected = default;
        shadowViolation = null;

        if (mode == ThreadingRuntimeMode.Off) return true;

        var decision = Evaluate(in ticket, options);
        if (decision.Admitted) return true;

        if (mode == ThreadingRuntimeMode.Shadow)
        {
            shadowViolation = decision.Reason;
            return true;
        }

        rejected = WorkResult.Rejected(
            ticket.Generation,
            decision.Reason,
            $"{decision.Reason.ToCode()}: 工作项 {ticket.Id} 未通过准入",
            Environment.CurrentManagedThreadId);
        return false;
    }
}
