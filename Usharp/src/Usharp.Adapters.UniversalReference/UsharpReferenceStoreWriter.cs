using Plate.DslMethod;
using UniversalWorkflowFramework.Core.Models;
using UniversalWorkflowFramework.Relations.Kernel;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Adapters.UniversalReference;

/// <summary>
/// 引用图落库（**宿主显式调用**，编译期不写库）：
/// <list type="bullet">
/// <item><b>资源</b>：键型空间坐标（<c>ResourceType=空间号</c> / <c>Id=坐标键</c>）、流号（<c>workflow</c>）、
/// <c>[Node]</c> 名（<c>node</c>）、兜底（<c>resource</c>）。值型空间坐标**不落图**（属性面）。</item>
/// <item><b>引用</b>：落图边（不含 <c>Over</c>/<c>RowRef</c>），<c>refType</c> = <c>ur=</c> 值 ∨ 边类型原名
/// —— 走 <see cref="IResourceReferenceStore"/> 的 <c>string refType</c> 通道，**不塌缩**。</item>
/// </list>
/// </summary>
public sealed class UsharpReferenceStoreWriter
{
    private readonly IResourceReferenceStore _store;

    public UsharpReferenceStoreWriter(IResourceReferenceStore store, UsharpEdgeTypeMap? map = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Map = map ?? new UsharpEdgeTypeMap();
    }

    /// <summary>边类型映射表（宿主可另行调用 <see cref="UsharpEdgeTypeMap.Validate"/> 做映射闸A）。</summary>
    public UsharpEdgeTypeMap Map { get; }

    /// <summary>写入资源与引用；返回写入的引用条数（兼容旧签名，不执行删除对账）。</summary>
    public async Task<int> WriteAsync(UsharpCompilation compilation, CancellationToken ct = default)
        => (await SyncAsync(compilation, reconcile: false, ct).ConfigureAwait(false)).ReferencesAttempted;

    /// <summary>
    /// 写入并（可选）按本次声明快照对账。reconcile=true 时删除存储中由 Usharp 管理、
    /// 但本次已消失的边/资源；无法读回完整图或删除失败时，结果会明确标记未对账，不伪称成功。
    /// </summary>
    public async Task<UsharpGraphSyncResult> SyncAsync(
        UsharpCompilation compilation, bool reconcile = true, CancellationToken ct = default,
        string? sourceId = null)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        // 两阶段：先解析全部边（未知端点在此登记兜底资源），再统一落资源与引用。
        var endpoints = EndpointIndex.Build(compilation);
        var edges = UsharpEdgeSelection.GraphEdges(compilation)
            .Select(edge => (
                Source: endpoints.Resolve(edge.Source),
                Target: endpoints.Resolve(edge.Target),
                Type: compilation.Declarations.EdgeRefType(edge.Type)))
            .ToList();

        IReadOnlyDictionary<string, object>? sourceMetadata = string.IsNullOrWhiteSpace(sourceId)
            ? null
            : new Dictionary<string, object>(StringComparer.Ordinal) { ["usharpSource"] = sourceId };
        foreach (var resource in endpoints.Resources)
            await _store.AddResourceAsync(resource, metadata: sourceMetadata, ct: ct).ConfigureAwait(false);

        foreach (var edge in edges)
        {
            await _store.AddReferenceAsync(
                edge.Source, edge.Target, edge.Type, ct: ct).ConfigureAwait(false);
        }

        var result = new UsharpGraphSyncResult(
            ReferencesAttempted: edges.Count,
            ResourcesAttempted: endpoints.Resources.Count);

        if (!reconcile) return result with { Reconciled = false, SkippedReason = "reconcile-disabled" };
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return result with
            {
                Reconciled = false,
                SkippedReason = "source-id-required",
                Warnings = new[] { "未提供 sourceId：为避免误删其他来源的同类型图资源，本次只写入、不执行删除对账。" },
            };
        }

        var warnings = new List<string>();
        var deletedEdges = 0;
        var deletedResources = 0;
        try
        {
            // 只枚举资源；边按本次资源逐个读回。无法读边的后端会在此显式降级。
            var allResources = await _store.GetAllResourcesAsync(ct).ConfigureAwait(false);
            var desiredResourceKeys = endpoints.Resources
                .Select(RelationEndpoints.KeyOf)
                .ToHashSet(StringComparer.Ordinal);
            var managedTypes = endpoints.Resources
                .Select(r => r.ResourceType)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Append(RelationEndpoints.WorkflowType)
                .Append(RelationEndpoints.NodeType)
                .Append(RelationEndpoints.ResourceType)
                .ToHashSet(StringComparer.Ordinal);
            var typeManagedResources = allResources
                .Where(r => r.Identifier.ResourceType is not null
                    && managedTypes.Contains(r.Identifier.ResourceType))
                .ToList();
            // 来源标记是删除边界，不能再被“本轮仍存在的类型”限制：
            // 某空间最后一个坐标消失后，其旧类型已不在 desired endpoints 中，仍必须参与对账。
            var managedResources = allResources
                .Where(r => BelongsToSource(r, sourceId))
                .ToList();
            var untagged = typeManagedResources.Count(r => !HasSourceMetadata(r));
            if (untagged > 0)
            {
                warnings.Add($"有 {untagged} 个 Usharp 类型资源缺少来源标记，未纳入 sourceId='{sourceId}' 的删除对账；"
                    + "为避免误删，本次不声称全量对账完成。");
            }

            foreach (var resource in managedResources)
            {
                ct.ThrowIfCancellationRequested();
                if (desiredResourceKeys.Contains(RelationEndpoints.KeyOf(resource.Identifier))) continue;

                try
                {
                    var outgoing = await _store.GetReferencesAsync(
                        resource.Identifier, includeIncoming: false, ct).ConfigureAwait(false);
                    foreach (var reference in outgoing.Where(r => !r.IsIncoming))
                    {
                        await _store.RemoveReferenceAsync(
                            reference.Source, reference.Target, reference.RefType, ct).ConfigureAwait(false);
                        deletedEdges++;
                    }
                }
                catch (Exception ex) when (ex is NotSupportedException or NotImplementedException)
                {
                    warnings.Add($"陈旧资源 '{RelationEndpoints.KeyOf(resource.Identifier)}' 的出边无法读回/删除：{ex.Message}");
                }

                await _store.RemoveResourceAsync(resource.Identifier, ct: ct).ConfigureAwait(false);
                deletedResources++;
            }

            foreach (var resource in managedResources)
            {
                ct.ThrowIfCancellationRequested();
                // 已删除的陈旧资源不再读边；其关联边应由 RemoveResource 级联或随资源失效。
                if (!desiredResourceKeys.Contains(RelationEndpoints.KeyOf(resource.Identifier))) continue;
                IReadOnlyList<ResourceReference> references;
                try
                {
                    references = await _store.GetReferencesAsync(
                        resource.Identifier, includeIncoming: false, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is NotSupportedException or NotImplementedException)
                {
                    warnings.Add($"后端不支持边读回，陈旧边未对账：{ex.Message}");
                    continue;
                }

                foreach (var reference in references)
                {
                    if (reference.IsIncoming) continue;
                    var sourceKey = RelationEndpoints.KeyOf(reference.Source);
                    var targetKey = RelationEndpoints.KeyOf(reference.Target);
                    if (!desiredResourceKeys.Contains(sourceKey) || !desiredResourceKeys.Contains(targetKey))
                        continue;

                    var exists = edges.Any(e =>
                        RelationEndpoints.KeyOf(e.Source) == sourceKey
                        && RelationEndpoints.KeyOf(e.Target) == targetKey
                        && string.Equals(e.Type, reference.RefType, StringComparison.Ordinal));
                    if (exists) continue;

                    await _store.RemoveReferenceAsync(
                        reference.Source, reference.Target, reference.RefType, ct).ConfigureAwait(false);
                    deletedEdges++;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"图对账未完成：{ex.GetType().Name}: {ex.Message}");
        }

        return result with
        {
            DeletedReferences = deletedEdges,
            DeletedResources = deletedResources,
            Reconciled = warnings.Count == 0,
            Warnings = warnings,
            SkippedReason = warnings.Count == 0 ? null : "reconcile-incomplete",
        };
    }

    private static bool BelongsToSource(Resource resource, string sourceId)
    {
        if (resource.Metadata is null) return false;
        foreach (var key in SourceMetadataKeys)
        {
            if (!resource.Metadata.TryGetValue(key, out var value) || value is null) continue;
            if (string.Equals(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
                sourceId, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static bool HasSourceMetadata(Resource resource)
        => resource.Metadata is not null
           && SourceMetadataKeys.Any(key => resource.Metadata.ContainsKey(key));

    private static readonly string[] SourceMetadataKeys =
        { "source", "sourceId", "usharpSource", "declarationSource" };

    /// <summary>端点 → 资源标识（键型空间坐标优先，其次流号 / <c>[Node]</c> 名，最后兜底）。</summary>
    private sealed class EndpointIndex
    {
        private readonly Dictionary<string, ResourceIdentifier> _byToken = new(StringComparer.Ordinal);
        private readonly List<ResourceIdentifier> _resources = new();
        private readonly HashSet<string> _resourceKeys = new(StringComparer.Ordinal);

        /// <summary>登记序资源清单（与 <see cref="WriteAsync"/> 的资源登记同一枚举）。</summary>
        public IReadOnlyList<ResourceIdentifier> Resources => _resources;

        public static EndpointIndex Build(UsharpCompilation compilation)
        {
            var index = new EndpointIndex();

            foreach (var space in compilation.Spaces.Spaces.Where(s => s.Kind == UsharpSpaceKind.Keys))
                foreach (var axis in space.Axes)
                    index.Add(axis.Name, space.SpaceId);

            foreach (var flow in compilation.Flows) index.Add(flow.FlowId, RelationEndpoints.WorkflowType);
            foreach (var node in compilation.Declarations.Nodes)
            {
                if (string.IsNullOrWhiteSpace(node.Name)) continue;
                index.Add(node.Name, RelationEndpoints.NodeType);
            }

            return index;
        }

        public ResourceIdentifier Resolve(string? token)
        {
            if (token is not null && _byToken.TryGetValue(token, out var id)) return id;

            // 兜底端点被引用却从未登记 = 落库悬空 resource（E-11）：解析时同步登记。
            var fallback = RelationEndpoints.Create(RelationEndpoints.ResourceType, token ?? string.Empty);
            if (token is not null && _resourceKeys.Add(RelationEndpoints.KeyOf(fallback)))
                _resources.Add(fallback);
            return fallback;
        }

        private void Add(string token, string resourceType)
        {
            // 资源登记按 (资源类型, Id) 去重（同名 token 可同时是坐标与节点 ⇒ 两条资源各登记一次）；
            // 端点解析仍取首个登记（与闸A「声明序首个」口径一致）。
            var resource = RelationEndpoints.Create(resourceType, token);
            if (_resourceKeys.Add(RelationEndpoints.KeyOf(resource))) _resources.Add(resource);
            _byToken.TryAdd(token, resource);
        }
    }
}

/// <summary>图写入/对账结果。Attempted 是调用次数，不冒充存储端实际新增数。</summary>
public sealed record UsharpGraphSyncResult(
    int ReferencesAttempted,
    int ResourcesAttempted,
    int DeletedReferences = 0,
    int DeletedResources = 0,
    bool Reconciled = false,
    string? SkippedReason = null)
{
    /// <summary>未完成对账/不支持操作的明确警告；默认空快照。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}
