namespace Modules.Threading.Orchestration;

/// <summary>准入判定：纯数据结果，判定逻辑见 <see cref="WorkTicketAdmission"/>（无动作、无状态）。</summary>
public readonly record struct AdmissionDecision(bool Admitted, WorkReasonCode Reason)
{
    public static AdmissionDecision Allow() => new(true, WorkReasonCode.None);

    public static AdmissionDecision Reject(WorkReasonCode reason) => new(false, reason);
}
