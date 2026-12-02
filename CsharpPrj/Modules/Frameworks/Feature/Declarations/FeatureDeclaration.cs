using System;

namespace Feature;

/// <summary>声明面：功能条目（<c>[Table] EditSurfaceBlock</c> 的冻结投影）。</summary>
/// <param name="Structure">结构能力（逗号分隔：fixed/add/remove/merge）。</param>
/// <param name="StatusRule">结构前提谓词（受控词；空 = 无前提）。</param>
public sealed record FeatureBlockDeclaration(
    string Block,
    string Kind,
    string Label,
    string SubjectKind,
    int Order,
    string Structure = "",
    string StatusRule = "");

/// <summary>声明面：结构规则（<c>[Table] EditSurfaceStructureRule</c>：块类型 + 操作 → 前提 + 写路由）。</summary>
public sealed record FeatureStructureRuleDeclaration(
    string Block,
    string Op,
    string When,
    string Effect,
    int Order);

/// <summary>声明面：合并规则（<c>[Table] EditSurfaceMergeRule</c>：可搬运 facet 集 + 正文分隔符）。</summary>
public sealed record FeatureMergeRuleDeclaration(
    string Block,
    string Facets,
    string Separator,
    int Order);

/// <summary>声明面：候选条目（<c>[Table] EditSurfaceOption</c> 的冻结投影；选择 facet 的受控候选）。</summary>
public sealed record FeatureOptionDeclaration(
    string Block,
    string Facet,
    string Key,
    string Label,
    int Order);

/// <summary>声明面：facet 条目（<c>[Table] EditSurfaceFacet</c> 的冻结投影）。</summary>
/// <param name="Edge">关系边名（仅 selection；空 = 普通选择）。</param>
/// <param name="Direction">关系方向（inbound/outbound；仅诊断/门禁用）。</param>
/// <param name="TargetKinds">目标类型（逗号分隔；空 = 不限）。</param>
public sealed record FeatureFacetDeclaration(
    string Block,
    string Facet,
    string Kind,
    string Target,
    string SourceId,
    string Scope,
    string Slot,
    string Cardinality,
    string Reason,
    int Order,
    string Edge = "",
    string Direction = "",
    string TargetKinds = "")
{
    /// <summary>解析为 facet 形态（未知词 ⇒ false，调用方必须给显式拒绝）。</summary>
    public bool TryKind(out FeatureFacetKind kind)
    {
        switch (Kind)
        {
            case "text":
                kind = FeatureFacetKind.Text;
                return true;
            case "selection":
                kind = FeatureFacetKind.Selection;
                return true;
            case "derived":
                kind = FeatureFacetKind.Derived;
                return true;
            default:
                kind = FeatureFacetKind.Text;
                return false;
        }
    }

    /// <summary>解析选择基数（未知词 ⇒ false）。</summary>
    public bool TryCardinality(out SelectionCardinality cardinality)
    {
        switch (Cardinality)
        {
            case "single":
                cardinality = SelectionCardinality.Single;
                return true;
            case "multiple":
                cardinality = SelectionCardinality.Multiple;
                return true;
            default:
                cardinality = SelectionCardinality.Single;
                return false;
        }
    }

    /// <summary>是否可写文本 facet（声明面判据：kind=text ∧ target≠∅）。</summary>
    public bool IsWritableText => string.Equals(Kind, "text", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(Target);

    /// <summary>是否关系 facet（kind=selection ∧ edge≠∅）：关系写回仍走 selection 侧车。</summary>
    public bool IsRelationFacet => string.Equals(Kind, "selection", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(Edge);
}

/// <summary>
/// 声明面：关系来源（<c>[Table] EditSurfaceRelation</c>）：sourceId ↔ facet 的 1:1 元数据。
/// <para><see cref="Edge"/>/<see cref="Direction"/> 只作门禁/诊断；运行期按 <see cref="SourceId"/> 解析 provider。</para>
/// </summary>
public sealed record FeatureRelationDeclaration(
    string SourceId,
    string Edge,
    string Direction,
    string Cardinality,
    string CandidateScope,
    string ApplyEffect,
    int Order);
