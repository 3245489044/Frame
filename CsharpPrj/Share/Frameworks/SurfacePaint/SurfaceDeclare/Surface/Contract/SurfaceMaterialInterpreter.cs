#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using SurfacePaint.Contracts;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>面事实（解释器输入；不含任何材质名判断）。</summary>
/// <param name="Slot">槽名。</param>
/// <param name="MaterialId">材质 id。</param>
/// <param name="DeclaredTier">声明档 id（null = 未声明）。</param>
/// <param name="ReachableTier">载体/合成可达档 id。</param>
/// <param name="BudgetTier">预算档 id。</param>
public readonly record struct SurfaceFaceFacts(
    string Slot,
    string MaterialId,
    string? DeclaredTier,
    string? ReachableTier,
    string? BudgetTier);

/// <summary>载体事实（解释器输入）。</summary>
/// <param name="Carrier">载体 id。</param>
/// <param name="Channel">通道 id（draw / property / css…）。</param>
public readonly record struct SurfaceCarrierFacts(string Carrier, string Channel = "draw");

/// <summary>预算事实（解释器输入；null = 未声明）。</summary>
/// <param name="MaxTier">预算可达的最高档 id。</param>
public readonly record struct SurfaceMaterialBudget(string? MaxTier);

/// <summary>档位结论三态（「未声明」「不适用」「不可达」必须可区分，禁压平成「不可用」）。</summary>
public enum SurfaceTierState
{
    /// <summary>已解析出生效档。</summary>
    Resolved,

    /// <summary>材质有档位，但调用方未声明档（不是不可用，也不是未达层）。</summary>
    Undeclared,

    /// <summary>材质本身没有档位概念（金属/平面等 tierless）：不适用，不据此判不可用。</summary>
    NotApplicable,

    /// <summary>有声明/可达限制但当前不可达。</summary>
    Unavailable,
}

/// <summary>一次解释的产物（所有载体只读本对象）。</summary>
/// <param name="Slot">槽名。</param>
/// <param name="MaterialId">材质 id。</param>
/// <param name="Tier">生效档。</param>
/// <param name="TierState">档位结论三态。</param>
/// <param name="Ops">生效算子（按声明序）。</param>
/// <param name="EmulatedOps">近似兑现的算子。</param>
/// <param name="UnavailableOps">缺算子且无可用回退的算子。</param>
/// <param name="Values">已解析的材质值（数值/token 值；禁「解析后不消费」）。</param>
/// <param name="Degradations">稳定原因码（去重、保序）。</param>
/// <param name="Reason">总原因码（无降级 = 空串）。</param>
public sealed record SurfaceMaterialPlan(
    string Slot,
    string MaterialId,
    SurfaceTierRef Tier,
    SurfaceTierState TierState,
    IReadOnlyList<string> Ops,
    IReadOnlyList<string> EmulatedOps,
    IReadOnlyList<string> UnavailableOps,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyList<string> Degradations,
    string Reason)
{
    /// <summary>是否可产出该面的像素（档位未知/不可达时一律不成立，禁冒充）。</summary>
    public bool IsSupported
        => UnavailableOps.Count == 0
           && TierState is SurfaceTierState.Resolved or SurfaceTierState.NotApplicable;
}

/// <summary>
/// 材质解释器（**唯一换算入口**）：只查表、只比 order、只做算子取舍。
/// <para>禁止出现 <c>if (material == "glass")</c> 一类分支；材质名只作为查表键。</para>
/// </summary>
public static class SurfaceMaterialInterpreter
{
    /// <summary>解释一面。</summary>
    /// <param name="table">材质表。</param>
    /// <param name="face">面事实。</param>
    /// <param name="carrier">载体事实。</param>
    /// <param name="budget">预算事实（可空）。</param>
    public static SurfaceMaterialPlan Resolve(
        SurfaceMaterialTable table,
        SurfaceFaceFacts face,
        SurfaceCarrierFacts carrier,
        SurfaceMaterialBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        var material = table.ById(face.MaterialId);
        if (material is null)
        {
            return new SurfaceMaterialPlan(
                face.Slot, face.MaterialId, SurfaceTierRef.None, SurfaceTierState.Unavailable,
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), NoValues,
                new[] { "material-unknown:" + face.MaterialId },
                "material-unknown");
        }

        var degradations = new List<string>();
        var tier = SurfaceTierRef.None;
        var tierState = ResolveTier(table, material, face, budget, degradations, ref tier);
        var blocked = RequiresBlockedOps(table, material, carrier, degradations);

        var ops = new List<string>();
        var emulated = new List<string>();
        var unavailable = new List<string>();

        foreach (var op in material.Ops)
        {
            if (blocked.Contains(op))
            {
                unavailable.Add(op);
                continue;
            }

            var cell = table.Capability(carrier.Carrier, carrier.Channel, op);
            if (cell.IsSupported)
            {
                ops.Add(op);
                if (cell.IsEmulated)
                {
                    emulated.Add(op);
                    degradations.Add("op-emulated:" + op + "=" + cell.Support);
                }

                continue;
            }

            if (material.OpFallback.TryGetValue(op, out var fallback)
                && !string.IsNullOrWhiteSpace(fallback)
                && !string.Equals(fallback, "none", StringComparison.OrdinalIgnoreCase))
            {
                // 回退算子必须再查一次能力：回退也不可用时不得冒充成功。
                var fallbackCell = table.Capability(carrier.Carrier, carrier.Channel, fallback);
                if (fallbackCell.IsSupported)
                {
                    ops.Add(fallback);
                    degradations.Add("op-fallback:" + op + "->" + fallback);
                    if (fallbackCell.IsEmulated)
                    {
                        emulated.Add(fallback);
                        degradations.Add("op-emulated:" + fallback + "=" + fallbackCell.Support);
                    }

                    continue;
                }

                unavailable.Add(op);
                degradations.Add("op-fallback-unavailable:" + op + "->" + fallback);
                continue;
            }

            unavailable.Add(op);
            degradations.Add("op-unavailable:" + op + ":" + cell.Support);
        }

        return new SurfaceMaterialPlan(
            face.Slot,
            material.Id,
            tier,
            tierState,
            ops,
            emulated,
            unavailable,
            material.ResolvedValues,
            degradations,
            degradations.Count == 0 ? string.Empty : string.Join(";", degradations));
    }

    private static readonly IReadOnlyDictionary<string, string> NoValues =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>档位结论（tierless / 未声明 / 不可达 三态可区分）。</summary>
    private static SurfaceTierState ResolveTier(
        SurfaceMaterialTable table,
        SurfaceMaterialDefinition material,
        SurfaceFaceFacts face,
        SurfaceMaterialBudget? budget,
        List<string> degradations,
        ref SurfaceTierRef tier)
    {
        // tierless：材质没有档位概念 ⇒ 不适用（不得判成「不可用」）。
        if (material.Tiers.Count == 0) return SurfaceTierState.NotApplicable;

        if (string.IsNullOrWhiteSpace(face.DeclaredTier))
        {
            degradations.Add("tier-undeclared");
            return SurfaceTierState.Undeclared;
        }

        var resolved = table.BestTier(material.Id, face.DeclaredTier, face.ReachableTier, budget?.MaxTier);
        if (!resolved.IsSupported)
        {
            // 前缀单源 = SurfaceReasonCode（禁手拼受控码文本）。
            degradations.Add(SurfaceReasonCode.Of(SurfaceReason.TierUnavailable) + ":" + face.DeclaredTier);
            return SurfaceTierState.Unavailable;
        }

        tier = resolved;
        return SurfaceTierState.Resolved;
    }

    /// <summary>
    /// 能力前置（<c>requires</c>）：<c>backdrop=true</c> 但载体不支持 ⇒ 该算子显式不可用；
    /// <c>alpha=preserve</c> 且载体**显式声明**不支持 ⇒ 落 <c>alpha-opaque</c> 降级（未声明不算）。
    /// </summary>
    private static HashSet<string> RequiresBlockedOps(
        SurfaceMaterialTable table,
        SurfaceMaterialDefinition material,
        SurfaceCarrierFacts carrier,
        List<string> degradations)
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in material.Requires)
        {
            if (pair.Value is not { Length: > 0 } value) continue;
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                || value == "0"
                || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(pair.Key, "backdrop", StringComparison.OrdinalIgnoreCase)
                && !table.Capability(carrier.Carrier, carrier.Channel, "backdrop").IsSupported)
            {
                blocked.Add("backdrop");
                degradations.Add("requires-unmet:backdrop");
                continue;
            }

            if (string.Equals(pair.Key, "alpha", StringComparison.OrdinalIgnoreCase)
                && string.Equals(value, "preserve", StringComparison.OrdinalIgnoreCase)
                && table.IsCapabilityDeclared(carrier.Carrier, carrier.Channel, "alpha_preserve")
                && !table.Capability(carrier.Carrier, carrier.Channel, "alpha_preserve").IsSupported)
            {
                degradations.Add("alpha-opaque");
            }
        }

        return blocked;
    }
}
