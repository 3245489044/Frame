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

    /// <summary>草稿写了不进源码面的 facet 句柄（只读 Text / Selection / Derived）。</summary>
    public const string FacetNotInSource = "feature-facet-not-in-source";

    /// <summary>草稿写了不进源码面的块（块内无可写 Text facet）。</summary>
    public const string BlockNotInSource = "feature-block-not-in-source";

    /// <summary>只读 facet 被改写。</summary>
    public const string FacetReadonlyEdited = "feature-facet-readonly-edited";

    /// <summary>源面可见但无可写 facet 的块被删除（只读块可见但不可删）。</summary>
    public const string BlockReadonlyRemoveRejected = "feature-block-readonly-remove-rejected";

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

    /// <summary>整篇提交文本为空（禁以空文本清空文档）。</summary>
    public const string TextEmpty = "feature-text-empty";

    /// <summary>整篇提交文本超限（超限可见拒绝，禁静默截断）。</summary>
    public const string TextTooLarge = "feature-text-too-large";

    /// <summary>补丁头非法（首行既不是整篇头也不是补丁头）。</summary>
    public const string PatchHeaderMissing = "feature-patch-header-missing";

    /// <summary>补丁里输出了与基线相同的内容（未变更却输出 ⇒ 拒绝；「只输出更改的部分」）。</summary>
    public const string UnchangedEcho = "feature-unchanged-echo";

    /// <summary>补丁里出现只带块头、无 facet 的块（无变更却输出块 ⇒ 拒绝）。</summary>
    public const string PatchEmptyBlock = "feature-patch-empty-block";

    /// <summary>结构操作在声明未允许时出现（<c>#!merge</c> / <c>new:</c> / 缺块）。</summary>
    public const string StructureOpUnsupported = "feature-structure-op-unsupported";

    /// <summary>新增块占位 id（<c>new:</c>）在同一份草稿内重复。</summary>
    public const string NewBlockDuplicate = "feature-new-block-duplicate";

    /// <summary>合并指令出现在块头之后（位置非法；正文不得被吞）。</summary>
    public const string MergeDirectiveMisplaced = "feature-merge-directive-misplaced";

    /// <summary>合并指令形态非法（缺 <c>into=</c> 值或不可解析）。</summary>
    public const string MergeDirectiveInvalid = "feature-merge-directive-invalid";

    /// <summary>合并目标缺失或不可解析。</summary>
    public const string MergeTargetMissing = "feature-merge-target-missing";

    /// <summary>结构操作被前提谓词/写路由拒绝（零写或部分完成可见）。</summary>
    public const string StructureRejected = "feature-structure-rejected";

    /// <summary>合并源为本次新增块且尚未绑定真实键（能力缺失，禁空键硬合并）。</summary>
    public const string MergeSourceUnbound = "feature-merge-source-unbound";

    /// <summary>编辑面声明不可用（装配级失败；与「用户写错」区分）。</summary>
    public const string DeclarationUnavailable = "feature-declaration-unavailable";

    /// <summary>事务部分成功（已完成的保留，剩余的进 Pending）。</summary>
    public const string TransactionPartial = "feature-transaction-partial";

    /// <summary>功能目录条目缺必填项（状态 = incomplete）。</summary>
    public const string CatalogEntryIncomplete = "feature-catalog-entry-incomplete";

    /// <summary>功能目录重复登记。</summary>
    public const string CatalogEntryDuplicate = "feature-catalog-entry-duplicate";

    /// <summary>声明产物 schema 不符。</summary>
    public const string DeclarationSchemaMismatch = "feature-declaration-schema-mismatch";
}
