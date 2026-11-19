namespace Modules.Node.Spec;

/// <summary>
/// 声明校验诊断码**单一词表**（生产点与处置策略共同引用；禁各处再写字面量）。
/// <para>
/// 为什么需要它：处置分类（阻断/告警）必须以「同一批码」为输入。码字面量若在
/// <see cref="NodeSpecValidator"/> 与策略表各写一份，任何改名都会让分类静默失效
/// （旧码落「未分类」分支），属于同一事实的双实现。
/// </para>
/// </summary>
public static class NodeSpecDiagnosticCodes
{
    // ── 聚拢声明 ──
    /// <summary>聚拢声明缺判别字段。</summary>
    public const string GatherKindFieldMissing = "spec.gather-kind-field-missing";

    /// <summary>二级分组轴与判别字段同名（同轴两用）。</summary>
    public const string GatherGroupByShadow = "spec.gather-groupby-shadow";

    /// <summary>塑形既无标题键也无摘要（行无可见字段）。</summary>
    public const string GatherShapeNoVisibleField = "spec.gather-shape-no-visible-field";

    /// <summary>聚拢声明字段在读面字段集中不存在（伪声明式）。</summary>
    public const string GatherFieldUnreachable = "spec.gather-field-unreachable";

    // ── 身份 ──
    /// <summary>身份模板的上下文段未在 context 声明。</summary>
    public const string IdentityContextUndeclared = "spec.identity-context-undeclared";

    /// <summary>身份坐标重复绑定。</summary>
    public const string CoordinateDuplicate = "spec.coordinate-duplicate";

    /// <summary>身份坐标未与 context 项对齐。</summary>
    public const string CoordinateUndeclaredContext = "spec.coordinate-undeclared-context";

    /// <summary>已声明 coordinates 的域未覆盖全部身份占位符。</summary>
    public const string CoordinateMissing = "spec.coordinate-missing";

    /// <summary>身份模板不含序数占位（顺序交由边/外部序号表达）。</summary>
    public const string IdentitySequenceMissing = "spec.identity-sequence-missing";

    // ── 位置 ──
    /// <summary>同域键模板不可区分。</summary>
    public const string TemplateIndistinguishable = "spec.template-indistinguishable";

    /// <summary>同域 writer 被多个位置共用（单写者多落点）。</summary>
    public const string WriterShared = "spec.writer-shared";

    /// <summary>位置键模板使用未声明字段。</summary>
    public const string PlacementTemplateUnknownField = "spec.placement-template-unknown-field";

    /// <summary>位置 local 坐标与身份占位符重名。</summary>
    public const string PlacementLocalCoordinateShadow = "spec.placement-local-coordinate-shadow";

    /// <summary>位置声明了未使用的 local 坐标（死声明）。</summary>
    public const string PlacementLocalCoordinateUnused = "spec.placement-local-coordinate-unused";

    /// <summary>聚合流位置的身份模板含逐事件坐标（Stream 语义失效）。</summary>
    public const string StreamIdentityMultiRow = "spec.stream-identity-multi-row";

    /// <summary>位置键模板不含序数占位（L-4）。</summary>
    public const string PlacementTemplateNoOrdinal = "spec.placement-template-no-ordinal";

    /// <summary>位置声明的载体未注册（该位置记 Unbound）。</summary>
    public const string CarrierUnbound = "spec.carrier-unbound";

    // ── 链 ──
    /// <summary>链为空。</summary>
    public const string ChainEmpty = "spec.chain-empty";

    /// <summary>链内节点键重复。</summary>
    public const string ChainDuplicateKey = "spec.chain-duplicate-key";

    /// <summary>链内悬空引用。</summary>
    public const string ChainDangling = "spec.chain-dangling";

    /// <summary>链缺少入口节点。</summary>
    public const string ChainEntryMissing = "spec.chain-entry-missing";

    /// <summary>链缺少出口节点。</summary>
    public const string ChainExitMissing = "spec.chain-exit-missing";

    /// <summary>链存在环。</summary>
    public const string ChainCycle = "spec.chain-cycle";
}
