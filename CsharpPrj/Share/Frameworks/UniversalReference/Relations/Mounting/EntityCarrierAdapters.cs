using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace UniversalWorkflowFramework.Relations.Mounting;

/// <summary>单载体探测结论（结构事实；<see cref="CarrierState.Unknown"/> 与 Missing 互斥）。</summary>
/// <param name="State">载体状态。</param>
/// <param name="ReasonCode">结构原因码（非 Present 时给出；禁空转原因）。</param>
public readonly record struct CarrierProbeResult(CarrierState State, string? ReasonCode = null);

/// <summary>单载体修复结论（未修复必须带原因码，禁静默返回 false）。</summary>
/// <param name="Repaired">是否已修复（修复后由调用方复探）。</param>
/// <param name="ReasonCode">未修复原因（如 <c>repair-declared-unsupported:node.row</c>）。</param>
public readonly record struct CarrierRepairResult(bool Repaired, string? ReasonCode = null);

/// <summary>
/// 载体探针适配器（声明面 <c>probe=</c> 的执行体）：按载体符号分派，禁按实体类型 if/else。
/// <para>输入域 = 实体域描述（键文法/存储域）+ 载体声明（落点/键模板）+ 实体键；实现方只读存储。</para>
/// </summary>
public interface ICarrierProbe
{
    /// <summary>探测单载体。读面不可用 ⇒ <see cref="CarrierState.Unknown"/>（禁折叠为 Missing）。</summary>
    Task<CarrierProbeResult> ProbeAsync(
        EntityDomain domain, EntityCarrierSpec spec, string id, CancellationToken ct = default);
}

/// <summary>
/// 载体修复适配器（声明面 <c>repair=</c> 的执行体）：不做决策，只执行一次修复原语。
/// <para>无法实现时必须显式返回 <c>Repaired=false + reason</c>（<c>AX.NoSilentOutlet</c> 的 D 出口），
/// 禁伪造成功、禁静默跳过。</para>
/// </summary>
public interface ICarrierRepair
{
    /// <summary>
    /// 修复能力（缺省 <see cref="CarrierRepairCapability.Supported"/>：既有实现无需改动）。
    /// <para>注册了适配器但声明能力为 <see cref="CarrierRepairCapability.Unsupported"/> ⇒ 供给面按「不可补」计，
    /// 禁把它当成覆盖（注册 ≠ 能力）。</para>
    /// </summary>
    CarrierRepairCapability Capability => CarrierRepairCapability.Supported;

    /// <summary>修复单载体。</summary>
    Task<CarrierRepairResult> RepairAsync(
        EntityDomain domain, EntityCarrierSpec spec, string id, CancellationToken ct = default);
}

/// <summary>
/// 载体适配器注册表（唯一注册点）：<c>probe=</c> / <c>repair=</c> 符号 → 执行体。
/// <para>装配期 <see cref="EnsureCoverage"/> 做「声明集合 ⊆ 已注册适配器」校验，缺一即 fail-fast
/// （缺失适配器会让物化把 Unknown 当成通过，等于永久 shadow）。</para>
/// <para>覆盖判定按<b>能力</b>而非注册：注册为 <see cref="CarrierRepairCapability.Unsupported"/> 的原语
/// 计入缺失（<c>repair:&lt;id&gt;(unsupported)</c>），禁以挡板适配器冒充可修复。</para>
/// </summary>
public sealed class EntityCarrierAdapterRegistry
{
    private readonly Dictionary<string, ICarrierProbe> _probes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ICarrierRepair> _repairs = new(StringComparer.Ordinal);

    /// <summary>注册探针（重复注册 ⇒ 抛：禁静默覆盖，单一实现原则）。</summary>
    public void RegisterProbe(string probeId, ICarrierProbe probe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(probeId);
        ArgumentNullException.ThrowIfNull(probe);
        if (!_probes.TryAdd(probeId, probe))
            throw new InvalidOperationException($"载体探针重复注册：{probeId}（单一实现原则）");
    }

    /// <summary>注册修复（重复注册 ⇒ 抛）。</summary>
    public void RegisterRepair(string repairId, ICarrierRepair repair)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repairId);
        ArgumentNullException.ThrowIfNull(repair);
        if (!_repairs.TryAdd(repairId, repair))
            throw new InvalidOperationException($"载体修复重复注册：{repairId}（单一实现原则）");
    }

    /// <summary>取探针（未注册 ⇒ false）。</summary>
    public bool TryGetProbe(string probeId, out ICarrierProbe probe)
        => _probes.TryGetValue(probeId ?? string.Empty, out probe!);

    /// <summary>取修复（未注册 ⇒ false）。</summary>
    public bool TryGetRepair(string repairId, out ICarrierRepair repair)
        => _repairs.TryGetValue(repairId ?? string.Empty, out repair!);

    /// <summary>声明面缺失的适配器（<c>probe:</c> / <c>repair:</c> 前缀；空集 = 全覆盖）。</summary>
    public IReadOnlyList<string> MissingAdapters(IEnumerable<EntityCarrierSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        var missing = new List<string>();
        foreach (var spec in specs)
        {
            if (spec is null) continue;
            if (!string.IsNullOrWhiteSpace(spec.ProbeId) && !_probes.ContainsKey(spec.ProbeId))
                missing.Add("probe:" + spec.ProbeId);
            // repair=unsupported 是声明侧保留词（显式不修），不是「缺适配器」：供给面由闭包分析器计缺口。
            if (!string.IsNullOrWhiteSpace(spec.RepairId)
                && !CarrierRepairIds.IsUnsupported(spec.RepairId))
            {
                if (!_repairs.TryGetValue(spec.RepairId, out var repair))
                    missing.Add("repair:" + spec.RepairId);
                else if (repair.Capability != CarrierRepairCapability.Supported)
                    missing.Add("repair:" + spec.RepairId + "(unsupported)");
            }
        }

        return missing.Distinct(StringComparer.Ordinal).OrderBy(static s => s, StringComparer.Ordinal).ToList();
    }

    /// <summary>装配期集合校验：任一 <c>probe=</c>/<c>repair=</c> 无适配器 ⇒ 抛（禁带病启动）。</summary>
    public void EnsureCoverage(IEnumerable<EntityCarrierSpec> specs)
    {
        var missing = MissingAdapters(specs);
        if (missing.Count == 0) return;
        throw new InvalidOperationException(
            "载体适配器覆盖不全（可物化状态未知 ⇒ 禁启动）：" + string.Join(",", missing));
    }
}
