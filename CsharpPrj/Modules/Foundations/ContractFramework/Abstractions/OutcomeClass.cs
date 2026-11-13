namespace ContractFramework.Abstractions;

/// <summary>
/// 跨层结果语义的中性词表（单一物理定义）。
/// <para>
/// 各领域终态词表（history / UI / 调用状态 / 能力状态 / 关系与挂载结果）先归一到本类，再进入
/// UI / 门禁 / 日志；领域词表本身保留（跨层契约稳定），本类只做**语义归一**，不取代领域枚举。
/// </para>
/// <para>
/// 纪律：新增一种领域终态只在各自映射面补一行，禁在调用点手写 <c>switch</c>；
/// 本类型此前在 <c>UniversalWorkflowFramework.Relations</c> 与 <c>Agent.Contract.Outcome</c>
/// 各有一份逐字相同的定义（8 成员同名同序），现收敛为一份以免「Ok 的含义」在仓内分叉。
/// </para>
/// </summary>
public enum OutcomeClass
{
    Ok = 0,
    Duplicate = 1,
    NotApplicable = 2,
    Rejected = 3,
    Missing = 4,
    Unavailable = 5,
    Partial = 6,
    Failed = 7,
}
