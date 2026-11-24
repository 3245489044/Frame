using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Modules.Node;

namespace Modules.Node.Projection;

/// <summary>
/// 快照覆写（通用）：一条人工覆写记录 = 修订号 + 字段补丁（JSON Pointer → 值）。
/// <para>
/// 语义固定：<b>基底是快照，覆写仍是快照</b>（不引入运行态）。读侧把覆写合并为新的
/// <see cref="NodeProjectionItem"/>(<see cref="ProjectionOrigin.Snapshot"/>) 后交给
/// <see cref="NodeReadProjection.ProjectAsync"/> 的统一 Overlay —— 框架内只有一套合并实现。
/// </para>
/// <para>零领域词：字段路径由调用方给出，框架只做 JSON 文档合并。</para>
/// </summary>
/// <param name="Schema">覆写记录 schema 标识（跨版本可判）。</param>
/// <param name="Rev">修订号（单调；调用方以 expectedRev 做并发控制）。</param>
/// <param name="AtUtc">提交时刻（UTC ISO-8601）。</param>
/// <param name="Actor">提交者（审计）。</param>
/// <param name="Manual">人工覆写标记（渲染须可见）。</param>
/// <param name="Fields">有序补丁（后写覆盖前写）。</param>
public sealed record SnapshotOverlayRecord(
    string Schema,
    long Rev,
    string AtUtc,
    string? Actor,
    bool Manual,
    IReadOnlyList<SnapshotOverlayField> Fields)
{
    /// <summary>当前 schema（唯一值；变更 = 新增 schema + 迁移）。</summary>
    public const string CurrentSchema = "snapshot-overlay-v1";
}

/// <summary>单条覆写补丁（路径 = JSON Pointer 语义子集：<c>/a/0/b</c>；值 = 原始 JSON 文本）。</summary>
public sealed record SnapshotOverlayField(string Path, string ValueJson);

/// <summary>
/// 快照覆写合并（纯函数）：把覆写字段并入基底 JSON。
/// <para>只支持对象键与数组索引路径；不存在则创建（与 "整节点一次提交" 语义一致）。</para>
/// </summary>
public static class SnapshotOverlayMerge
{
    private static readonly JsonSerializerOptionsHolder Options = new();

    /// <summary>合并基底 JSON 与覆写（失败 ⇒ false + 原因，禁异常穿透）。</summary>
    public static bool TryApply(string baseJson, SnapshotOverlayRecord overlay, out string result, out string reason)
        => TryApply(baseJson, overlay, SnapshotOverlayRecord.CurrentSchema, out result, out reason);

    /// <summary>
    /// 合并基底 JSON 与覆写（**唯一实现**）：先校验 schema（漂移 ⇒ 显式原因，禁静默合并），再逐字段落补丁。
    /// </summary>
    /// <param name="baseJson">基底 JSON 文本。</param>
    /// <param name="overlay">覆写记录。</param>
    /// <param name="expectedSchema">当前 schema（不匹配 ⇒ false）。</param>
    /// <param name="result">合并结果。</param>
    /// <param name="reason">失败原因（成功为空串）。</param>
    public static bool TryApply(
        string baseJson, SnapshotOverlayRecord overlay, string expectedSchema, out string result, out string reason)
    {
        result = baseJson;
        reason = string.Empty;
        if (overlay is null) { reason = "overlay-record-null"; return false; }
        if (!string.Equals(overlay.Schema, expectedSchema, System.StringComparison.Ordinal))
        {
            reason = "overlay-schema-mismatch:" + (overlay.Schema ?? "<null>");
            return false;
        }

        if (string.IsNullOrWhiteSpace(baseJson)) { reason = "overlay-base-empty"; return false; }
        if (overlay.Fields is null || overlay.Fields.Count == 0) { reason = "overlay-fields-empty"; return false; }

        if (!NodeJson.TryParse(baseJson, out var root, out var parseError) || root is null)
        {
            reason = "overlay-base-not-json:" + parseError;
            return false;
        }

        var document = root.DeepClone();
        foreach (var field in overlay.Fields)
        {
            if (!TryApplyField(document, field, out reason)) return false;
        }

        result = NodeJson.ToCompact(document);
        return true;
    }

    /// <summary>把覆写记录投影为读侧 overlay 项（与基底同 Key/Placement，Origin=Snapshot）。</summary>
    public static NodeProjectionItem ToProjectionItem(
        string key,
        string placementId,
        string mergedPayloadJson,
        IReadOnlyDictionary<string, string>? fields = null,
        string? sourceKey = null,
        string? domainKey = null,
        string? writeDomain = null)
        => new(
            key,
            placementId,
            fields ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ProjectionOrigin.Snapshot,
            PayloadJson: mergedPayloadJson,
            DomainKey: domainKey,
            SourceKey: sourceKey ?? key,
            WriteDomain: writeDomain);

    private static bool TryApplyField(JsonNode root, SnapshotOverlayField field, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(field.Path) || field.Path[0] != '/')
        {
            reason = "overlay-path-invalid:" + field.Path;
            return false;
        }

        if (!NodeJson.TryParse(field.ValueJson, out var value, out var valueError))
        {
            reason = "overlay-value-not-json:" + valueError;
            return false;
        }

        var segments = field.Path[1..].Split('/');
        var parent = Traverse(root, segments[..^1], out reason);
        if (parent is null) return false;

        var leaf = segments[^1];
        if (parent is JsonObject obj)
        {
            obj[leaf] = value?.DeepClone();
            return true;
        }

        if (parent is JsonArray array && int.TryParse(leaf, out var index) && index >= 0)
        {
            if (index < array.Count)
            {
                array[index] = value?.DeepClone();
                return true;
            }

            if (index == array.Count)
            {
                array.Add(value?.DeepClone());
                return true;
            }

            reason = "overlay-array-index-invalid:" + field.Path;
            return false;
        }

        reason = "overlay-path-not-container:" + field.Path;
        return false;
    }

    private static JsonNode? Traverse(JsonNode root, string[] segments, out string reason)
    {
        reason = string.Empty;
        var current = root;
        foreach (var segment in segments)
        {
            if (current is JsonObject obj)
            {
                if (obj[segment] is not { } child)
                {
                    child = new JsonObject();
                    obj[segment] = child;
                }

                current = child;
                continue;
            }

            if (current is JsonArray array && int.TryParse(segment, out var index) && index >= 0 && index < array.Count)
            {
                if (array[index] is not { } child)
                {
                    reason = "overlay-array-item-null";
                    return null;
                }

                current = child;
                continue;
            }

            reason = "overlay-path-not-container";
            return null;
        }

        return current;
    }

    /// <summary>序列化选项持有（避免每字段分配；值序列化仍需文本比较语义）。</summary>
    private sealed class JsonSerializerOptionsHolder
    {
        public JsonSerializerOptionsHolder() { }
    }
}
