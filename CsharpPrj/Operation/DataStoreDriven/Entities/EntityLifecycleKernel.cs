using System;
using System.Collections.Generic;
using System.Linq;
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
public sealed class EntityLifecycleKernel : IEntityLifecyclePort, IEntityMaterializer
{
    private readonly EntityDomainRegistry _domains;
    private readonly Func<string, IStoreRowPort?> _rowPortOf;
    private readonly Func<IDeleteFabric?>? _deletesProvider;

    /// <param name="domains">实体域注册表（唯一取用面）。</param>
    /// <param name="rowPortOf">存储域键 → 行端口（未装配 ⇒ null）。</param>
    /// <param name="deletesProvider">删除流水线取用（延迟到首次 cleanup；null 或返回 null ⇒ 清理面显式拒绝）。</param>
    /// <param name="enforce">物化 required 未满足时是否由调用方硬失败（shadow=false 只可见化；翻档一行）。</param>
    public EntityLifecycleKernel(
        EntityDomainRegistry domains,
        Func<string, IStoreRowPort?> rowPortOf,
        Func<IDeleteFabric?>? deletesProvider = null,
        bool enforce = false)
    {
        _domains = domains ?? throw new ArgumentNullException(nameof(domains));
        _rowPortOf = rowPortOf ?? throw new ArgumentNullException(nameof(rowPortOf));
        _deletesProvider = deletesProvider;
        Enforce = enforce;
    }

    /// <inheritdoc />
    public bool Enforce { get; }

    /// <inheritdoc />
    public async Task<EntityLandingFacts> LandAsync(
        EntityRef entity, LandingMode mode = LandingMode.EnsureEndpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ct.ThrowIfCancellationRequested();

        var receipt = await MaterializeAsync(entity, ct).ConfigureAwait(false);
        var row = ToFace(receipt.Carriers.FirstOrDefault(IsRowCarrier), "row-carrier-undeclared");
        var endpoint = mode == LandingMode.RowOnly
            ? EntityFace.NotApplicable("row-only")
            : ToFace(receipt.Carriers.FirstOrDefault(IsEndpointCarrier), "endpoint-carrier-undeclared");
        return new EntityLandingFacts(entity.Id, row, endpoint, receipt.AllRequiredPresent);
    }

    /// <inheritdoc />
    public Task<MaterializeReceipt> MaterializeAsync(EntityRef entity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return MaterializeCoreAsync(entity.EntityType, entity.Id, ct);
    }

    /// <inheritdoc />
    public Task<MaterializeReceipt> MaterializeAsync(string entityType, string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return MaterializeCoreAsync(entityType, id, ct);
    }

    private async Task<MaterializeReceipt> MaterializeCoreAsync(
        string entityType, string id, CancellationToken ct)
    {
        var domain = _domains.TryResolve(entityType);
        if (domain is null)
        {
            return new MaterializeReceipt(id, MaterializeOutcome.Undecidable,
                new[] { new CarrierResult("entity", "descriptor", CarrierRequirement.Required,
                    CarrierState.Unknown, "descriptor-unregistered") }, false);
        }

        var specs = domain.Carriers is { Count: > 0 } declared ? declared : DefaultCarriers(domain);
        var results = new List<CarrierResult>(specs.Count);
        var hadMissing = false;

        foreach (var spec in specs)
        {
            var result = await ProbeCarrierAsync(domain, spec, id, ct).ConfigureAwait(false);
            if (result.State == CarrierState.Missing)
            {
                hadMissing = true;
                if (spec.RepairId.Length > 0 && domain.Mirror is not null)
                {
                    var repaired = await RepairAsync(domain, id, ct).ConfigureAwait(false);
                    result = repaired
                        ? await ProbeCarrierAsync(domain, spec, id, ct).ConfigureAwait(false)
                        : result with { ReasonCode = "repair-failed" };
                }
            }

            results.Add(result);
        }

        return new MaterializeReceipt(id, DecideOutcome(results, hadMissing), results, hadMissing);
    }

    private static MaterializeOutcome DecideOutcome(IReadOnlyList<CarrierResult> results, bool hadMissing)
    {
        var required = results.Where(r => r.Requirement == CarrierRequirement.Required).ToList();
        if (required.Count == 0) return MaterializeOutcome.Undecidable;
        if (required.All(r => r.State == CarrierState.Present))
            return hadMissing ? MaterializeOutcome.Repaired : MaterializeOutcome.Materialized;
        if (required.All(r => r.State == CarrierState.Unknown)) return MaterializeOutcome.Undecidable;
        return MaterializeOutcome.PartiallyMissing;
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

    private static IReadOnlyList<EntityCarrierSpec> DefaultCarriers(EntityDomain domain) => new[]
    {
        new EntityCarrierSpec("row", domain.StoreDomain ?? domain.EntityType, "NodeKey",
            CarrierRequirement.Required, "row.exists", "row.upsert"),
        new EntityCarrierSpec("endpoint", "graph", domain.EntityType + ".{key}",
            CarrierRequirement.Required, "graph.endpoint", "graph.ensure"),
    };

    private async Task<CarrierResult> ProbeCarrierAsync(
        EntityDomain domain, EntityCarrierSpec spec, string id, CancellationToken ct)
    {
        try
        {
            if (spec.ProbeId.StartsWith("row.", StringComparison.Ordinal)
                || string.Equals(spec.Place, domain.StoreDomain ?? domain.EntityType, StringComparison.Ordinal))
            {
                var row = ReadRow(domain, id);
                return new CarrierResult(spec.CarrierId, spec.Place, spec.Requirement,
                    ToCarrierState(row.State), row.ReasonCode);
            }

            if (spec.ProbeId.StartsWith("graph.", StringComparison.Ordinal)
                || string.Equals(spec.Place, "graph", StringComparison.Ordinal))
            {
                var endpoint = await ProbeEndpointAsync(domain, id, ct).ConfigureAwait(false);
                return new CarrierResult(spec.CarrierId, spec.Place, spec.Requirement,
                    ToCarrierState(endpoint.State), endpoint.ReasonCode);
            }

            return new CarrierResult(spec.CarrierId, spec.Place, spec.Requirement,
                CarrierState.Unknown, "probe-adapter-unavailable:" + spec.ProbeId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CarrierResult(spec.CarrierId, spec.Place, spec.Requirement,
                CarrierState.Unknown, "probe-" + ex.GetType().Name);
        }
    }

    private static async Task<bool> RepairAsync(EntityDomain domain, string id, CancellationToken ct)
    {
        if (domain.Mirror is null) return false;
        try
        {
            await domain.Mirror(id, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRowCarrier(CarrierResult r)
        => r.CarrierId == "row" || r.Place.StartsWith("ur_", StringComparison.Ordinal);

    private static bool IsEndpointCarrier(CarrierResult r)
        => r.CarrierId == "endpoint" || string.Equals(r.Place, "graph", StringComparison.Ordinal);

    private static CarrierState ToCarrierState(EntityFaceState state) => state switch
    {
        EntityFaceState.Exists => CarrierState.Present,
        EntityFaceState.Missing => CarrierState.Missing,
        EntityFaceState.NotApplicable => CarrierState.NotApplicable,
        _ => CarrierState.Unknown,
    };

    private static EntityFace ToFace(CarrierResult result, string missingReason)
    {
        if (string.IsNullOrWhiteSpace(result.CarrierId)) return EntityFace.Unobservable(missingReason);
        return result.State switch
        {
            CarrierState.Present => EntityFace.Exists(),
            CarrierState.Missing => EntityFace.Missing(result.ReasonCode),
            CarrierState.NotApplicable => EntityFace.NotApplicable(result.ReasonCode ?? "not-applicable"),
            _ => EntityFace.Unobservable(result.ReasonCode ?? "carrier-unobservable"),
        };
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
