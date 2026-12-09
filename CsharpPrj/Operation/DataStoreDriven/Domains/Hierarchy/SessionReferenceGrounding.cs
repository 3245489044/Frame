using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.Node.Relations;
using Operation.DataStoreDriven.Abstractions;
using Operation.DataStoreDriven.Core;
using Operation.DataStoreDriven.Graph;
using UniversalWorkflowFramework.Relations;
using UniversalWorkflowFramework.Relations.Gather.Adapters;
using UniversalWorkflowFramework.Core.Models;

namespace Operation.DataStoreDriven.Core;

/// <summary>session 域接地服务（U8 域半）：会话根镜像 / session_owns 子图 / 时序投影。</summary>
public sealed class SessionReferenceGrounding
{
    private readonly GraphEdgeWriter _edges;
    private readonly GraphMirrorWriter _mirrors;
    private readonly ReferenceGraphCoordinator _graph;
    private readonly SessionRelationSurface _relations;

    public SessionReferenceGrounding(
        GraphEdgeWriter edges, GraphMirrorWriter mirrors, ReferenceGraphCoordinator graph, IRelationPorts ports)
    {
        _edges = edges ?? throw new ArgumentNullException(nameof(edges));
        _mirrors = mirrors ?? throw new ArgumentNullException(nameof(mirrors));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _relations = new SessionRelationSurface(ports ?? throw new ArgumentNullException(nameof(ports)));
    }

    /// <summary>会话根端点：幂等建 session.{name} 端点镜像。</summary>
    public Task EnsureSessionMirrorAsync(string sessionName, CancellationToken ct = default)
    {
        var sessionKey = SessionMessageKeys.SessionRootRef(sessionName);
        return _mirrors.EnsureResourceAsync(
            new ResourceIdentifier { ResourceType = NodeResourceTypes.Session, Id = sessionKey.Value },
            sessionKey.Value, ct);
    }

    /// <summary>移除会话根端点镜像（级联清边）。</summary>
    public Task RemoveSessionMirrorAsync(string sessionName, CancellationToken ct = default)
    {
        var sessionKey = SessionMessageKeys.SessionRootRef(sessionName);
        return _graph.DeleteEndpointDurablyAsync(
            new ResourceIdentifier { ResourceType = NodeResourceTypes.Session, Id = sessionKey.Value }, "session-removed", ct);
    }

    /// <summary>会话归属边（session_owns）：把业务节点挂到会话根（幂等加法）。</summary>
    public async Task AddSessionMessageLinkAsync(string sessionName, string workflowId, string nodeKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionName);
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeKey);
        await EnsureSessionMirrorAsync(sessionName, ct).ConfigureAwait(false);
        var result = await _relations.AttachNodeAsync(sessionName, nodeKey, workflowId, ct).ConfigureAwait(false);
        RelationResultGuard.ThrowIfFailed(result);
    }

    /// <summary>会话子图节点键集：按 <c>session_owns</c> 边枚举（唯一读入口；空集带空因）。</summary>
    public async Task<IReadOnlyList<string>> GetSessionNodeKeysAsync(string sessionName, string workflowId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionName)) return Array.Empty<string>();
        var result = await _relations
            .EnumerateNodesAsync(sessionName, workflowId, ct)
            .ConfigureAwait(false);
        return result.Keys;
    }

    /// <summary>会话子图投影（时序序唯一实现）。</summary>
    public async Task<IReadOnlyList<NodeProjectionItem>> ProjectSessionNodesAsync(string sessionName, string workflowId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionName)) return Array.Empty<NodeProjectionItem>();
        var keys = await GetSessionNodeKeysAsync(sessionName, workflowId, ct).ConfigureAwait(false);
        if (keys.Count == 0) return Array.Empty<NodeProjectionItem>();
        return keys
            .OrderBy(k => k, SessionMessageKeys.OrderComparer)
            .Select(k => new NodeProjectionItem(k, workflowId, ParseMsgSeq(k)))
            .ToList();
    }

    private static int ParseMsgSeq(string? nodeKey) => SessionMessageKeys.ParseSeq(nodeKey);
}
