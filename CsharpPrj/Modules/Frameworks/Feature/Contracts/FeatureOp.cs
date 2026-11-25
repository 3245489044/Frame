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

/// <summary>新增节点（文本以 <c>@@ new:&lt;n&gt;</c> 表达；成功回执给真实键）。</summary>
/// <param name="Kind">块类型（声明受控词；内核不解释）。</param>
/// <param name="Label">块标签（观测/回执诊断字段；写路径不消费，禁作判据）。</param>
/// <param name="Facets">新块文本 facet（声明允许的 facet id 集）。</param>
/// <param name="Effect">写路由（来自声明；域分派只在 handler）。</param>
/// <param name="StatusRule">结构前提谓词（受控词；handler 求值）。</param>
public sealed record AddFeatureNodeOp(
    string BlockId, string Kind, string Label,
    IReadOnlyList<FeatureAddFacet> Facets, string Effect, string StatusRule)
    : FeatureOp(BlockId, string.Empty);

/// <summary>删除节点（基线块在草稿中整体消失）。</summary>
/// <param name="Kind">块类型（观测/回执诊断字段；写路径按 Key+Effect 定位）。</param>
/// <param name="Key">实体键（基线 Subject.Identity；缺失 ⇒ 空串，handler 须拒绝）。</param>
/// <param name="SourceStatus">基线状态（供 <paramref name="StatusRule"/> 求值）。</param>
public sealed record RemoveFeatureNodeOp(
    string BlockId, string Kind, string Key,
    string Effect, string StatusRule, string? SourceStatus)
    : FeatureOp(BlockId, string.Empty);

/// <summary>合并节点（源块正文按声明分隔符追加到目标块同名 facet，然后删除源）。</summary>
/// <param name="Kind">块类型（观测/回执诊断字段；写路径按 Key+TargetId 定位）。</param>
/// <param name="Key">源实体键（基线 Subject.Identity；写目标后用于删源，缺失 ⇒ 空串）。</param>
/// <param name="TargetId">目标块 id（<c>#!merge into=</c> 声明的值）。</param>
/// <param name="Separator">正文拼接分隔符（声明值）。</param>
public sealed record MergeFeatureNodeOp(
    string BlockId, string Kind, string Key, string TargetId, string Separator,
    IReadOnlyList<FeatureMergeFacet> Facets, string Effect, string StatusRule, string? SourceStatus)
    : FeatureOp(BlockId, string.Empty);

/// <summary>功能故障（受控码 + 定位）。</summary>
/// <param name="Line">行号（1 基；0 = 未知，禁伪造）。</param>
public sealed record FeatureFault(string Code, string Detail, string BlockId, string? FacetId, int Line = 0);

/// <summary>写计划：变更操作集（功能序 → facet 序）+ 基准摘要。</summary>
public sealed record FeaturePlan(IReadOnlyList<FeatureOp> Ops, string BaseDigest);
