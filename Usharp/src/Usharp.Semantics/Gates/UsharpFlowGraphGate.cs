using System;
using System.Collections.Generic;
using System.Linq;
using Share.LogicComposition.Conversion.Models;
using Share.LogicComposition.Conversion.Validation;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// 规则 ⑬：<c>[Flow]</c> 组合图判据（US1307/US1308）。
/// <para>判据载体 = 声明面结构事实：步骤 <c>~subflow</c> 边 + <c>connects=上游流号:边类型</c> 边。</para>
/// <para>范围：只判 <c>[Flow]</c> 之间的组合图；<b>不得</b>对片段库整体判「唯一入口」（片段是库，不是单图）。</para>
/// </summary>
internal sealed class FlowGraphGateRule : IGateRule<UsharpGateModel>
{
    public string Name => "usharp.flowgraph";

    public void Check(UsharpGateModel model, IConversionDiagnosticSink sink)
    {
        var flows = model.Flows;
        if (flows.Count == 0) return;

        var byId = new Dictionary<string, UsharpFlowDecl>(StringComparer.Ordinal);
        foreach (var flow in flows)
        {
            if (string.IsNullOrWhiteSpace(flow.FlowId)) continue;
            byId[flow.FlowId] = flow; // 重名由 US0015 判红；本规则只看首个
        }
        if (byId.Count == 0) return;

        var outgoing = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var inboundCount = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in byId.Keys)
        {
            outgoing[id] = new HashSet<string>(StringComparer.Ordinal);
            inboundCount[id] = 0;
        }

        foreach (var flow in byId.Values)
        {
            foreach (var step in flow.Steps)
            {
                var sub = (step.SubFlow ?? string.Empty).Trim();
                if (sub.Length == 0 || !byId.ContainsKey(sub)) continue;
                AddEdge(sink, flow, flow.FlowId, sub, outgoing, inboundCount);
            }

            foreach (var connect in flow.Connects)
            {
                var upstream = (connect.UpstreamFlowId ?? string.Empty).Trim();
                if (upstream.Length == 0 || !byId.ContainsKey(upstream)) continue;
                AddEdge(sink, flow, upstream, flow.FlowId, outgoing, inboundCount);
            }
        }

        ReportCycles(sink, byId, outgoing);
        ReportEntryUniqueness(sink, byId, outgoing, inboundCount);
    }

    private static void AddEdge(
        IConversionDiagnosticSink sink, UsharpFlowDecl owner,
        string from, string to,
        Dictionary<string, HashSet<string>> outgoing, Dictionary<string, int> inboundCount)
    {
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.FlowGraphCycle,
                $"[Flow] {from}: 组合图存在自环（流引用自身）",
                owner.SourceFile, owner.LineNumber));
            return;
        }

        if (outgoing[from].Add(to)) inboundCount[to]++;
    }

    private static void ReportCycles(
        IConversionDiagnosticSink sink, Dictionary<string, UsharpFlowDecl> byId,
        Dictionary<string, HashSet<string>> outgoing)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=未访问 1=在栈 2=完成
        foreach (var id in byId.Keys) state[id] = 0;

        foreach (var root in byId.Keys)
        {
            if (state[root] != 0) continue;
            var stack = new Stack<(string Id, IEnumerator<string> Next)>();
            state[root] = 1;
            stack.Push((root, outgoing[root].GetEnumerator()));
            while (stack.Count > 0)
            {
                var (id, next) = stack.Peek();
                if (!next.MoveNext())
                {
                    state[id] = 2;
                    next.Dispose();
                    stack.Pop();
                    continue;
                }

                var child = next.Current;
                if (!state.TryGetValue(child, out var childState)) continue;
                if (childState == 1)
                {
                    sink.Report(UsharpGateDiagnostics.Error(
                        UsharpCodes.FlowGraphCycle,
                        $"[Flow] 组合图存在环：{id} → {child}",
                        byId[id].SourceFile, byId[id].LineNumber));
                    continue;
                }
                if (childState == 2) continue;

                state[child] = 1;
                stack.Push((child, outgoing[child].GetEnumerator()));
            }
        }
    }

    private static void ReportEntryUniqueness(
        IConversionDiagnosticSink sink, Dictionary<string, UsharpFlowDecl> byId,
        Dictionary<string, HashSet<string>> outgoing, Dictionary<string, int> inboundCount)
    {
        // 弱连通组件（无向）内入口流（无入边）必须恰一：多入口 = 组合无唯一起点。
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var undirected = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var id in byId.Keys) undirected[id] = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in outgoing)
            foreach (var target in pair.Value)
            {
                undirected[pair.Key].Add(target);
                undirected[target].Add(pair.Key);
            }

        foreach (var root in byId.Keys)
        {
            if (!seen.Add(root)) continue;
            var component = new List<string>();
            var queue = new Queue<string>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                component.Add(id);
                foreach (var peer in undirected[id])
                    if (seen.Add(peer)) queue.Enqueue(peer);
            }

            var entries = component.Where(id => inboundCount[id] == 0).ToList();
            if (entries.Count == 1) continue;

            var owner = byId[entries.Count > 0 ? entries[0] : component[0]];
            sink.Report(UsharpGateDiagnostics.Error(
                UsharpCodes.FlowGraphEntryNotSingle,
                $"[Flow] 组件入口流={entries.Count}（须=1）：[{string.Join(",", entries.OrderBy(e => e, StringComparer.Ordinal))}]",
                owner.SourceFile, owner.LineNumber));
        }
    }
}
