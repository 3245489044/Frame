namespace Modules.Threading.Orchestration;

/// <summary>工作亲和：结果必须回到哪个线程模型（<c>Ui</c> = 控件/消息泵）。</summary>
public enum WorkAffinity
{
    Ui,
    Background,
    Engine
}

/// <summary>工作成本分级：UI 车道只收 <see cref="Low"/>；<see cref="High"/> 必须带执行预算。</summary>
public enum WorkCost
{
    Low,
    High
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
