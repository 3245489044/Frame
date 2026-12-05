using System.Collections.Concurrent;
using DataCenter.Abstractions.Cells;
using Operation.StateBlock.Core.Storage;
using TConfig;
using TConfig.ContextFrame.Abstractions;

namespace Operation.StateBlock.Core.Compat;

/// <summary>
/// 兼容适配器：把既有引擎存储单元（<see cref="IStorageCell"/>，Plate/Modules 层设施）接入端口 <see cref="IDataCell"/>。
/// 迁移期用途 = 让 Core 的兼容构造接受旧后端，而 Core 内部实现只依赖端口；G5 后由端口原生后端（InMemoryDataCell）取代。
/// 事件桥接：变更类型一一对应；Tier 经探测（Removed 时键已不存在 → 回退 Session，仅作诊断信息）。
/// <para>
/// 可见性：<c>public</c> —— 供持有引擎实现的上层（<c>DataCenter.Adapters</c>，F-35 方案 A）把引擎会话子单元接入端口；
/// Core 自身不依赖引擎实现程序集（G2）。
/// </para>
/// </summary>
public sealed class StorageCellAdapter : IDataCell
{
    private readonly IStorageCell _inner;
    private StorageCellAdapter? _parentAdapter;

    /// <summary>
    /// 键→层登记旁表（F-38）—— 删除路径上键已不存在，探测必然失真（原实现回退 Session）；
    /// 以写入时登记的层还原变更事件 <see cref="DataCellChangedEventArgs.Tier"/>，命中时探测次数为 0（F-31）。
    /// </summary>
    private readonly ConcurrentDictionary<(string Key, DataTier Tier), byte> _registeredTiers = new();
    private static readonly DataTier[] LayerOrder = [DataTier.Config, DataTier.Session, DataTier.Transient];
    [ThreadStatic]
    private static OperationContext? _activeOperation;

    private sealed class OperationContext
    {
        public required StorageCellAdapter Owner { get; init; }
        public required string Key { get; init; }
        public DataTier? Tier { get; init; }
        public Queue<DataTier>? RemovedTiers { get; init; }
    }

    private sealed class OperationScope : IDisposable
    {
        private readonly OperationContext? _previous;
        private bool _disposed;

        public OperationScope(OperationContext context)
        {
            _previous = _activeOperation;
            _activeOperation = context;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _activeOperation = _previous;
        }
    }

    public StorageCellAdapter(IStorageCell inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _inner.DataChanged += OnInnerDataChanged;
    }

    internal IStorageCell Inner => _inner;

    public string Name => _inner.Name;

    /// <summary>
    /// 父单元（读回退链）。父适配器经 CAS 原子发布（F-31：<c>??=</c> 非原子 → 并发下多重订阅/事件放大）；
    /// 适配器与 inner 同寿，不做退订（迁移期语义，G5 后整体退役）。
    /// </summary>
    public IDataCell? Parent
    {
        get
        {
            var parent = _inner.Parent;
            if (parent is null)
                return null;

            var existing = Volatile.Read(ref _parentAdapter);
            if (existing is not null && ReferenceEquals(existing.Inner, parent))
                return existing;

            var created = new StorageCellAdapter(parent);
            return Interlocked.CompareExchange(ref _parentAdapter, created, existing) ?? created;
        }
        set => _inner.Parent = value switch
        {
            null => null,
            StorageCellAdapter adapter => adapter._inner,
            _ => throw new NotSupportedException("兼容适配器的父链仅支持同类适配单元（StorageCellAdapter）。"),
        };
    }

    public event EventHandler<DataCellChangedEventArgs>? DataChanged;

    public void Set<T>(string key, T value, DataTier tier = DataTier.Session)
    {
        _registeredTiers[(key, tier)] = 0;   // 先登记：inner 的变更通知同步回调，回调需立即可见（F-38）
        using (EnterOperation(key, tier))
            _inner.Set(key, value, tier.ToLayer());
    }

    public void SetObject(string key, object? value, DataTier tier)
    {
        _registeredTiers[(key, tier)] = 0;
        using (EnterOperation(key, tier))
            _inner.SetObject(key, value, tier.ToLayer());
    }

    public void SetQuiet<T>(string key, T value, DataTier tier)
    {
        _registeredTiers[(key, tier)] = 0;
        using (EnterOperation(key, tier))
            _inner.SetQuiet(key, value, tier.ToLayer());
    }

    public T? Get<T>(string key, DataTier? tier = null) => _inner.Get<T>(key, tier?.ToLayer());

    public bool TryGet<T>(string key, out T? value, DataTier? tier = null) => _inner.TryGet(key, out value, tier?.ToLayer());

    public bool Contains(string key, DataTier? tier = null) => _inner.Contains(key, tier?.ToLayer());

    public bool Remove(string key, DataTier? tier = null)
    {
        Queue<DataTier>? removedTiers = null;
        if (tier is null)
        {
            // 无 tier 的 Remove(key) 会逐层删除并逐层发事件；删除前探测实际存在层，
            // 不依赖旁表猜测（外部可能绕过适配器写入其他层）。顺序与旧 StorageCell 的 Config→Session→Transient 一致。
            removedTiers = new Queue<DataTier>();
            foreach (var candidate in LayerOrder)
            {
                if (_inner.Contains(key, candidate.ToLayer()))
                    removedTiers.Enqueue(candidate);
            }
        }

        bool removed;
        using (EnterOperation(key, tier, removedTiers))
            removed = _inner.Remove(key, tier?.ToLayer());   // 事件回调在删除过程中读取精确层

        if (tier is { } exactTier)
        {
            _registeredTiers.TryRemove((key, exactTier), out _);
        }
        else
        {
            // 无 tier 的旧契约尝试删除所有层；即使返回 false，内层此时也已无该键，残留登记无意义。
            foreach (var candidate in LayerOrder)
                _registeredTiers.TryRemove((key, candidate), out _);
        }
        return removed;
    }

    public void ClearTier(DataTier tier)
    {
        using (EnterOperation(null, tier))
            _inner.ClearLayer(tier.ToLayer());

        foreach (var registered in _registeredTiers.Keys)
        {
            if (registered.Tier == tier)
                _registeredTiers.TryRemove(registered, out _);
        }
    }

    public IEnumerable<string> GetKeys(DataTier tier) => _inner.GetKeys(tier.ToLayer());

    public IEnumerable<KeyValuePair<string, object?>> GetEntries(DataTier tier) => _inner.GetEntries(tier.ToLayer());

    private IDisposable EnterOperation(string? key, DataTier? tier, Queue<DataTier>? removedTiers = null)
        => new OperationScope(new OperationContext
        {
            Owner = this,
            Key = key ?? string.Empty,
            Tier = tier,
            RemovedTiers = removedTiers,
        });

    private void OnInnerDataChanged(object? sender, ContextDataChangedEventArgs e)
    {
        var kind = Map(e.ChangeType);
        var operation = _activeOperation;

        DataTier tier;
        if (operation is { Owner: not null } && ReferenceEquals(operation.Owner, this) &&
            (operation.Key.Length == 0 || string.Equals(operation.Key, e.Key, StringComparison.Ordinal)))
        {
            // 本适配器发起的同步操作：Set/指定层 Remove/Clear 使用显式层；无层 Remove 按实际事件顺序取层。
            tier = operation.Tier
                   ?? (operation.RemovedTiers is { Count: > 0 } ? operation.RemovedTiers.Dequeue() : DataTier.Session);
        }
        else if (_registeredTiers.TryGetValue((e.Key, DataTier.Config), out _) && kind != DataChangeKind.Removed)
        {
            tier = DataTier.Config;
        }
        else if (_registeredTiers.TryGetValue((e.Key, DataTier.Session), out _) && kind != DataChangeKind.Removed)
        {
            tier = DataTier.Session;
        }
        else if (_registeredTiers.TryGetValue((e.Key, DataTier.Transient), out _) && kind != DataChangeKind.Removed)
        {
            tier = DataTier.Transient;
        }
        else
        {
            // 外部直接写 inner / 未登记删除：保留原探测回退；删除后无法探测时仍回退 Session。
            tier = ProbeTier(e.Key);
        }

        DataChanged?.Invoke(this, new DataCellChangedEventArgs(e.Key, e.OldValue, e.NewValue, kind, tier));
    }

    private static DataChangeKind Map(DataChangeType changeType) => changeType switch
    {
        DataChangeType.Added => DataChangeKind.Added,
        DataChangeType.Removed => DataChangeKind.Removed,
        DataChangeType.Cleared => DataChangeKind.Cleared,
        _ => DataChangeKind.Updated,
    };

    private DataTier ProbeTier(string key)
        => _inner.Contains(key, StorageLayer.Config) ? DataTier.Config
         : _inner.Contains(key, StorageLayer.Session) ? DataTier.Session
         : _inner.Contains(key, StorageLayer.Transient) ? DataTier.Transient
         : DataTier.Session;
}
