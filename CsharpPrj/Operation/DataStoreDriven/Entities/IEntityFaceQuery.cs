using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalWorkflowFramework.Relations;

namespace Operation.DataStoreDriven.Entities;

/// <summary>
/// 实体只读取证端口（present）：逐载体探测，<b>不修复、不写</b>。
/// <para>判据载体 = 载体探针结果（结构事实）；禁以 <c>bool</c> 表达「可用」，
/// <see cref="CarrierState.Unknown"/> 不得被压平成 <see cref="CarrierState.Missing"/>。</para>
/// <para>职责边界：本端口只回答「现在哪些 required 载体不满足」；补写由
/// <see cref="IEntityMaterializer"/> 承担（探了不补与探了就补是两种语义，禁合并）。</para>
/// </summary>
public interface IEntityFaceQuery
{
    /// <summary>只读取证（无副作用）：返回逐载体状态与可判定结论。</summary>
    /// <param name="entity">实体引用。</param>
    /// <param name="ct">取消令牌。</param>
    Task<EntityFaceSnapshot> InspectAsync(EntityRef entity, CancellationToken ct = default);
}

/// <summary>
/// 只读取证结论（三态）：<see cref="Satisfied"/> = required 全 Present；
/// <see cref="Unsatisfied"/> = 至少一个 required 已证实 Missing；
/// <see cref="Undecidable"/> = 无 required 声明 / 不可观测（禁据此拒绝）。
/// </summary>
public enum EntityFaceQueryOutcome
{
    /// <summary>required 载体全部 Present。</summary>
    Satisfied = 0,

    /// <summary>至少一个 required 载体已证实 Missing（可据以拒绝）。</summary>
    Unsatisfied = 1,

    /// <summary>无 required 载体声明 / 探针不可用（只可见化，禁据此拒绝）。</summary>
    Undecidable = 2,
}

/// <summary>
/// 只读取证快照：实体 + 结论 + 逐载体结果（声明序）。
/// <para><see cref="UnsatisfiedRequired"/> 是「缺什么」的唯一来源，
/// 禁调用方各自按 <see cref="CarrierState"/> 重新组合。</para>
/// </summary>
/// <param name="EntityType">实体类型（与实体域注册表同词表）。</param>
/// <param name="Id">实体实例键。</param>
/// <param name="Outcome">三态结论。</param>
/// <param name="Carriers">逐载体结论（声明序）。</param>
/// <param name="ReasonCode">结论原因码（Undecidable 时给出；结构受控词）。</param>
public sealed record EntityFaceSnapshot(
    string EntityType,
    string Id,
    EntityFaceQueryOutcome Outcome,
    IReadOnlyList<CarrierResult> Carriers,
    string? ReasonCode = null)
{
    /// <summary>required 载体是否全部 Present（实体可用的唯一只读判据）。</summary>
    public bool AllRequiredPresent => Outcome == EntityFaceQueryOutcome.Satisfied;

    /// <summary>未满足的 required 载体 id（按声明序；含 Missing 与 Unknown，原因看载体自身）。</summary>
    public IReadOnlyList<string> UnsatisfiedRequired => Carriers
        .Where(c => c.Requirement == CarrierRequirement.Required && c.State != CarrierState.Present)
        .Select(c => c.CarrierId)
        .ToList();
}
