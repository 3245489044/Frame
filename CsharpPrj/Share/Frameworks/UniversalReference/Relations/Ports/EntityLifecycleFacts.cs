namespace UniversalWorkflowFramework.Relations;

/// <summary>
/// 实体单面状态（结构事实）：把「读不到」与「不存在」分开，并保留「未声明本面」的合法空缺。
/// <para>消解 <c>axioms:AX.NoSilentOutlet</c>：<see cref="Unobservable"/> 与 <see cref="Missing"/> 语义互斥，
/// 禁止用异常文本或空值把二者压平。</para>
/// </summary>
public enum EntityFaceState
{
    /// <summary>已证实存在。</summary>
    Exists = 0,

    /// <summary>已证实不存在（可据以拒绝）。</summary>
    Missing = 1,

    /// <summary>判据不可用（端口未装配 / 读面抛错 / 未注册）：只能可见化，禁据此拒绝。</summary>
    Unobservable = 2,

    /// <summary>本面未声明（如域无镜像、无清理配方）：不是失败，也不是「不存在」。</summary>
    NotApplicable = 3,
}

/// <summary>
/// 单面结论：状态 + 结构化原因码 +（可选）计数。
/// <para>原因码是受控词（<c>row-port-unattached</c> / <c>mirror-not-declared</c> …），禁自由叙述。</para>
/// </summary>
/// <param name="State">面状态。</param>
/// <param name="ReasonCode">结构原因码（非 <see cref="EntityFaceState.Exists"/> 时给出）。</param>
/// <param name="Count">该面影响行数（未知 ⇒ null，禁哨兵 -1）。</param>
public readonly record struct EntityFace(EntityFaceState State, string? ReasonCode = null, int? Count = null)
{
    /// <summary>已证实存在。</summary>
    public static EntityFace Exists(int? count = null) => new(EntityFaceState.Exists, null, count);

    /// <summary>已证实不存在。</summary>
    public static EntityFace Missing(string? reasonCode = null) => new(EntityFaceState.Missing, reasonCode);

    /// <summary>判据不可用（可见化，不拒绝）。</summary>
    public static EntityFace Unobservable(string reasonCode) => new(EntityFaceState.Unobservable, reasonCode);

    /// <summary>本面未声明。</summary>
    public static EntityFace NotApplicable(string reasonCode) => new(EntityFaceState.NotApplicable, reasonCode);
}

/// <summary>实体引用（类型 + 实例键）；生命周期两原语的唯一入参形态。</summary>
/// <param name="EntityType">实体类型（与实体域注册表同词表）。</param>
/// <param name="Id">实例键（未归一的原始键；归一由域键文法承担）。</param>
public sealed record EntityRef(string EntityType, string Id);

/// <summary>落地模式：<c>EnsureEndpoint</c> = 行 + 端点；<c>RowOnly</c> = 仅行面（端点面记 NotApplicable）。</summary>
public enum LandingMode
{
    EnsureEndpoint = 0,
    RowOnly = 1,
}

/// <summary>清理模式：<c>Cascade</c> = 按声明级联；<c>Direct</c> = 只删主载体。</summary>
public enum PurgeMode
{
    Cascade = 0,
    Direct = 1,
}

/// <summary>
/// 落地结论（行面 + 端点面同判据）：两段各自三态，任一段不可观测 ⇒ <see cref="Ok"/>=false。
/// <para>判据载体 = 行端口读 + 端点探针；不含执行者叙述（禁以「已落库」文案代替事实）。</para>
/// </summary>
/// <param name="Key">实体键。</param>
/// <param name="Row">行面结论。</param>
/// <param name="Endpoint">端点面结论。</param>
/// <param name="Ok">行面存在 ∧ 端点面 ∈ {存在, 未声明}。</param>
public sealed record EntityLandingFacts(string Key, EntityFace Row, EntityFace Endpoint, bool Ok);
