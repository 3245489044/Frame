using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>校验请求：基准 + 解析结果 + 选择集 + 提交摘要 + 可选 provider 查询。</summary>
/// <param name="RemovedBlockIds">本次声明删除的基线块（跳过其 facet 校验：已删块不该再挡住删除）。</param>
public sealed record FeatureValidationRequest(
    FeatureDocument Baseline,
    FeatureParseResult Parsed,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Selections,
    string? BaseDigest,
    Func<SelectionQuery, SelectionSnapshot?>? Options = null,
    IReadOnlySet<string>? RemovedBlockIds = null);

/// <summary>
/// 功能校验器（<c>Validate</c> 唯一定义点）：facet 合格性 / 目标 / provider 可解析 / 摘要 / 选择键。
/// <para>判据载体 = 声明面与 provider 快照的结构事实，非执行者叙述。</para>
/// </summary>
public static class FeatureValidator
{
    /// <summary>校验（返回全部 fault；空集 = 可提交）。</summary>
    public static IReadOnlyList<FeatureFault> Validate(FeatureValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var faults = new List<FeatureFault>(request.Parsed.Faults);

        if (string.IsNullOrWhiteSpace(request.BaseDigest)
            || !string.Equals(request.BaseDigest, request.Baseline.Digest, StringComparison.Ordinal))
        {
            faults.Add(new FeatureFault(
                FeatureCodes.BaseDigestStale,
                request.BaseDigest ?? string.Empty,
                string.Empty,
                null));
        }

        foreach (var block in request.Baseline.Blocks)
        {
            // 声明删除的块不再参与校验（删块不因该块的 provider 不可用而被无关原因拒绝）。
            if (request.RemovedBlockIds is not null && request.RemovedBlockIds.Contains(block.BlockId)) continue;

            foreach (var facet in block.Facets)
            {
                if (!facet.IsWellFormed(out var reason))
                {
                    faults.Add(new FeatureFault(reason!.Split(':')[0], reason, block.BlockId, facet.FacetId));
                    continue;
                }

                switch (facet.FacetKind)
                {
                    case FeatureFacetKind.Text:
                        if (facet.Text!.Editable && facet.Text.Target is null)
                            faults.Add(new FeatureFault(FeatureCodes.TextTargetMissing, facet.FacetId, block.BlockId, facet.FacetId));
                        break;

                    case FeatureFacetKind.Selection:
                        ValidateSelection(request, block, facet, faults);
                        break;
                }
            }
        }

        return faults;
    }

    private static void ValidateSelection(
        FeatureValidationRequest request,
        FeatureSpec block,
        FeatureFacet facet,
        List<FeatureFault> faults)
    {
        var spec = facet.Selection!;
        if (request.Options is not null)
        {
            var snapshot = request.Options(new SelectionQuery(
                spec.SourceId, block.BlockId, facet.FacetId, spec.Scope, spec.Slot));
            if (snapshot is null)
            {
                faults.Add(new FeatureFault(FeatureCodes.SelectionSourceMissing, spec.SourceId, block.BlockId, facet.FacetId));
                return;
            }

            var keys = FeatureDiffer.SelectedOf(request.Selections, block.BlockId, facet.FacetId);
            foreach (var key in keys)
            {
                if (!ContainsOption(snapshot, key))
                {
                    faults.Add(new FeatureFault(FeatureCodes.SelectionKeyInvalid, key, block.BlockId, facet.FacetId));
                }
            }
        }

        var count = FeatureDiffer.SelectedOf(request.Selections, block.BlockId, facet.FacetId).Count;
        if (spec.Cardinality == SelectionCardinality.Single && count > 1)
            faults.Add(new FeatureFault(FeatureCodes.SelectionCardinalityViolated, facet.FacetId, block.BlockId, facet.FacetId));
    }

    private static bool ContainsOption(SelectionSnapshot snapshot, string key)
    {
        foreach (var option in snapshot.Options)
        {
            if (string.Equals(option.Key, key, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
