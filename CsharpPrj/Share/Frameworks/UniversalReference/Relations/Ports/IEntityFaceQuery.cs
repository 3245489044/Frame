using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace UniversalWorkflowFramework.Relations;

/// <summary>
/// 实体只读取证端口（present）：逐载体探测，<b>不修复、不写</b>。
/// <para>判据载体 = 载体探针结果（结构事实）；禁以 <c>bool</c> 表达「可用」，
/// <see cref="CarrierState.Unknown"/> 不得被压平成 <see cref="CarrierState.Missing"/>。</para>
/// <para>职责边界：本端口只回答「现在哪些 required 载体不满足」；补写由
/// <see cref="IEntityMaterializer"/> 承担（探了不补与探了就补是两种语义，禁合并）。</para>
/// <para>C2：本契约位于中立程序集，Frame（核心 / 领域实现）与 Projects（消费方）经烘焙产物共同可见，禁反向依赖。</para>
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
/// 取证结论 → 实体面规范态（C2 唯一映射点）：Satisfied→Exists / Unsatisfied→Missing / Undecidable→Unobservable。
/// <para>消费方读规范态 <see cref="EntityFaceState"/>，禁各自重写 Satisfied/Unsatisfied 到 bool/⊥ 的映射。</para>
/// </summary>
public static class EntityFaceQueryOutcomeMapping
{
    /// <summary>取证三态映射到实体面规范态。</summary>
    /// <param name="outcome">取证结论。</param>
    public static EntityFaceState ToEntityFaceState(this EntityFaceQueryOutcome outcome) => outcome switch
    {
        EntityFaceQueryOutcome.Satisfied => EntityFaceState.Exists,
        EntityFaceQueryOutcome.Unsatisfied => EntityFaceState.Missing,
        EntityFaceQueryOutcome.Undecidable => EntityFaceState.Unobservable,
        _ => EntityFaceState.Unobservable,
    };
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
/// <param name="Revision">行载体版本（可读时给出；不可读 ⇒ 0）。</param>
/// <param name="RevisionSupported">版本轴是否可用（内容事实；禁由 <c>Revision&gt;0</c> 反推）。</param>
public sealed record EntityFaceSnapshot(
    string EntityType,
    string Id,
    EntityFaceQueryOutcome Outcome,
    IReadOnlyList<CarrierResult> Carriers,
    string? ReasonCode = null,
    long Revision = 0,
    bool RevisionSupported = false)
{
    /// <summary>required 载体是否全部 Present（实体可用的唯一只读判据）。</summary>
    public bool AllRequiredPresent => Outcome == EntityFaceQueryOutcome.Satisfied;

    /// <summary>规范实体面状态（C2 单一词表出口；消费方读此，禁按 Outcome 各自映射）。</summary>
    public EntityFaceState State => Outcome.ToEntityFaceState();

    /// <summary>未满足的 required 载体 id（按声明序；含 Missing 与 Unknown，原因看载体自身）。</summary>
    public IReadOnlyList<string> UnsatisfiedRequired => Carriers
        .Where(c => c.Requirement == CarrierRequirement.Required && c.State != CarrierState.Present)
        .Select(c => c.CarrierId)
        .ToList();
}
