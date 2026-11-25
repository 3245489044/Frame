using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>校验请求：基准 + 解析结果 + 选择集 + 提交摘要 + 可选 provider 查询。</summary>
public sealed record EditSurfaceValidationRequest(
    EditSurfaceDocument Baseline,
    EditSurfaceParseResult Parsed,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Selections,
    string? BaseDigest,
    Func<TextSelectionQuery, TextSelectionSnapshot?>? Options = null);

/// <summary>
/// 编辑面校验器（<c>Validate</c> 唯一定义点）：facet 合格性 / 目标 / provider 可解析 / 摘要 / 选择键。
/// <para>判据载体 = 声明面与 provider 快照的结构事实，非执行者叙述。</para>
/// </summary>
public static class EditSurfaceValidator
{
    /// <summary>校验（返回全部 fault；空集 = 可提交）。</summary>
    public static IReadOnlyList<EditFault> Validate(EditSurfaceValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var faults = new List<EditFault>(request.Parsed.Faults);

        if (string.IsNullOrWhiteSpace(request.BaseDigest)
            || !string.Equals(request.BaseDigest, request.Baseline.Digest, StringComparison.Ordinal))
        {
            faults.Add(new EditFault(
                EditSurfaceCodes.BaseDigestStale,
                request.BaseDigest ?? string.Empty,
                string.Empty,
                null));
        }

        foreach (var block in request.Baseline.Blocks)
        {
            foreach (var facet in block.Facets)
            {
                if (!facet.IsWellFormed(out var reason))
                {
                    faults.Add(new EditFault(reason!.Split(':')[0], reason, block.BlockId, facet.FacetId));
                    continue;
                }

                switch (facet.FacetKind)
                {
                    case EditFacetKind.Text:
                        if (facet.Text!.Editable && facet.Text.Target is null)
                            faults.Add(new EditFault(EditSurfaceCodes.TextTargetMissing, facet.FacetId, block.BlockId, facet.FacetId));
                        break;

                    case EditFacetKind.Selection:
                        ValidateSelection(request, block, facet, faults);
                        break;
                }
            }
        }

        return faults;
    }

    private static void ValidateSelection(
        EditSurfaceValidationRequest request,
        EditBlockSpec block,
        EditFacetSpec facet,
        List<EditFault> faults)
    {
        var spec = facet.Selection!;
        if (request.Options is not null)
        {
            var snapshot = request.Options(new TextSelectionQuery(
                spec.SourceId, block.BlockId, facet.FacetId, spec.Scope, spec.Slot));
            if (snapshot is null)
            {
                faults.Add(new EditFault(EditSurfaceCodes.SelectionSourceMissing, spec.SourceId, block.BlockId, facet.FacetId));
                return;
            }

            var keys = EditSurfaceDiffer.SelectedOf(request.Selections, block.BlockId, facet.FacetId);
            foreach (var key in keys)
            {
                if (!ContainsOption(snapshot, key))
                {
                    faults.Add(new EditFault(EditSurfaceCodes.SelectionKeyInvalid, key, block.BlockId, facet.FacetId));
                }
            }
        }

        var count = EditSurfaceDiffer.SelectedOf(request.Selections, block.BlockId, facet.FacetId).Count;
        if (spec.Cardinality == SelectionCardinality.Single && count > 1)
            faults.Add(new EditFault(EditSurfaceCodes.SelectionCardinalityViolated, facet.FacetId, block.BlockId, facet.FacetId));
    }

    private static bool ContainsOption(TextSelectionSnapshot snapshot, string key)
    {
        foreach (var option in snapshot.Options)
        {
            if (string.Equals(option.Key, key, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
