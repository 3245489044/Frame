using System;
using System.Collections.Generic;
using System.Linq;
using Plate.DslMethod.Model;
using Plate.DslMethod.Schema;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// 事实产出的**唯一实现**：把一次编译的声明面投影为 <see cref="StaticFactSet"/>。
/// <para>
/// 口径三条：
/// ① 只读既有 facet 视图与 <c>[Node]</c> 声明，**不重新解析源文本**（端口解析复用
/// <see cref="ResourceNodeType.ParsePorts"/>，与 Emit 读取器同一原始实现）；
/// ② 字段值保持声明原文，不做归一（归一动作属规则/门禁，不属事实层）；
/// ③ 缺省字段不回填默认值 —— 「未声明」与「声明为空」必须可区分。
/// </para>
/// </summary>
public static class StaticFactBuilder
{
    /// <summary>构建事实集（同一编译单元只构建一次，供全部静态规则共读）。</summary>
    public static StaticFactSet Build(UsharpGateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var facts = new StaticFactSet();
        AddKeySpaceFacts(model, facts);
        AddNodeFacts(model, facts);
        AddFlowFacts(model, facts);
        AddRelationFacts(model, facts);
        AddEdgeFacts(model, facts);
        AddImplFacts(model.ImplFacts, facts);
        return facts;
    }

    // ── 键声明面（族/面/端口）────────────────────────────────────────────

    private static void AddKeySpaceFacts(UsharpGateModel model, StaticFactSet facts)
    {
        foreach (var space in model.KeySpaces)
        {
            foreach (var family in space.Families)
            {
                facts.Add(new StaticFact(
                    StaticFactKind.Family,
                    family.Id,
                    space.SourceFile,
                    space.LineNumber,
                    Bag(
                        ("template", family.Template),
                        ("prefix", family.FamilyPrefix),
                        ("domain", family.DomainId),
                        ("cardinality", family.Cardinality),
                        ("relation", family.Relation))));

                foreach (var surface in family.Surfaces)
                    facts.Add(new StaticFact(
                        StaticFactKind.Surface,
                        $"{surface.FamilyId}/{surface.Surface}",
                        space.SourceFile,
                        space.LineNumber,
                        Bag(
                            ("family", surface.FamilyId),
                            ("name", surface.Surface),
                            ("templates", Join(surface.Templates)))));
            }

            foreach (var port in space.Ports)
                facts.Add(new StaticFact(
                    StaticFactKind.Port,
                    port.Name,
                    space.SourceFile,
                    port.LineNumber > 0 ? port.LineNumber : space.LineNumber,
                    Bag(
                        ("direction", port.Direction),
                        ("family", port.FamilyId),
                        ("required", port.Required ? "true" : "false"),
                        ("cardinality", port.Cardinality),
                        ("default", port.DefaultValue))));
        }
    }

    // ── 执行体声明面（[Node]）────────────────────────────────────────────

    private static void AddNodeFacts(UsharpGateModel model, StaticFactSet facts)
    {
        foreach (var decl in model.Declarations.Nodes)
        {
            var name = decl.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;

            var fn = decl.Field("fn");
            facts.Add(new StaticFact(
                StaticFactKind.Node,
                name,
                decl.SourceFile,
                decl.LineNumber,
                Bag(
                    ("fn", string.IsNullOrWhiteSpace(fn) ? name : fn.Trim()),
                    ("fn-declared", fn),
                    ("kind", decl.Field("kind")),
                    ("inports", Join(Ports(decl, "inports"))),
                    ("outports", Join(Ports(decl, "outports"))),
                    ("required", Join(Ports(decl, "required"))),
                    ("nullable", Join(Ports(decl, "nullable"))),
                    ("conditional", Join(Ports(decl, "conditional"))),
                    ("result_adapter", decl.Field("result_adapter")),
                    ("error_map", decl.Field("error_map")))));
        }
    }

    // ── 流声明面（[Flow] + 步骤）────────────────────────────────────────

    private static void AddFlowFacts(UsharpGateModel model, StaticFactSet facts)
    {
        foreach (var flow in model.Flows)
        {
            // 外部 I/O 面（input=/output=）：入参闭包的第三端点（另两者 = 同流上游 outport、端口词表）。
            var flowBag = Bag(
                ("over", flow.OverSpaceId),
                ("success", flow.SuccessCriterion),
                ("view", flow.ViewId),
                ("inputs", Join(flow.Inputs)),
                ("outputs", Join(flow.Outputs)));

            facts.Add(new StaticFact(
                StaticFactKind.Flow,
                flow.FlowId,
                flow.SourceFile,
                flow.LineNumber,
                flowBag));

            for (var index = 0; index < flow.Steps.Count; index++)
            {
                var step = flow.Steps[index];
                var key = step.Key?.Trim();
                if (string.IsNullOrWhiteSpace(key)) continue;

                facts.Add(new StaticFact(
                    StaticFactKind.Step,
                    $"{flow.FlowId}/{key}",
                    flow.SourceFile,
                    step.LineNumber > 0 ? step.LineNumber : flow.LineNumber,
                    Bag(
                        ("flow", flow.FlowId),
                        ("key", key),
                        ("subflow", step.SubFlow),
                        // 步序：数据流闭包只认「上游」（写入顺序 = 依赖方向）。
                        ("index", index.ToString()),
                        ("emits", Join(step.Emits)))));

                // 步骤 → 目标（子流优先，否则按节点名解析）：闭包因，供 Acyclic/存在性判据复用。
                var target = string.IsNullOrWhiteSpace(step.SubFlow)
                    ? new StaticFactRef(StaticFactKind.Node, key)
                    : new StaticFactRef(StaticFactKind.Flow, step.SubFlow!.Trim());
                facts.Link("step-target", new StaticFactRef(StaticFactKind.Flow, flow.FlowId), target);
            }
        }
    }

    // ── 关系声明面（[Relation]）──────────────────────────────────────────

    private static void AddRelationFacts(UsharpGateModel model, StaticFactSet facts)
    {
        foreach (var relation in model.Relations)
        {
            facts.Add(new StaticFact(
                StaticFactKind.Relation,
                relation.OperationId,
                relation.SourceFile,
                relation.LineNumber,
                Bag(
                    ("edge", relation.Edge),
                    ("src", relation.Source),
                    ("tgt", relation.Target),
                    ("exists", Join(relation.Exists)),
                    ("duplicate", relation.Duplicate),
                    ("on_missing", relation.OnMissing),
                    ("on_mismatch", relation.OnMismatch),
                    ("intent", relation.Intent),
                    ("flow", relation.Flow),
                    ("namespace", relation.Namespace),
                    ("provision", relation.Provision))));

            if (!string.IsNullOrWhiteSpace(relation.Edge))
                facts.Link("relation-edge",
                    new StaticFactRef(StaticFactKind.Relation, relation.OperationId),
                    new StaticFactRef(StaticFactKind.Edge, relation.Edge));
        }
    }

    // ── 边类型声明面（[Edge]）─────────────────────────────────────────────

    private static void AddEdgeFacts(UsharpGateModel model, StaticFactSet facts)
    {
        foreach (var decl in model.Declarations.Edges)
        {
            var name = decl.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;

            facts.Add(new StaticFact(
                StaticFactKind.Edge,
                name,
                decl.SourceFile,
                decl.LineNumber,
                Bag(
                    ("from", decl.Field("from")),
                    ("to", decl.Field("to")),
                    ("ur", decl.Field("ur")))));
        }
    }

    // ── 实现面（functions.facts.json）────────────────────────────────────

    /// <summary>
    /// 实现面事实：<c>Impl</c>（函数级汇总）+ <c>ImplKey</c>（<c>{fn}/{key}</c>，每分支一键一条）。
    /// 未提供事实文件 ⇒ 不产出任何 Impl 事实 ⇒ 交叉判据按「目标面为空但目标种类全空」跳过，
    /// 与单文件编译的既有跳过语义一致（禁把「没事实」误判成「实现什么都不产」）。
    /// </summary>
    private static void AddImplFacts(StaticImplFacts? impl, StaticFactSet facts)
    {
        if (impl is null) return;

        foreach (var skip in impl.Skipped)
        {
            var declared = new StaticFact(
                StaticFactKind.ImplSkip,
                $"{skip.File}:{skip.Line}",
                skip.File,
                skip.Line,
                Bag(
                    ("fn", skip.Fn),
                    ("reason", skip.Reason)));
            facts.Add(declared);
        }

        foreach (var fn in impl.Functions)
        {
            var keys = fn.Keys;
            var implFact = new StaticFact(
                StaticFactKind.Impl,
                fn.Fn,
                fn.File,
                fn.Line,
                Bag(
                    ("fn", fn.Fn),
                    ("method", fn.Method),
                    ("rejection", fn.HasRejection ? "true" : "false"),
                    ("branch_count", fn.Branches.Count.ToString()),
                    ("declared", Join(fn.ProducedPorts)),
                    ("return_keys", Join(keys))));
            facts.Add(implFact);

            foreach (var branch in fn.Branches)
            {
                var branchFact = new StaticFact(
                    StaticFactKind.ImplBranch,
                    $"{fn.Fn}/{branch.Id}",
                    fn.File,
                    branch.Line > 0 ? branch.Line : fn.Line,
                    Bag(
                        ("fn", fn.Fn),
                        ("branch", branch.Id),
                        ("keys", Join(branch.Keys))));
                facts.Add(branchFact);

                foreach (var key in branch.Keys)
                {
                    var keyFact = new StaticFact(
                        StaticFactKind.ImplKey,
                        $"{fn.Fn}/{key}",
                        fn.File,
                        branch.Line > 0 ? branch.Line : fn.Line,
                        Bag(
                            ("fn", fn.Fn),
                            ("key", key),
                            ("branch", branch.Id)));
                    facts.Add(keyFact);
                }
            }
        }
    }

    // ── 辅助 ───────────────────────────────────────────────────────────

    /// <summary>
    /// 端口键解析（**单一原始实现** = <see cref="ResourceNodeType.ParsePorts"/>）：
    /// 未声明/空白 ⇒ 空表；坏段由闸A 的既有端口规则报出，本层不重复判。
    /// </summary>
    private static IReadOnlyList<string> Ports(DslDeclaration decl, string field)
    {
        var raw = decl.Field(field);
        return string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : ResourceNodeType.ParsePorts(raw).Keys.ToList();
    }

    private static IReadOnlyDictionary<string, string> Bag(params (string Key, string? Value)[] pairs)
    {
        var bag = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
            if (!string.IsNullOrWhiteSpace(value))
                bag[key] = value;
        return bag;
    }

    private static string? Join(IReadOnlyList<string>? values)
        => values is null || values.Count == 0 ? null : string.Join(',', values);
}
