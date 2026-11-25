using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>声明面：块条目（<c>[Table] EditSurfaceBlock</c> 的冻结投影）。</summary>
public sealed record EditSurfaceBlockDeclaration(
    string Block,
    string Kind,
    string Label,
    string SubjectKind,
    int Order);

/// <summary>声明面：候选条目（<c>[Table] EditSurfaceOption</c> 的冻结投影；选择 facet 的受控候选）。</summary>
public sealed record EditSurfaceOptionDeclaration(
    string Block,
    string Facet,
    string Key,
    string Label,
    int Order);

/// <summary>声明面：facet 条目（<c>[Table] EditSurfaceFacet</c> 的冻结投影）。</summary>
public sealed record EditSurfaceFacetDeclaration(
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
    /// <summary>解析为 facet 形态（未知词 ⇒ <see cref="EditFacetKind.Text"/> 之外的显式拒绝由调用方判）。</summary>
    public bool TryKind(out EditFacetKind kind)
    {
        switch (Kind)
        {
            case "text":
                kind = EditFacetKind.Text;
                return true;
            case "selection":
                kind = EditFacetKind.Selection;
                return true;
            case "derived":
                kind = EditFacetKind.Derived;
                return true;
            default:
                kind = EditFacetKind.Text;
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
}
