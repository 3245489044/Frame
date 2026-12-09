using UniversalWorkflowFramework.Core.Models;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace UniversalWorkflowFramework.Relations.Kernel;

/// <summary>
/// 声明驱动的关系内核：<b>唯一写入口</b>（<see cref="IRelationCommandPort"/>）。
/// <para>算法：plan 解析 → 边声明检查 → 端点构造 → 探针 → 不变量 → duplicate → 唯一写边（UR 端口）。</para>
/// </summary>
public sealed partial class DeclaredRelationKernel : IRelationCommandPort
{
    private readonly IResourceReferenceStore _store;
    private readonly RelationPlanCatalog _catalog;
    private readonly IRelationPolicy _policy;
    private readonly IWorkflowNamespace _namespaces;
    private readonly IEntityExistenceProbe _probe;
    private readonly bool _probeAssembled;
    private readonly RelationInvariantChecker _invariants;
    private readonly IRelationDiagnostics? _diagnostics;
    private readonly IRelationContainerResolver? _containers;
    private readonly IRelationGuardEvaluator? _guards;
    private readonly IEdgeStampRepairPort? _stampRepair;
    private readonly bool _stampRepairAssembled;

    /// <summary>端点投影（实体域声明；null ⇒ 旧 <see cref="RelationEndpoints.Create"/>）。</summary>
    private readonly Func<string, string, string?, ResourceIdentifier>? _endpoints;

    public DeclaredRelationKernel(
        IResourceReferenceStore store,
        RelationPlanCatalog catalog,
        IRelationPolicy policy,
        IWorkflowNamespace namespaces,
        IEntityExistenceProbe? probe = null,
        IRelationDiagnostics? diagnostics = null,
        IRelationContainerResolver? containers = null,
        IRelationGuardEvaluator? guards = null,
        IEdgeStampRepairPort? stampRepair = null,
        Func<string, string, string?, ResourceIdentifier>? endpoints = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _namespaces = namespaces ?? throw new ArgumentNullException(nameof(namespaces));
        _probeAssembled = probe is not null;
        _probe = probe ?? UnassembledEntityExistenceProbe.Instance;
        _diagnostics = diagnostics;
        _containers = containers;
        _guards = guards;
        _stampRepairAssembled = stampRepair is not null;
        _stampRepair = stampRepair;
        _endpoints = endpoints;
        _invariants = new RelationInvariantChecker(store);
    }

    /// <summary>端点构造（唯一投影；域声明缺省 ⇒ 旧形态）。</summary>
    private ResourceIdentifier CreateEndpoint(string entityType, string key, string? location)
        => _endpoints is null
            ? RelationEndpoints.Create(entityType, key, location)
            : _endpoints(entityType, key, location);

    /// <summary>声明反查：走与写路径同源的解析（含 [Edge] 声明/废弃检查），未声明 ⇒ null（禁返回未校验描述）。</summary>
    public RelationOperation? Describe(string operation)
        => TryResolve(operation, out var plan, out _) ? plan : null;
}
