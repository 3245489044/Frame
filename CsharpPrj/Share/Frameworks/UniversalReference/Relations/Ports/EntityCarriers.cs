using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace UniversalWorkflowFramework.Relations;

/// <summary>载体必要性（与 <c>[Carrier] required=</c> 同词面）。</summary>
public enum CarrierRequirement
{
    /// <summary>实体可用的必要条件（缺失 ⇒ 调用方不可继续）。</summary>
    Required = 0,

    /// <summary>可由其它载体推导（缺失不阻断物化，但必须可对账）。</summary>
    Derived = 1,

    /// <summary>显式声明本实体不要求（探测结果为 NotApplicable，不是 Missing）。</summary>
    Optional = 2,
}

/// <summary>单载体状态（结构事实）：读不到与不存在互斥。</summary>
public enum CarrierState
{
    /// <summary>已证实存在。</summary>
    Present = 0,

    /// <summary>已证实不存在（可据以拒绝）。</summary>
    Missing = 1,

    /// <summary>判据不可用（端口未装配/读面抛错/无适配器）：只可见化，禁据此拒绝。</summary>
    Unknown = 2,

    /// <summary>本实体未声明该载体：不是失败，也不是「存在」。</summary>
    NotApplicable = 3,
}

/// <summary>
/// 单载体结论（唯一探针返回元素）：<see cref="CarrierState"/> 三态 + 结构原因码。
/// <para>禁以 <c>bool</c> 表达存在性：bool 会把 <see cref="CarrierState.Unknown"/> 压平成 Missing。</para>
/// </summary>
/// <param name="CarrierId">载体 id（与声明面 <c>[Carrier]</c> 名一致）。</param>
/// <param name="Place">载体落点（存储域/图/池）。</param>
/// <param name="Requirement">必要性。</param>
/// <param name="State">状态。</param>
/// <param name="ReasonCode">结构原因码（非 Present 时给出）。</param>
public readonly record struct CarrierResult(
    string CarrierId,
    string Place,
    CarrierRequirement Requirement,
    CarrierState State,
    string? ReasonCode = null)
{
    /// <summary>必要条件且已证实存在（实体可用的合取项）。</summary>
    public bool Satisfied => Requirement != CarrierRequirement.Required || State == CarrierState.Present;

    /// <summary>规范实体面状态（唯一映射点经 <see cref="EntityFaceStateMapping"/>；消费方读此，不重写映射）。</summary>
    public EntityFaceState FaceState => State.ToEntityFaceState();
}

/// <summary>物化结果（唯一回执形态）。</summary>
public enum MaterializeOutcome
{
    /// <summary>全部 required 载体 Present。</summary>
    Materialized = 0,

    /// <summary>初始有 Missing，Repair 后全部 Present（回执保留「曾经缺失」）。</summary>
    Repaired = 1,

    /// <summary>仍有 required 载体 Missing/Unknown（不吞；调用方必须处理）。</summary>
    PartiallyMissing = 2,

    /// <summary>实体未注册 / 探针不可用（禁折叠为 Missing 或 Present）。</summary>
    Undecidable = 3,
}

/// <summary>
/// 物化回执：载体结论集 + 结果 + 可选缺失清单。
/// <para><see cref="MissingCarriers"/> 是日志/证据的唯一来源（禁调用方各自拼接缺失原因）。</para>
/// </summary>
/// <param name="Key">实体键。</param>
/// <param name="Outcome">结果。</param>
/// <param name="Carriers">逐载体结论（声明序）。</param>
/// <param name="HadMissing">初始存在 Missing（Repaired 的判据）。</param>
public sealed record MaterializeReceipt(
    string Key,
    MaterializeOutcome Outcome,
    IReadOnlyList<CarrierResult> Carriers,
    bool HadMissing)
{
    /// <summary>required 载体是否全 Present（实体可用的唯一判据）。</summary>
    public bool AllRequiredPresent => Outcome is MaterializeOutcome.Materialized or MaterializeOutcome.Repaired;

    /// <summary>未满足的 required 载体 id（按声明序）。</summary>
    public IReadOnlyList<string> MissingCarriers => Carriers
        .Where(c => c.Requirement == CarrierRequirement.Required && c.State != CarrierState.Present)
        .Select(c => c.CarrierId)
        .ToList();

    /// <summary>
    /// 完成判据的**唯一抛出口**：required 不齐 ⇒ 抛（调用方不得各自拼接失败条件）。
    /// <para>回执是物化结果的唯一裁决者；入队路径只调用本方法，不再自行比较载体状态。</para>
    /// </summary>
    public MaterializeReceipt RequireComplete()
    {
        if (AllRequiredPresent) return this;
        throw new InvalidOperationException(
            $"materialize-incomplete：key={Key} outcome={Outcome} "
            + $"missingCarriers=[{string.Join(",", MissingCarriers)}]");
    }
}

/// <summary>
/// 实体物化端口（唯一写入口）：一次调用完成「逐载体 Probe → 缺失 Repair → 再 Probe → 回执」。
/// <para>实现方为 Frame 实体生命周期内核；调用方不得直写载体（禁第二物化点）。</para>
/// </summary>
public interface IEntityMaterializer
{
    /// <summary>物化实体（返回回执；未注册 ⇒ Undecidable）。</summary>
    /// <param name="entityType">实体类型（与 <c>[FactEntity]</c> 同词表）。</param>
    /// <param name="id">实体键。</param>
    /// <param name="ct">取消令牌。</param>
    Task<MaterializeReceipt> MaterializeAsync(string entityType, string id, CancellationToken ct = default);
}
