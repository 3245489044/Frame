namespace Modules.Threading.Orchestration;

/// <summary>工作亲和：结果必须回到哪个线程模型（<c>Ui</c> = 控件/消息泵）。</summary>
public enum WorkAffinity
{
    Ui,
    Background,
    Engine
}

/// <summary>
/// 工作成本分级（<b>有序</b>：<see cref="Low"/> &lt; <see cref="High"/> &lt; <see cref="MustDeliver"/>，
/// 数值即排序，判据直接比较而不依赖声明顺序）。
/// <para><see cref="Low"/>：UI 车道可承接的短工作，不需要执行预算。</para>
/// <para><see cref="High"/>：必须声明执行预算（<see cref="WorkTicket.ExecutionDeadline"/>），超界即取消执行体。</para>
/// <para><see cref="MustDeliver"/>：<b>必交付且不可被超界取消</b>——不得声明执行预算，车道不为它建定时器；
/// 超界只体现为产物里的耗时事实，不体现为「算完了却被判超时丢掉」。
/// 合并键取代与队列容量是另一条事实（不是「超界」），仍按各车道策略生效。</para>
/// <para><b>无界性是本档位的已知代价</b>：工作体若卡住会一直占住一个 worker，准入只保证票据结构合法、不保证容量。
/// 不设「伪截止」——对同步工作体设截止只有取消（与档位定义矛盾）或放弃等待（worker 仍被占住）两种结局。
/// 占用可见性由 <see cref="LaneSnapshot.Running"/>/<see cref="LaneSnapshot.Cancelled"/> 与
/// <c>ThreadingBridge.GetStatusSummary()</c> 的车道计数承担。</para>
/// </summary>
public enum WorkCost
{
    Low = 0,
    High = 1,
    MustDeliver = 2
}

/// <summary>队列满时的生产者策略：帧/读可丢旧，写/提交不可丢。</summary>
public enum WorkDropPolicy
{
    /// <summary>丢最旧（帧/读）：被丢项以 <c>Dropped</c> 结束，等待者不悬挂。</summary>
    DropOldest,

    /// <summary>拒绝最新（写/提交）：返回 <c>Rejected</c>，已接受的写不受影响。</summary>
    RejectNewest,

    /// <summary>生产者有界等待空位（仅后台非 UI 生产者可用）。</summary>
    BlockProducer
}

/// <summary>
/// 运行时模式：<see cref="Off"/> = 全 inline（行为等价旧路径，用于回退）；
/// <see cref="Shadow"/> = 准入违规只记账不拒绝；<see cref="Enforce"/> = 违规拒绝。
/// </summary>
public enum ThreadingRuntimeMode
{
    Off,
    Shadow,
    Enforce
}
