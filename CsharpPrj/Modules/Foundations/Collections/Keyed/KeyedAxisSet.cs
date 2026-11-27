namespace Modules.Foundations.Collections.Keyed;

/// <summary>
/// 轴项（轴名 + 轴内 id + facet 集）：只描述「自己是什么」，不持有呈现/领域语义。
/// <para>facet = 轴内附加维度（名 → 值）；缺 facet 由 <see cref="KeyedAxisSet{TDescriptor}.RequireFacet"/> 显式失败，禁空串兜底。</para>
/// </summary>
public interface IKeyedAxisItem
{
    /// <summary>轴名（同一事实的不同轴不得共用 id 空间）。</summary>
    string Axis { get; }

    /// <summary>轴内 id（轴内唯一；跨轴可重复）。</summary>
    string Id { get; }

    /// <summary>取 facet 值（未声明 ⇒ false）。</summary>
    /// <param name="name">facet 名。</param>
    /// <param name="value">facet 值（未命中为 null）。</param>
    bool TryFacet(string name, out string? value);
}

/// <summary>
/// 轴集（通用；多轴隔离）—— 每轴一个 <see cref="KeyedCatalog{TDescriptor}"/>：跨轴同 id 不互通（防串味），轴内重复 ⇒ 装配期抛。
/// <para>枚举面 = <see cref="Axes"/> / <see cref="Items"/>（渲染侧遍历用，未登记轴 ⇒ 空表）；查询面 = <see cref="TryGet"/> / <see cref="Require"/>（default-deny）。</para>
/// <para>本件零领域词：只认 axis / id / facet（领域取值全部来自声明面）。</para>
/// </summary>
/// <typeparam name="TDescriptor">轴项类型（自含轴名/id/facet）。</typeparam>
public sealed class KeyedAxisSet<TDescriptor> where TDescriptor : class, IKeyedAxisItem
{
    private readonly IReadOnlyList<string> _axes;
    private readonly IReadOnlyDictionary<string, KeyedCatalog<TDescriptor>> _byAxis;

    /// <param name="items">全部轴项（声明序 = 呈现序；同轴同 id 重复 ⇒ 抛）。</param>
    public KeyedAxisSet(IEnumerable<TDescriptor> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var all = items.ToArray();
        var order = new List<string>(all.Length);
        var grouped = new Dictionary<string, List<TDescriptor>>(StringComparer.Ordinal);
        foreach (var item in all)
        {
            ArgumentNullException.ThrowIfNull(item);
            var axis = item.Axis;
            if (string.IsNullOrWhiteSpace(axis))
            {
                throw new InvalidOperationException("轴集装配：轴项缺轴名（axis 必填）。");
            }

            if (!grouped.TryGetValue(axis, out var bucket))
            {
                bucket = new List<TDescriptor>();
                grouped[axis] = bucket;
                order.Add(axis);
            }

            bucket.Add(item);
        }

        var byAxis = new Dictionary<string, KeyedCatalog<TDescriptor>>(grouped.Count, StringComparer.Ordinal);
        foreach (var axis in order)
        {
            // 每轴一个目录（禁多轴共用一个 catalog）：声明序即呈现序，同键重复由目录 fail-fast。
            byAxis[axis] = new KeyedCatalog<TDescriptor>(grouped[axis], static item => item.Id);
        }

        _axes = order;
        _byAxis = byAxis;
    }

    /// <summary>轴登记序（首次出现序）。</summary>
    public IReadOnlyList<string> Axes => _axes;

    /// <summary>轴的轴项（声明序）；未登记轴 ⇒ 空表（渲染侧遍历「空表不炸」）。</summary>
    /// <param name="axis">轴名。</param>
    public IReadOnlyList<TDescriptor> Items(string? axis)
        => !string.IsNullOrWhiteSpace(axis) && _byAxis.TryGetValue(axis!, out var catalog)
            ? catalog.All
            : Array.Empty<TDescriptor>();

    /// <summary>轴的轴项；未登记轴 ⇒ 抛（查询侧 default-deny，禁回退默认轴）。</summary>
    /// <param name="axis">轴名。</param>
    public IReadOnlyList<TDescriptor> RequireAxis(string? axis)
    {
        if (!string.IsNullOrWhiteSpace(axis) && _byAxis.TryGetValue(axis!, out var catalog))
        {
            return catalog.All;
        }

        throw new ArgumentException($"未登记的轴 '{axis}'（已登记：{string.Join("/", _axes)}）", nameof(axis));
    }

    /// <summary>取轴项（轴或 id 未命中 ⇒ false，不伪造默认项）。</summary>
    /// <param name="axis">轴名。</param>
    /// <param name="id">轴内 id。</param>
    /// <param name="item">轴项（未命中为 null）。</param>
    public bool TryGet(string? axis, string? id, out TDescriptor? item)
    {
        item = null;
        return !string.IsNullOrWhiteSpace(axis)
            && _byAxis.TryGetValue(axis!, out var catalog)
            && catalog.TryGet(id, out var found)
            && (item = found) is not null;
    }

    /// <summary>取轴项；未命中 ⇒ 抛（装配期显式失败，禁回落默认项）。</summary>
    /// <param name="axis">轴名。</param>
    /// <param name="id">轴内 id。</param>
    public TDescriptor Require(string? axis, string? id)
        => TryGet(axis, id, out var item)
            ? item!
            : throw new ArgumentException($"轴集未声明：(axis={axis ?? "(null)"}, id={id ?? "(null)"})", nameof(id));

    /// <summary>取 facet 值；轴项或 facet 未声明 ⇒ 抛（禁空串兜底）。</summary>
    /// <param name="axis">轴名。</param>
    /// <param name="id">轴内 id。</param>
    /// <param name="facet">facet 名。</param>
    public string RequireFacet(string? axis, string? id, string facet)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(facet);
        var item = Require(axis, id);
        return item.TryFacet(facet, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value!
            : throw new InvalidOperationException($"轴项 '{axis}.{id}' 缺 facet '{facet}'（禁空串兜底）。");
    }
}
