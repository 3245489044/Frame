using DataCenter.Protocol.Dataflow;

namespace DataCenter.Core.Dataflow;

/// <summary>
/// 跨查询实例、跨代际的图模式快照历史。
/// 宿主应每实例持有一个并传给每代 <see cref="GraphQuery"/>；不同宿主不得共用，避免代际键串图。
/// </summary>
public sealed class GraphSnapshotHistory
{
    internal object Gate { get; } = new();
    internal Dictionary<int, GraphSchemaSpec> Snapshots { get; } = new();

    /// <summary>登记或覆盖指定代际快照。</summary>
    public void Register(int generation, GraphSchemaSpec schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        lock (Gate) Snapshots[generation] = schema;
    }

    /// <summary>读取指定代际快照；缺失返回 false。</summary>
    public bool TryGet(int generation, out GraphSchemaSpec? schema)
    {
        lock (Gate) return Snapshots.TryGetValue(generation, out schema);
    }
}
