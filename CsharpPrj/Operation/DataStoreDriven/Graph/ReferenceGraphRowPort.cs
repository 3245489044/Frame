using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using Plate.JsonMethod.Serialization;
using Share.HostAssembly.Concurrency;
using UniversalWorkflowFramework.Core.Models;
using UniversalWorkflowFramework.StorageFramework.Batch;

namespace Operation.DataStoreDriven.Graph;

/// <summary>图行类型（写面判据；由**实际主键/声明查得**判定，禁按集合名字面量猜域）。</summary>
public enum GraphRowKind
{
    /// <summary>行存在但类型不可识别（只读；删/改可见化拒绝）。</summary>
    Unknown = 0,

    /// <summary>端点（ur_endpoints；<c>_id = {type}:{id}</c>）：可读 / 改符号 / 删除（级联）。</summary>
    Endpoint = 1,

    /// <summary>引用边（ur_references；<c>_id = {src}::{tgt}::{refType}</c>）：可读 / 删除。</summary>
    Edge = 2,

    /// <summary>关系声明（ur_relations；<c>_id = NodeKey</c>）：可读 / 撤销（软删 + 清派生边）。</summary>
    Relation = 3,
}

/// <summary>
/// 图行**编辑策略**（领域部分）：哪些字段可编辑、哪类行可写。
/// <para>通用机制（键坐标切分 / 行类型判定 / 墓碑结果映射）在 <see cref="ReferenceGraphRowPort"/>；策略由上层注入，禁写死进帧库。</para>
/// </summary>
public interface IGraphRowEditPolicy
{
    /// <summary>该行类型可编辑字段名（读文档 <c>editable</c> 字段值）。</summary>
    IReadOnlyList<string> EditableFields(GraphRowKind kind);

    /// <summary>该行类型是否允许写入；不允许时给出可见化拒绝原因。</summary>
    bool CanUpsert(GraphRowKind kind, out string rejection);
}

/// <summary>
/// 图库（LiteDB 引用图）**行端口**：写身份 = <c>{集合}:{真主键}</c>（读侧 <c>SourceKey</c> 下发集合坐标）。
/// <list type="bullet">
/// <item>端点行：读 + 改符号（记录 JSON <c>{"symbol":"..."}</c>）+ 删除（删端点并级联清边/声明）。</item>
/// <item>边行：读 + 删除（按边文法 <c>{src}::{tgt}::{refType}</c> 反解 → 删边原语）。</item>
/// <item>声明行：读 + 撤销（<c>status=revoked</c> 软删，并清同源派生边）。</item>
/// </list>
/// <para>纪律：只经 <see cref="ReferenceGraphCoordinator"/>（唯一 LiteDB owner，禁二次开库）；
/// 每步以**真实存在性**判定，未命中 ⇒ <see cref="BatchItemStatus.NotFound"/>（禁静默假成功）。</para>
/// </summary>
public sealed class ReferenceGraphRowPort : IStoreRowPort
{
    private readonly ReferenceGraphCoordinator _coordinator;
    private readonly IGraphRowEditPolicy _policy;
    private readonly string _actor;

    /// <param name="coordinator">图库唯一 owner（禁由本类创建/释放）。</param>
    /// <param name="policy">领域编辑策略（可编辑字段 / 可写行类型）。</param>
    /// <param name="place">物理落点（缺省 <c>graph</c>）。</param>
    /// <param name="keyColumn">键列名（缺省 <c>id</c>）。</param>
    /// <param name="actor">删除原因前缀（与行类型合成 <c>{actor}-delete-endpoint|edge|declaration</c>）。</param>
    public ReferenceGraphRowPort(
        ReferenceGraphCoordinator coordinator,
        IGraphRowEditPolicy policy,
        string place = "graph",
        string keyColumn = "id",
        string actor = "ui")
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        if (string.IsNullOrWhiteSpace(place)) throw new ArgumentException("空落点", nameof(place));
        if (string.IsNullOrWhiteSpace(keyColumn)) throw new ArgumentException("空键列", nameof(keyColumn));
        Place = place;
        KeyColumn = keyColumn;
        _actor = string.IsNullOrWhiteSpace(actor) ? "ui" : actor;
    }

    /// <inheritdoc />
    public string Place { get; }

    /// <inheritdoc />
    public string KeyColumn { get; }

    /// <inheritdoc />
    public bool TryRead(string key, out string docText)
    {
        docText = string.Empty;
        if (!TryResolve(key, out var row, out _)) return false;
        try
        {
            switch (row.Kind)
            {
                case GraphRowKind.Endpoint:
                    var resource = FindResource(row.RawKey);
                    if (resource is null) return false;
                    docText = EditorJson(new Dictionary<string, object?>
                    {
                        ["kind"] = "endpoint",
                        ["key"] = row.RawKey,
                        ["collection"] = row.Collection,
                        ["resourceType"] = resource.Identifier.ResourceType,
                        ["id"] = resource.Identifier.Id,
                        ["symbol"] = resource.Symbol,
                        ["metadata"] = resource.Metadata,
                        ["editable"] = _policy.EditableFields(GraphRowKind.Endpoint),
                    });
                    return true;
                case GraphRowKind.Edge:
                    var edge = ParseEdge(row.RawKey);
                    if (edge is null) return false;
                    docText = EditorJson(new Dictionary<string, object?>
                    {
                        ["kind"] = "edge",
                        ["key"] = row.RawKey,
                        ["collection"] = row.Collection,
                        ["source"] = edge.Value.SourceKey,
                        ["target"] = edge.Value.TargetKey,
                        ["refType"] = edge.Value.RefType,
                        ["editable"] = _policy.EditableFields(GraphRowKind.Edge),
                    });
                    return true;
                case GraphRowKind.Relation:
                    var declaration = Wait(() => _coordinator.GetRelationDeclarationAsync(row.RawKey));
                    if (declaration is null) return false;
                    docText = EditorJson(new Dictionary<string, object?>
                    {
                        ["kind"] = "relation",
                        ["key"] = row.RawKey,
                        ["collection"] = row.Collection,
                        ["relationId"] = declaration.RelationId,
                        ["workflowId"] = declaration.WorkflowId,
                        ["source"] = declaration.Source,
                        ["sourceType"] = declaration.SourceType,
                        ["target"] = declaration.Target,
                        ["targetType"] = declaration.TargetType,
                        ["refType"] = declaration.RefType,
                        ["editable"] = _policy.EditableFields(GraphRowKind.Relation),
                    });
                    return true;
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>可写行类型与可编辑字段由 <see cref="IGraphRowEditPolicy"/> 裁决；写入原语只支持端点符号。</remarks>
    public BatchItemOutcome Upsert(string key, string docText)
    {
        if (!TryResolve(key, out var row, out var resolveError))
            return BatchItemOutcome.Fail(key,
                resolveError is null ? BatchItemStatus.NotFound : BatchItemStatus.Rejected,
                resolveError ?? $"图行不存在：{key}");
        if (!_policy.CanUpsert(row.Kind, out var rejection))
            return BatchItemOutcome.Fail(key, BatchItemStatus.Rejected, rejection);

        Resource? resource;
        try
        {
            resource = FindResource(row.RawKey);
        }
        catch (Exception ex)
        {
            return BatchItemOutcome.Fail(key, BatchItemStatus.Rejected, "图库读取失败：" + ex.Message);
        }

        if (resource is null) return BatchItemOutcome.Fail(key, BatchItemStatus.NotFound, $"端点不存在：{row.RawKey}");

        if (!TryReadSymbol(docText, out var symbol, out var error)) return BatchItemOutcome.Fail(key, BatchItemStatus.Rejected, error);
        try
        {
            Wait(() => _coordinator.UpdateResourceAsync(resource.Identifier, resource.Metadata, symbol));
        }
        catch (Exception ex)
        {
            return BatchItemOutcome.Fail(key, BatchItemStatus.Rejected, "写入失败：" + ex.Message);
        }

        return new BatchItemOutcome(key, BatchItemStatus.Ok, $"端点符号已更新：{(string.IsNullOrEmpty(symbol) ? "（空）" : symbol)}");
    }

    /// <inheritdoc />
    public BatchItemOutcome Delete(string key)
    {
        if (!TryResolve(key, out var row, out var resolveError))
            return BatchItemOutcome.Fail(key,
                resolveError is null ? BatchItemStatus.NotFound : BatchItemStatus.Rejected,
                resolveError ?? $"图行不存在：{key}");

        try
        {
            return row.Kind switch
            {
                GraphRowKind.Endpoint => Map(key, Wait(() => _coordinator.DeleteEndpointByKeyDurablyAsync(row.RawKey, _actor + "-delete-endpoint"))),
                GraphRowKind.Edge => Map(key, Wait(() => _coordinator.DeleteEdgeDurablyAsync(row.RawKey, _actor + "-delete-edge"))),
                GraphRowKind.Relation => Map(key, Wait(() => _coordinator.DeleteDeclarationDurablyAsync(row.RawKey, _actor + "-delete-declaration"))),
                _ => BatchItemOutcome.Fail(key, BatchItemStatus.Rejected, "该图行类型不支持删除（未知行）"),
            };
        }
        catch (Exception ex)
        {
            return BatchItemOutcome.Fail(key, BatchItemStatus.Rejected, "删除失败：" + ex.Message);
        }
    }

    /// <summary>删除结果映射（GraphDeleteOutcome ⇒ BatchItemOutcome；墓碑键/原因可见化）。</summary>
    private static BatchItemOutcome Map(string key, GraphDeleteOutcome outcome)
        => outcome.Status switch
        {
            GraphDeleteStatus.Ok => new BatchItemOutcome(key, BatchItemStatus.Ok,
                (outcome.Message ?? "已删除") + (string.IsNullOrWhiteSpace(outcome.TombstoneKey) ? string.Empty : $"（墓碑={outcome.TombstoneKey}）")),
            GraphDeleteStatus.Skipped => new BatchItemOutcome(key, BatchItemStatus.Skipped, outcome.Message ?? "已删除（幂等）"),
            GraphDeleteStatus.NotFound => new BatchItemOutcome(key, BatchItemStatus.NotFound, outcome.Message ?? "图行不存在"),
            _ => new BatchItemOutcome(key, BatchItemStatus.Rejected, outcome.Message ?? "删除被拒绝"),
        };

    // ---- 解析（写身份 → 真主键 + 行类型）----

    /// <summary>解析结果（集合坐标可空 = 调用方传裸主键）。</summary>
    private readonly record struct ResolvedRow(string? Collection, string RawKey, GraphRowKind Kind);

    /// <summary>
    /// 键解析：集合坐标切分 = <see cref="GraphCollectionCoordinates.Split"/>（唯一原语）；
    /// 行类型按主键文法 + 真实存在性判定（声明 → 边 → 端点）。
    /// </summary>
    /// <returns>true = 已解析；false 且 <paramref name="error"/> 非空 = 基础设施失败（禁当不存在）。</returns>
    private bool TryResolve(string? key, out ResolvedRow row, out string? error)
    {
        row = default;
        error = null;
        if (string.IsNullOrWhiteSpace(key)) return false;

        string? collection;
        string raw;
        try
        {
            (collection, raw) = GraphCollectionCoordinates.Split(_coordinator.ListCollections(), key.Trim());
        }
        catch (Exception ex)
        {
            error = "图库读取失败：" + ex.Message;
            return false;
        }

        if (raw.Length == 0) return false;
        if (!TryClassify(raw, out var kind, out error)) return false;
        row = new ResolvedRow(collection, raw, kind);
        return true;
    }

    /// <summary>行类型判定（真实存在性优先，禁按字符串猜域；无跨集合扫描）。</summary>
    private bool TryClassify(string raw, out GraphRowKind kind, out string? error)
    {
        kind = GraphRowKind.Unknown;
        error = null;
        try
        {
            if (Wait(() => _coordinator.GetRelationDeclarationAsync(raw)) is not null)
            {
                kind = GraphRowKind.Relation;
                return true;
            }

            if (EdgeIdKeys.TryParse(raw, out _, out _, out _)
                && Wait(() => _coordinator.GetEdgeDocAsync(raw)) is not null)
            {
                kind = GraphRowKind.Edge;
                return true;
            }

            if (Wait(() => _coordinator.GetEndpointDocAsync(raw)) is not null)
            {
                kind = GraphRowKind.Endpoint;
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            error = "图库读取失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>边主键反解（单一文法 = <see cref="EdgeIdKeys.TryParse"/>）。</summary>
    private static (string SourceKey, string TargetKey, string RefType)? ParseEdge(string raw)
        => EdgeIdKeys.TryParse(raw, out var source, out var target, out var refType)
            ? (source, target, refType)
            : null;

    /// <summary>端点查（会话内存端点表；唯一键文法 = 协调器 <see cref="IGraphKeyGrammar"/>）。</summary>
    private Resource? FindResource(string uniqueKey)
        => Wait(() => _coordinator.GetAllResourcesAsync())
            .FirstOrDefault(r => string.Equals(_coordinator.Keys.Endpoint(r.Identifier), uniqueKey, StringComparison.Ordinal));

    /// <summary>编辑器 JSON 取 <c>symbol</c>（缺失/null ⇒ 清空；非字符串 ⇒ 拒绝）。</summary>
    private static bool TryReadSymbol(string? docText, out string? symbol, out string error)
    {
        symbol = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(docText))
        {
            error = "记录为空：未提供 symbol 字段";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(docText!);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "记录 JSON 需为对象（{\"symbol\":\"...\"}）";
                return false;
            }

            if (!doc.RootElement.TryGetProperty("symbol", out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (value.ValueKind != JsonValueKind.String)
            {
                error = "symbol 需为字符串或 null";
                return false;
            }

            symbol = value.GetString();
            return true;
        }
        catch (JsonException ex)
        {
            error = "记录 JSON 非法：" + ex.Message;
            return false;
        }
    }

    /// <summary>编辑器 JSON（平台统一 PrettyPrint：缩进 + 非 ASCII 直出）。</summary>
    private static string EditorJson(Dictionary<string, object?> map)
        => JsonSerializationService.Instance.Serialize(map, JsonContext.PrettyPrint);

    /// <summary>同步桥（行端口签名同步；在无同步上下文线程池上执行，避免同步上下文死锁）。</summary>
    private static T Wait<T>(Func<Task<T>> action) => SyncAsyncBridge.WaitResult(action);

    private static void Wait(Func<Task> action)
        => SyncAsyncBridge.WaitResult(async () => { await action().ConfigureAwait(false); return true; });
}
