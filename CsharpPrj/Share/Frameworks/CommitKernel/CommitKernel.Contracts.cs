using System.Threading;
using System.Threading.Tasks;

namespace Share.CommitKernel;

/// <summary>
/// 统一提交内核（唯一写入口）。职责：身份、幂等、完成、变更、观察、可判定。
/// <para>实现不得解释业务语义：<see cref="CommitIntent.Mutations"/> 由领域适配器构造，
/// <see cref="CommitReceipt.Changes"/> 由内核统一生成。</para>
/// </summary>
public interface ICommitKernel
{
    /// <summary>提交（幂等：同 Identity 重入不产生第二次变更）。</summary>
    Task<CommitReceipt> CommitAsync(CommitIntent intent, CancellationToken ct = default);

    /// <summary>存在性 + 版本探针（与提交同一快照口径）。</summary>
    Task<ProbeResult> ProbeAsync(string logicalKey, CancellationToken ct = default);

    /// <summary>读取某版本下的记录投影（读己之写的判据载体）。</summary>
    Task<CommitSnapshot> ReadAtAsync(Revision revision, CancellationToken ct = default);
}

/// <summary>
/// 提交观察者（唯一扇出 = 提交出口）。
/// <para>实现不得抛：失败自吞并可见化（<see cref="CompositeCommitObserver"/> 统一兜底）。</para>
/// </summary>
public interface ICommitObserver
{
    /// <summary>已提交/重放的回执（Accepted/Rejected 不得扇出）。</summary>
    void OnCommitted(CommitReceipt receipt);
}

/// <summary>代际读取/写回端口（单源、可持久化；重启后不可回退）。</summary>
public interface IGenerationStore
{
    /// <summary>读取已分配代际（未分配 ⇒ 0）。</summary>
    long Read(string logicalKey);

    /// <summary>写回已分配代际（只进不退；回退由分配器拒绝）。</summary>
    void Write(string logicalKey, long generation);
}

/// <summary>运行代际分配器（单源；同 LogicalKey 严格单调）。</summary>
public interface IGenerationAllocator
{
    /// <summary>分配下一个代际（严格大于已分配值）。</summary>
    long Next(string logicalKey);

    /// <summary>当前已分配代际（未分配 ⇒ 0）。</summary>
    long Current(string logicalKey);
}
