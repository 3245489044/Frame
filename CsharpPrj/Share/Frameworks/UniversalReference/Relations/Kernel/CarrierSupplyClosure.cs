using System;
using System.Collections.Generic;
using System.Linq;
using UniversalWorkflowFramework.Relations.Mounting;

namespace UniversalWorkflowFramework.Relations.Kernel;

/// <summary>
/// 供给缺口（结构事实：关系需求 vs 载体供给能力）。
/// <para>一条记录 = 一个 <c>[Relation]</c> 的一个被探针侧、一个 required 载体没有可执行供给。</para>
/// </summary>
/// <param name="RelationId">关系操作 id（声明面 <c>[Relation]</c> 名）。</param>
/// <param name="Edge">边类型。</param>
/// <param name="Side">被探针侧（<c>src</c> / <c>tgt</c>）。</param>
/// <param name="EntityType">该侧实体类型（声明面 <c>src=</c> / <c>tgt=</c>）。</param>
/// <param name="CarrierId">required 载体 id；<c>*</c> = 整实体级缺口。</param>
/// <param name="ReasonCode">受控原因码（见 <see cref="CarrierSupplyClosure"/> 常量）。</param>
public sealed record CarrierSupplyGap(
    string RelationId,
    string Edge,
    string Side,
    string EntityType,
    string CarrierId,
    string ReasonCode);

/// <summary>
/// 供给闭包分析（唯一实现）：<c>exists=</c> 判定的每一侧实体，其 required 载体必须存在
/// <b>可执行供给</b>（可修复原语）——否则该关系在运行期必然自拒。
/// <para>口径：注册 ≠ 能力。<c>repair=unsupported</c>、未注册、注册为
/// <see cref="CarrierRepairCapability.Unsupported"/> 三种都计缺口（禁把「挡板适配器」当覆盖）。</para>
/// <para>消费方：组合根装配期（观测/翻档判据）、门禁对账。纯函数，零 IO，零副作用。</para>
/// </summary>
public static class CarrierSupplyClosure
{
    /// <summary>实体类型未注册（装配漏项或声明缺项）。</summary>
    public const string ReasonEntityUnregistered = "entity-unregistered";

    /// <summary>实体已注册但未声明载体集（可用性判据不可用）。</summary>
    public const string ReasonCarriersUndeclared = "carriers-undeclared";

    /// <summary>required 载体未声明 repair（供给面为空）。</summary>
    public const string ReasonNoRepair = "carrier-no-repair";

    /// <summary>required 载体既无生产者、也未声明可执行修复（无法兑现）。</summary>
    public const string ReasonNoProducer = "carrier-no-producer";

    /// <summary>声明了 repair 符号但装配未注册该适配器。</summary>
    public const string ReasonRepairUnregistered = "carrier-repair-unregistered";

    /// <summary>适配器已注册但能力为 Unsupported（挡板）。</summary>
    public const string ReasonRepairUnsupported = "carrier-repair-unsupported";

    /// <summary>
    /// 计算供给缺口：只分析 <c>intent=ensure</c> 且被 <c>exists=</c> 探针覆盖的侧；
    /// <c>required</c> 载体才计入（derived / optional 不阻断写入）。
    /// </summary>
    public static IReadOnlyList<CarrierSupplyGap> Analyze(
        RelationPlan? plan, EntityDomainRegistry domains, EntityCarrierAdapterRegistry adapters)
    {
        var gaps = new List<CarrierSupplyGap>();
        if (plan?.Operations is null || domains is null || adapters is null) return gaps;

        foreach (var operation in plan.Operations)
        {
            if (!operation.IsEnsure()) continue;

            foreach (var side in new[] { "src", "tgt" })
            {
                if (!operation.Probes(side)) continue;

                var entityType = string.Equals(side, "src", StringComparison.Ordinal)
                    ? operation.Source
                    : operation.Target;
                if (string.IsNullOrWhiteSpace(entityType)) continue;

                var domain = domains.TryResolve(entityType);
                if (domain is null)
                {
                    gaps.Add(new CarrierSupplyGap(
                        operation.Id, operation.Edge, side, entityType, "*", ReasonEntityUnregistered));
                    continue;
                }

                var carriers = domain.Carriers;
                if (carriers is null || carriers.Count == 0)
                {
                    gaps.Add(new CarrierSupplyGap(
                        operation.Id, operation.Edge, side, entityType, "*", ReasonCarriersUndeclared));
                    continue;
                }

                foreach (var carrier in carriers)
                {
                    if (carrier.Requirement != CarrierRequirement.Required) continue;

                    var reason = SupplyReasonOf(carrier, adapters);
                    if (reason is null) continue;

                    gaps.Add(new CarrierSupplyGap(
                        operation.Id, operation.Edge, side, entityType, carrier.CarrierId, reason));
                }
            }
        }

        return gaps;
    }

    /// <summary>单载体供给判定（null = 有可执行供给）。</summary>
    /// <remarks>
    /// 供给 = 生产者 ∪ 可执行修复：登记了 <c>producer=</c> 即视为可兑现
    /// （行载体由写方保证，<c>repair=unsupported</c> 不再构成缺口）。
    /// </remarks>
    private static string? SupplyReasonOf(EntityCarrierSpec carrier, EntityCarrierAdapterRegistry adapters)
    {
        if (!string.IsNullOrWhiteSpace(carrier.ProducerId)) return null;

        var repairId = carrier.RepairId ?? string.Empty;
        if (repairId.Length == 0) return ReasonNoProducer;
        if (CarrierRepairIds.IsUnsupported(repairId)) return ReasonNoProducer;
        if (!adapters.TryGetRepair(repairId, out var repair)) return ReasonRepairUnregistered;

        return repair.Capability == CarrierRepairCapability.Supported ? null : ReasonRepairUnsupported;
    }

    /// <summary>
    /// 生产者覆盖缺口（V1）：required 载体未声明 <c>producer=</c> ⇒ <c>carrier-no-producer:&lt;carrier&gt;</c>。
    /// <para>装配期 fail-fast 的判据载体（零 IO 纯函数）；声明级同形判据见门禁 EntityCarrierParity E7。</para>
    /// </summary>
    public static IReadOnlyList<string> MissingProducers(IEnumerable<EntityCarrierSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        var missing = new List<string>();
        foreach (var spec in specs)
        {
            if (spec is null) continue;
            if (spec.Requirement != CarrierRequirement.Required) continue;
            if (string.IsNullOrWhiteSpace(spec.ProducerId))
                missing.Add(ReasonNoProducer + ":" + spec.CarrierId);
        }

        return missing.Distinct(StringComparer.Ordinal).OrderBy(static s => s, StringComparer.Ordinal).ToList();
    }
}