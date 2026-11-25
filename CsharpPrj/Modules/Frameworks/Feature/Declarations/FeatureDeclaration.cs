using System;

namespace Feature;

/// <summary>声明面：功能条目（<c>[Table] EditSurfaceBlock</c> 的冻结投影）。</summary>
public sealed record FeatureBlockDeclaration(
    string Block,
    string Kind,
    string Label,
    string SubjectKind,
    int Order);

/// <summary>声明面：候选条目（<c>[Table] EditSurfaceOption</c> 的冻结投影；选择 facet 的受控候选）。</summary>
public sealed record FeatureOptionDeclaration(
    string Block,
    string Facet,
    string Key,
    string Label,
    int Order);

/// <summary>声明面：facet 条目（<c>[Table] EditSurfaceFacet</c> 的冻结投影）。</summary>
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
    int Order)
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
}
