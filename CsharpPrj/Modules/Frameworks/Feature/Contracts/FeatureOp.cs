using System.Collections.Generic;

namespace Feature;

/// <summary>一次功能写操作的基类：定位 = 功能 + facet。</summary>
public abstract record FeatureOp(string BlockId, string FacetId);

/// <summary>写文本 facet（整段覆写；<paramref name="BaseValue"/> 为基准内容，供并发复核）。</summary>
/// <param name="Target">写目标（域分派只在 handler；内核不解释域语义）。</param>
public sealed record SetFeatureTextOp(
    string BlockId, string FacetId, string Value, string? BaseValue, FeatureTarget? Target = null)
    : FeatureOp(BlockId, FacetId);

/// <summary>写选择 facet（整集覆写；<paramref name="BaseRevision"/> 为 provider 基准版本）。</summary>
/// <param name="SourceId">provider 注册键（handler 据此解析来源）。</param>
/// <param name="Scope">provider 作用域（领域容器/轮键）。</param>
/// <param name="Slot">provider 槽（选择维度）。</param>
public sealed record SetFeatureSelectionOp(
    string BlockId,
    string FacetId,
    IReadOnlyList<string> SelectedKeys,
    string? BaseRevision,
    string SourceId = "",
    string Scope = "",
    string Slot = "")
    : FeatureOp(BlockId, FacetId);

/// <summary>功能故障（受控码 + 定位）。</summary>
public sealed record FeatureFault(string Code, string Detail, string BlockId, string? FacetId);

/// <summary>写计划：变更操作集（功能序 → facet 序）+ 基准摘要。</summary>
public sealed record FeaturePlan(IReadOnlyList<FeatureOp> Ops, string BaseDigest);
