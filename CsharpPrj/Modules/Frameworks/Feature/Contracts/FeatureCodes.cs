namespace Feature;

/// <summary>
/// 功能原因码（封闭词表，单源）：解析/校验/事务的失败原因只取本表常量。
/// <para>纪律：禁在解析器/校验器/写者里各写一套字面量；新增原因 = 在此增一行。</para>
/// </summary>
public static class FeatureCodes
{
    /// <summary>无故障。</summary>
    public const string Ok = "feature-ok";

    /// <summary>文档头缺失或被改写。</summary>
    public const string DocumentHeaderMissing = "feature-document-header-missing";

    /// <summary>基准中的功能在草稿中缺失。</summary>
    public const string BlockMissing = "feature-block-missing";

    /// <summary>草稿中出现基准未声明的功能。</summary>
    public const string BlockUnknown = "feature-block-unknown";

    /// <summary>功能序被改变。</summary>
    public const string BlockReordered = "feature-block-reordered";

    /// <summary>功能头（kind/label）被改写。</summary>
    public const string BlockHeaderMutated = "feature-block-header-mutated";

    /// <summary>草稿中出现基准未声明的 facet。</summary>
    public const string FacetUnknown = "feature-facet-unknown";

    /// <summary>facet 句柄缺失（可写文本 facet 在草稿中消失）。</summary>
    public const string FacetHandleMissing = "feature-facet-handle-missing";

    /// <summary>只读 facet 被改写。</summary>
    public const string FacetReadonlyEdited = "feature-facet-readonly-edited";

    /// <summary>facet 形态非法（Text/Selection 二义，或 Derived 无原因）。</summary>
    public const string FacetAmbiguous = "feature-facet-ambiguous";

    /// <summary>可写文本 facet 无写目标。</summary>
    public const string TextTargetMissing = "feature-text-target-missing";

    /// <summary>选择来源未注册。</summary>
    public const string SelectionSourceMissing = "feature-selection-source-missing";

    /// <summary>选择键不在 provider 选项中。</summary>
    public const string SelectionKeyInvalid = "feature-selection-key-invalid";

    /// <summary>选择基数被突破（Single 收到多个键）。</summary>
    public const string SelectionCardinalityViolated = "feature-selection-cardinality-violated";

    /// <summary>provider 版本与提交基础不符。</summary>
    public const string SelectionRevisionStale = "feature-selection-revision-stale";

    /// <summary>提交基础摘要过期（保留草稿，拒绝写入）。</summary>
    public const string BaseDigestStale = "feature-base-digest-stale";

    /// <summary>事务部分成功（已完成的保留，剩余的进 Pending）。</summary>
    public const string TransactionPartial = "feature-transaction-partial";

    /// <summary>功能目录条目缺必填项（状态 = incomplete）。</summary>
    public const string CatalogEntryIncomplete = "feature-catalog-entry-incomplete";

    /// <summary>功能目录重复登记。</summary>
    public const string CatalogEntryDuplicate = "feature-catalog-entry-duplicate";

    /// <summary>声明产物 schema 不符。</summary>
    public const string DeclarationSchemaMismatch = "feature-declaration-schema-mismatch";
}
