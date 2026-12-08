using System;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using UniversalWorkflowFramework.Relations;
using UniversalWorkflowFramework.Relations.Mounting;
using UniversalWorkflowFramework.StorageFramework.Delete;

namespace Operation.DataStoreDriven.Entities;

/// <summary>
/// 实体生命周期唯一编排实现（零领域分支）：
/// 落地 = 行读 → 端点确保 → 端点读回；清理 = 删除流水线 → 行/端点复读。
/// <para>所有域差异（行键候选 / 端点镜像 / 探针 / 删除配方）来自 <see cref="EntityDomain"/> 注册数据。</para>
/// <para>失败面语义：端口未装配 / 读面抛错 ⇒ <see cref="EntityFaceState.Unobservable"/>；
/// 未声明面 ⇒ <see cref="EntityFaceState.NotApplicable"/>；两者都<b>不得</b>被读成「不存在」。</para>
/// </summary>
public sealed class EntityLifecycleKernel : IEntityLifecyclePort
{
    private readonly EntityDomainRegistry _domains;
    private readonly Func<string, IStoreRowPort?> _rowPortOf;
    private readonly Func<IDeleteFabric?>? _deletesProvider;

    /// <param name="domains">实体域注册表（唯一取用面）。</param>
    /// <param name="rowPortOf">存储域键 → 行端口（未装配 ⇒ null）。</param>
    /// <param name="deletesProvider">删除流水线取用（延迟到首次 cleanup；null 或返回 null ⇒ 清理面显式拒绝）。</param>
    public EntityLifecycleKernel(
        EntityDomainRegistry domains,
        Func<string, IStoreRowPort?> rowPortOf,
        Func<IDeleteFabric?>? deletesProvider = null)
    {
        _domains = domains ?? throw new ArgumentNullException(nameof(domains));
        _rowPortOf = rowPortOf ?? throw new ArgumentNullException(nameof(rowPortOf));
        _deletesProvider = deletesProvider;
    }

    /// <inheritdoc />
    public async Task<EntityLandingFacts> LandAsync(
        EntityRef entity, LandingMode mode = LandingMode.EnsureEndpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ct.ThrowIfCancellationRequested();

        var domain = _domains.TryResolve(entity.EntityType);
        if (domain is null)
        {
            var unregistered = EntityFace.Unobservable("descriptor-unregistered");
            return new EntityLandingFacts(entity.Id, unregistered, unregistered, false);
        }

        var row = ReadRow(domain, entity.Id);
        var endpoint = mode == LandingMode.RowOnly
            ? EntityFace.NotApplicable("row-only")
            : await EnsureEndpointAsync(domain, entity.Id, ct).ConfigureAwait(false);

        var ok = row.State == EntityFaceState.Exists
                 && endpoint.State is EntityFaceState.Exists or EntityFaceState.NotApplicable;
        return new EntityLandingFacts(entity.Id, row, endpoint, ok);
    }

    /// <inheritdoc />
    public async Task<EntityPurgeFacts> PurgeAsync(
        EntityRef entity, PurgeMode mode = PurgeMode.Cascade, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ct.ThrowIfCancellationRequested();

        var domain = _domains.TryResolve(entity.EntityType);
        if (domain is null) return EntityPurgeFacts.Rejected(entity.Id, "descriptor-unregistered");
        if (string.IsNullOrWhiteSpace(domain.PurgeRecipe))
            return EntityPurgeFacts.NotApplicable(entity.Id, "purge-not-declared");

        var deletes = _deletesProvider?.Invoke();
        if (deletes is null) return EntityPurgeFacts.Rejected(entity.Id, "delete-fabric-unattached");

        var request = new DeleteRequest(
            domain.StoreDomain ?? domain.EntityType,
            new[] { entity.Id },
            Intent: "user_requested",
            Actor: "entity-lifecycle",
            Mode: mode == PurgeMode.Direct ? DeleteMode.Direct : DeleteMode.Auto);

        var receipt = await deletes.DeleteAsync(request, ct).ConfigureAwait(false);
        if (receipt.Items.Count == 0) return EntityPurgeFacts.Rejected(entity.Id, "delete-fabric-empty");

        var rowAfter = ReadRow(domain, entity.Id);
        var endpointAfter = await ProbeEndpointAsync(domain, entity.Id, ct).ConfigureAwait(false);
        return EntityPurgeFacts.From(receipt.Items[0], rowAfter, endpointAfter);
    }

    private EntityFace ReadRow(EntityDomain domain, string id)
    {
        IStoreRowPort? port;
        try
        {
            port = _rowPortOf(domain.StoreDomain ?? domain.EntityType);
        }
        catch (Exception ex)
        {
            return EntityFace.Unobservable("row-port-" + ex.GetType().Name);
        }

        if (port is null) return EntityFace.Unobservable("row-port-unattached");

        var candidates = domain.Keys.RowKeyCandidates(id);
        if (candidates.Count == 0) return EntityFace.Unobservable("key-unresolvable");

        try
        {
            foreach (var key in candidates)
            {
                if (!string.IsNullOrWhiteSpace(key) && port.TryRead(key, out _)) return EntityFace.Exists();
            }

            return EntityFace.Missing();
        }
        catch (Exception ex)
        {
            return EntityFace.Unobservable("row-read-" + ex.GetType().Name);
        }
    }

    private async Task<EntityFace> EnsureEndpointAsync(EntityDomain domain, string id, CancellationToken ct)
    {
        if (domain.Mirror is null) return EntityFace.NotApplicable("mirror-not-declared");

        try
        {
            await domain.Mirror(id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return EntityFace.Unobservable("mirror-" + ex.GetType().Name);
        }

        return await ProbeEndpointAsync(domain, id, ct).ConfigureAwait(false);
    }

    private static async Task<EntityFace> ProbeEndpointAsync(EntityDomain domain, string id, CancellationToken ct)
    {
        if (domain.Probe is null) return EntityFace.NotApplicable("probe-not-declared");

        try
        {
            var state = await domain.Probe.ProbeAsync(domain.EntityType, id, ct).ConfigureAwait(false);
            return state switch
            {
                EntityExistence.Exists => EntityFace.Exists(),
                EntityExistence.Missing => EntityFace.Missing(),
                _ => EntityFace.Unobservable("probe-unobservable"),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return EntityFace.Unobservable("probe-" + ex.GetType().Name);
        }
    }
}
