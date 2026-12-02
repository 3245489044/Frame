namespace Modules.Canon;

/// <summary>
/// 规范构造原因码（封闭词表，单源）：声明装载/校验/索引/版本门的失败原因只取本表常量。
/// <para>纪律：禁在目录、索引、版本门里各写一套字面量；新增原因 = 在此增一行。</para>
/// </summary>
public static class CanonCodes
{
    /// <summary>无故障。</summary>
    public const string Ok = "canon-ok";

    /// <summary>声明集缺失或不可用（装配级失败）。</summary>
    public const string DeclarationUnavailable = "canon-declaration-unavailable";

    /// <summary>声明 schema 不受支持（未知版本，显式拒绝）。</summary>
    public const string SchemaUnknown = "canon-schema-unknown";

    /// <summary>声明为旧版本（可读迁移，不报错）。</summary>
    public const string SchemaLegacy = "canon-schema-legacy";

    /// <summary>层 Id 为空。</summary>
    public const string LevelEmpty = "canon-level-empty";

    /// <summary>层 Id 重复。</summary>
    public const string LevelDuplicate = "canon-level-duplicate";

    /// <summary>根层数不等于 1。</summary>
    public const string LevelRootCount = "canon-level-root-count";

    /// <summary>层父级未声明。</summary>
    public const string LevelParentUndeclared = "canon-level-parent-undeclared";

    /// <summary>层父链成环。</summary>
    public const string LevelParentCycle = "canon-level-parent-cycle";

    /// <summary>同一父层下呈现序重复。</summary>
    public const string LevelOrderDuplicate = "canon-level-order-duplicate";

    /// <summary>层呈现序非法（负数）。</summary>
    public const string LevelOrderInvalid = "canon-level-order-invalid";

    /// <summary>层声明的归属边未在关系词表声明。</summary>
    public const string LevelContainsEdgeUndeclared = "canon-level-contains-edge-undeclared";

    /// <summary>层声明的归属边不是包含类（Class=Containment）。</summary>
    public const string LevelContainsEdgeNotContainment = "canon-level-contains-edge-not-containment";

    /// <summary>根层不得声明归属边。</summary>
    public const string LevelRootEdge = "canon-level-root-edge";

    /// <summary>实体 kind 为空。</summary>
    public const string KindEmpty = "canon-kind-empty";

    /// <summary>实体 kind 重复。</summary>
    public const string KindDuplicate = "canon-kind-duplicate";

    /// <summary>实体 kind 指向未声明层。</summary>
    public const string KindLevelUndeclared = "canon-kind-level-undeclared";

    /// <summary>分类 facet 缺失（必填项为空或非法）。</summary>
    public const string KindFacetInvalid = "canon-kind-facet-invalid";

    /// <summary>同一层下分类序重复。</summary>
    public const string KindOrderDuplicate = "canon-kind-order-duplicate";

    /// <summary>关系边名为空。</summary>
    public const string RelationEmpty = "canon-relation-empty";

    /// <summary>关系边名重复。</summary>
    public const string RelationDuplicate = "canon-relation-duplicate";

    /// <summary>关系策略字段缺失（identity/tombstone/revive/cascade/display 任一为空）。</summary>
    public const string RelationPolicyInvalid = "canon-relation-policy-invalid";

    /// <summary>关系源端点 kind 未声明。</summary>
    public const string RelationSrcUndeclared = "canon-relation-src-undeclared";

    /// <summary>关系目标端点 kind 未声明。</summary>
    public const string RelationDstUndeclared = "canon-relation-dst-undeclared";

    /// <summary>单值关系必须唯一（Cardinality=Single ∧ Unique=false）。</summary>
    public const string RelationUniqueCardinality = "canon-relation-unique-cardinality";

    /// <summary>声明索引缺少某分类的声明位置。</summary>
    public const string DeclarationSiteMissing = "canon-declaration-site-missing";

    /// <summary>声明索引重复登记同一分类。</summary>
    public const string DeclarationSiteDuplicate = "canon-declaration-site-duplicate";

    /// <summary>声明索引登记了未在目录声明的分类。</summary>
    public const string DeclarationSiteUndeclared = "canon-declaration-site-undeclared";

    /// <summary>绑定端点不存在。</summary>
    public const string BindingEndpointMissing = "canon-binding-endpoint-missing";

    /// <summary>绑定的关系类型未声明。</summary>
    public const string BindingEdgeUndeclared = "canon-binding-edge-undeclared";

    /// <summary>绑定缺少位置（不可跳转）。</summary>
    public const string BindingLocationMissing = "canon-binding-location-missing";

    /// <summary>绑定三元组重复（同源/同边/同目标/同位置）。</summary>
    public const string BindingDuplicate = "canon-binding-duplicate";

    /// <summary>绑定索引落后于源水位（stale）。</summary>
    public const string BindingStale = "canon-binding-stale";

    /// <summary>绑定索引重建结果与删除前不一致。</summary>
    public const string BindingRebuildMismatch = "canon-binding-rebuild-mismatch";

    /// <summary>导航查询结果不可判定（空结果 ≠ 不存在）。</summary>
    public const string NavigationUndetermined = "canon-navigation-undetermined";
}
