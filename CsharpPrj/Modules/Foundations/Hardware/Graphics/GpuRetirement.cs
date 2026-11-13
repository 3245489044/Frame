namespace Modules.Hardware.Graphics;

/// <summary>
/// 代际回收表（后端中立）：资源释放先登记，等覆盖其退役代际的栅栏完成后再真正 Dispose。
/// <para>后端只上报事实（<see cref="RecordSubmission"/> / <see cref="CompleteGeneration"/> /
/// <see cref="RecordInFlightSubmissions"/>）：退役代际与回收时机都由本表决定，后端不得再自留
/// 「立即释放 / 延后释放」分支。</para>
/// <para>释放顺序固定为 资源 → 租约 → 后置动作：先归还预算再销毁资源会让预算瞬时超发。</para>
/// </summary>
public sealed class GpuRetirement
{
    private sealed class Entry
    {
        public required IDisposable Resource { get; init; }
        public required GpuLifetime Lifetime { get; init; }
        public required GpuLease Lease { get; init; }
        public Action? AfterDispose { get; init; }
    }

    private readonly List<Entry> _pending = new();

    /// <summary>已提交代际（后端事实；0 表示尚未提交）。</summary>
    public long LatestSubmittedGeneration { get; private set; }

    /// <summary>已完成代际（后端事实；由 <see cref="CompleteGeneration"/> 推进，只增不减）。</summary>
    public long CompletedGeneration { get; private set; }

    /// <summary>在途提交数（后端事实：栅栏已提交、尚未完成）。代际可重复（同一帧号多次提交），故不由此推导。</summary>
    public int InFlightSubmissions { get; private set; }

    /// <summary>在册待回收数（诊断）。</summary>
    public int PendingCount => _pending.Count;

    /// <summary>登记在途提交数（后端事实：<paramref name="count"/> 条已提交命令尚未有栅栏完成）。</summary>
    public void RecordInFlightSubmissions(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "在途提交数不能为负");

        InFlightSubmissions = count;
    }

    /// <summary>登记一次提交（后端事实）：命令已下发到第 <paramref name="generation"/> 代。</summary>
    public void RecordSubmission(long generation)
    {
        if (generation < LatestSubmittedGeneration)
            throw new ArgumentOutOfRangeException(
                nameof(generation), generation, $"提交代际不得回退（已提交 {LatestSubmittedGeneration}）");

        LatestSubmittedGeneration = generation;
    }

    /// <summary>
    /// 登记一次释放：退役代际取「最后一次提交 + 1」，即等释放请求之后的那一次提交栅栏完成。
    /// <para>无在途提交时直接释放：此时没有任何 GPU 引用可等待。</para>
    /// </summary>
    public void Retire(IDisposable resource, GpuLifetime lifetime, in GpuLease lease, Action? afterDispose = null)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (InFlightSubmissions == 0)
        {
            Release(new Entry
            {
                Resource = resource,
                Lifetime = lifetime,
                Lease = lease,
                AfterDispose = afterDispose,
            });
            return;
        }

        _pending.Add(new Entry
        {
            Resource = resource,
            Lifetime = lifetime.RetireAt(LatestSubmittedGeneration + 1),
            Lease = lease,
            AfterDispose = afterDispose,
        });
    }

    /// <summary>
    /// 后端上报「栅栏完成到第 <paramref name="generation"/> 代」，回收退役代际已被覆盖的条目。
    /// <para>越代（超过已提交代际：声称未提交的栅栏已完成）与回退（小于已完成代际）都显式拒绝；
    /// 静默接受会让释放发生在真实栅栏之前。</para>
    /// </summary>
    public int CompleteGeneration(long generation)
    {
        if (generation > LatestSubmittedGeneration)
            throw new ArgumentOutOfRangeException(
                nameof(generation), generation,
                $"完成代际不得超过已提交代际 {LatestSubmittedGeneration}（越代会提前释放仍在 GPU 上的资源）");

        if (generation < CompletedGeneration)
            throw new ArgumentOutOfRangeException(
                nameof(generation), generation, $"完成代际不得回退（已完成 {CompletedGeneration}）");

        CompletedGeneration = generation;

        int released = 0;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (!_pending[i].Lifetime.IsRetirableAt(generation))
                continue;

            var entry = _pending[i];
            _pending.RemoveAt(i);
            Release(entry);
            released++;
        }

        return released;
    }

    /// <summary>释放全部在册条目（设备销毁路径；不再等待栅栏）。</summary>
    public void ReclaimAll()
    {
        foreach (var entry in _pending)
            Release(entry);

        _pending.Clear();
    }

    private static void Release(Entry entry)
    {
        entry.Resource.Dispose();
        entry.Lease.Dispose();
        entry.AfterDispose?.Invoke();
    }
}
