using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using Plate.DslMethod.Usharp;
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
public sealed class EntityLifecycleKernel : IEntityLifecyclePort, IEntityMaterializer, IEntityFaceQuery
{
    private readonly EntityDomainRegistry _domains;
    private readonly Func<string, IStoreRowPort?> _rowPortOf;
    private readonly Func<IDeleteFabric?>? _deletesProvider;
    private readonly EntityCarrierAdapterRegistry _carriers;

    /// <param name="domains">实体域注册表（唯一取用面）。</param>
    /// <param name="rowPortOf">存储域键 → 行端口（未装配 ⇒ null）。</param>
    /// <param name="carriers">载体适配器注册表（<c>probe=</c>/<c>repair=</c> 的唯一执行面；必填，禁回落按实体类型分支）。</param>
    /// <param name="deletesProvider">删除流水线取用（延迟到首次 cleanup；null 或返回 null ⇒ 清理面显式拒绝）。</param>
    public EntityLifecycleKernel(
        EntityDomainRegistry domains,
        Func<string, IStoreRowPort?> rowPortOf,
        EntityCarrierAdapterRegistry carriers,
        Func<IDeleteFabric?>? deletesProvider = null)
    {
        _domains = domains ?? throw new ArgumentNullException(nameof(domains));
        _rowPortOf = rowPortOf ?? throw new ArgumentNullException(nameof(rowPortOf));
        _carriers = carriers ?? throw new ArgumentNullException(nameof(carriers));
        _deletesProvider = deletesProvider;
    }

    /// <inheritdoc />
    public async Task<EntityLandingFacts> LandAsync(
        EntityRef entity, LandingMode mode = LandingMode.EnsureEndpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ct.ThrowIfCancellationRequested();

        // RowOnly = 只读行面：不得先跑完整物化（否则只读模式有端点写副作用）。
        if (mode == LandingMode.RowOnly)
        {
            var rowOnlyDomain = _domains.TryResolve(entity.EntityType);
            var rowOnly = rowOnlyDomain is null
                ? EntityFace.Unobservable("descriptor-unregistered")
                : ReadRow(rowOnlyDomain, entity.Id);
            return new EntityLandingFacts(
                entity.Id, rowOnly, EntityFace.NotApplicable("row-only"),
                rowOnly.State == EntityFaceState.Exists);
        }

        var receipt = await MaterializeAsync(entity, ct).ConfigureAwait(false);
        var row = ToFace(receipt.Carriers.FirstOrDefault(IsRowCarrier), "row-carrier-undeclared");
        var endpoint = ToFace(receipt.Carriers.FirstOrDefault(IsEndpointCarrier), "endpoint-carrier-undeclared");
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

        var specs = domain.Carriers ?? (IReadOnlyList<EntityCarrierSpec>)Array.Empty<EntityCarrierSpec>();
        if (specs.Count == 0)
        {
            // 未声明载体集 ⇒ 可用性不可判定（禁代码兜底造第二真源：声明是唯一来源）。
            return new MaterializeReceipt(id, MaterializeOutcome.Undecidable,
                new[] { new CarrierResult("carriers", "declaration", CarrierRequirement.Required,
                    CarrierState.Unknown, "carriers-undeclared") }, false);
        }

        var results = new List<CarrierResult>(specs.Count);
        var hadMissing = false;

        foreach (var spec in specs)
        {
            var result = await ProbeCarrierAsync(domain, spec, id, ct).ConfigureAwait(false);
            if (result.State == CarrierState.Missing)
            {
                hadMissing = true;
                if (spec.RepairId.Length > 0)
                {
                    var repaired = await RepairCarrierAsync(domain, spec, id, ct).ConfigureAwait(false);
                    result = repaired.Repaired
                        ? await ProbeCarrierAsync(domain, spec, id, ct).ConfigureAwait(false)
                        : result with { ReasonCode = repaired.ReasonCode ?? "repair-failed" };
                }
            }

            results.Add(result);
        }

        return new MaterializeReceipt(id, DecideOutcome(results, hadMissing), results, hadMissing);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 只读语义：逐载体 <see cref="ProbeCarrierAsync"/>，<b>不走</b> repair 分支（探测与补写分离）。
    /// 未注册实体 ⇒ Undecidable + <c>descriptor-unregistered</c>（禁折叠为 Missing）。
    /// </remarks>
    public async Task<EntityFaceSnapshot> InspectAsync(EntityRef entity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ct.ThrowIfCancellationRequested();

        var domain = _domains.TryResolve(entity.EntityType);
        if (domain is null)
        {
            return new EntityFaceSnapshot(entity.EntityType, entity.Id,
                EntityFaceQueryOutcome.Undecidable, System.Array.Empty<CarrierResult>(),
                "descriptor-unregistered");
        }

        var specs = domain.Carriers ?? (IReadOnlyList<EntityCarrierSpec>)Array.Empty<EntityCarrierSpec>();
        if (specs.Count == 0)
        {
            return new EntityFaceSnapshot(entity.EntityType, entity.Id,
                EntityFaceQueryOutcome.Undecidable, System.Array.Empty<CarrierResult>(), "carriers-undeclared");
        }

        var results = new List<CarrierResult>(specs.Count);
        foreach (var spec in specs)
            results.Add(await ProbeCarrierAsync(domain, spec, entity.Id, ct).ConfigureAwait(false));

        var revision = ReadRowRevision(domain, entity.Id);
        return new EntityFaceSnapshot(
            entity.EntityType,
            entity.Id,
            DecideQueryOutcome(results),
            results,
            Revision: revision.Revision,
            RevisionSupported: revision.Supported);
    }

    /// <summary>行载体版本（只读）：<c>[Doc]</c> 的 <c>__rev</c>；缺失/不可解析 ⇒ 0 + 不支持（禁 mtime 冒充）。</summary>
    private (long Revision, bool Supported) ReadRowRevision(EntityDomain domain, string id)
    {
        IStoreRowPort? port;
        try
        {
            port = _rowPortOf(domain.StoreDomain ?? domain.EntityType);
        }
        catch (Exception)
        {
            return (0, false);
        }

        if (port is null || !port.TryRead(id, out var docText) || string.IsNullOrWhiteSpace(docText))
            return (0, false);

        var raw = UsharpGet.Extract(docText, "$.__rev");
        return long.TryParse(raw, out var revision) && revision > 0
            ? (revision, true)
            : (0, false);
    }

    /// <summary>只读结论：required 全 Present ⇒ Satisfied；有 Missing ⇒ Unsatisfied；其余 ⇒ Undecidable。</summary>
    private static EntityFaceQueryOutcome DecideQueryOutcome(IReadOnlyList<CarrierResult> results)
    {
        var required = results.Where(r => r.Requirement == CarrierRequirement.Required).ToList();
        if (required.Count == 0) return EntityFaceQueryOutcome.Undecidable;
        if (required.All(r => r.State == CarrierState.Present)) return EntityFaceQueryOutcome.Satisfied;
        if (required.Any(r => r.State == CarrierState.Missing)) return EntityFaceQueryOutcome.Unsatisfied;
        return EntityFaceQueryOutcome.Undecidable;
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
        var endpointAfter = await ProbeEndpointCarrierAsync(domain, entity.Id, ct).ConfigureAwait(false);
        return EntityPurgeFacts.From(receipt.Items[0], rowAfter, endpointAfter);
    }

    /// <summary>
    /// 端点载体复读（清理面）：取声明面 <c>place=graph</c> 的载体，经同一适配器注册表判定
    /// （禁另起一套端点读法）。未声明端点载体 ⇒ <see cref="EntityFace.NotApplicable"/>。
    /// </summary>
    private async Task<EntityFace> ProbeEndpointCarrierAsync(EntityDomain domain, string id, CancellationToken ct)
    {
        var specs = domain.Carriers ?? (IReadOnlyList<EntityCarrierSpec>)Array.Empty<EntityCarrierSpec>();
        EntityCarrierSpec? endpointSpec = null;
        foreach (var spec in specs)
        {
            if (string.Equals(spec.Place, "graph", StringComparison.Ordinal)) { endpointSpec = spec; break; }
        }

        if (endpointSpec is null) return EntityFace.NotApplicable("endpoint-carrier-undeclared");
        var result = await ProbeCarrierAsync(domain, endpointSpec, id, ct).ConfigureAwait(false);
        return ToFace(result, "endpoint-carrier-undeclared");
    }

    private async Task<CarrierResult> ProbeCarrierAsync(
        EntityDomain domain, EntityCarrierSpec spec, string id, CancellationToken ct)
    {
        if (!_carriers.TryGetProbe(spec.ProbeId, out var probe))
        {
            return new CarrierResult(spec.CarrierId, spec.Place, spec.Requirement,
                CarrierState.Unknown, "probe-adapter-unregistered:" + spec.ProbeId);
        }

        try
        {
            var result = await probe.ProbeAsync(domain, spec, id, ct).ConfigureAwait(false);
            return new CarrierResult(spec.CarrierId, spec.Place, spec.Requirement,
                result.State, result.ReasonCode);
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

    private async Task<CarrierRepairResult> RepairCarrierAsync(
        EntityDomain domain, EntityCarrierSpec spec, string id, CancellationToken ct)
    {
        // 声明面显式不修：不得回落到第二个写路径伪造载体（行由生产者保证）。
        if (CarrierRepairIds.IsUnsupported(spec.RepairId))
            return new CarrierRepairResult(false, "repair-declared-unsupported:" + spec.CarrierId);

        if (!_carriers.TryGetRepair(spec.RepairId, out var repair))
            return new CarrierRepairResult(false, "repair-adapter-unregistered:" + spec.RepairId);

        try
        {
            return await repair.RepairAsync(domain, spec, id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CarrierRepairResult(false, "repair-" + ex.GetType().Name);
        }
    }

    private static bool IsRowCarrier(CarrierResult r)
        => string.Equals(r.CarrierId, "row", StringComparison.Ordinal);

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

}
