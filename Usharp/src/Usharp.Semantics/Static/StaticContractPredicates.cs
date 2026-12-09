using System;
using System.Collections.Generic;
using System.Linq;

namespace Usharp.Semantics;

/// <summary>
/// 静态判据的原子谓词集（内核原语）。
/// <para>
/// 判据全集的划分原则：所有「声明—声明」「声明—实现」矛盾都能归约为 8 个谓词之一 ——
/// 存在（<c>exists</c>）/ 包含（<c>subset</c>）/ 唯一（<c>unique</c>）/ 闭包（<c>closure</c>）/
/// 无环（<c>acyclic</c>）/ 基数（<c>cardinality</c>）/ 模板（<c>template</c>）/ 新鲜（<c>fresh</c>）。
/// 规则只描述「用哪个谓词、参数是什么」，谓词只做机械求值 —— 二者不互相渗透。
/// </para>
/// <para>
/// <b>未注册的谓词</b>（当前 <c>template</c>：需键模板占位符文法参与，待 P1 与 <c>[KeySpace]</c>
/// canonical 文法对齐后启用）一旦被规则引用，内核**抛异常**：宁可装配期失败，也不许规则存在但不生效。
/// </para>
/// </summary>
public static class StaticContractPredicates
{
    /// <summary>闭包：事实的某个引用集合，其每一项都必须在目标种类中已声明。</summary>
    public const string Closure = "closure";

    /// <summary>包含：左集合 ⊆ 右集合（可带豁免项）。</summary>
    public const string Subset = "subset";

    /// <summary>唯一：作用种类内标识不得重复（重复即静默首胜，必须报出）。</summary>
    public const string Unique = "unique";

    /// <summary>
    /// 全称：来源事实的集合项必须在**每一个**目标事实的同类集合中都存在（∀ 语义）。
    /// <para>
    /// 与 <see cref="Closure"/>（∃：至少要有一个目标命中）互补。凡是「每个分支/每条记录都必须满足」
    /// 的判据都用本谓词——端口信封就是这类：引擎按实际分支的信封判缺失，并集存在性会放过缺口。
    /// </para>
    /// </summary>
    public const string Each = "each";

    /// <summary>存在：事实的标量引用必须指向已声明的目标事实。</summary>
    public const string Exists = "exists";

    /// <summary>无环：某语义链路的有向图不得成环。</summary>
    public const string Acyclic = "acyclic";

    /// <summary>基数：集合字段的元素个数须落在区间内。</summary>
    public const string Cardinality = "cardinality";

    /// <summary>模板：键模板须可被声明文法反推（占位符 ⊆ 身份占位符）。</summary>
    public const string Template = "template";

    /// <summary>新鲜：两处指纹必须一致（生成物 ↔ 真源）。</summary>
    public const string Fresh = "fresh";

    /// <summary>
    /// 投影：把「事实存在」本身变为一条诊断（不判对错，只报出）。
    /// <para>
    /// 用途是让**盲区可见**：抽取器抽不出的函数、被跳过的判据，若没有一种「把事实报出来」的谓词，
    /// 就只能靠调用方在框架外打印 —— 那样 CI 里看不到，等于不存在。
    /// </para>
    /// </summary>
    public const string Report = "report";

    /// <summary>
    /// 多端点闭包：集合项必须在**若干来源面之一**命中（数据流来源判定，见 <see cref="EvaluateResolve"/>）。
    /// <para>与 <see cref="Closure"/> 的区别在终点个数：closure 一个终点面，resolve 三个（上游 / 词表 / 入参）。</para>
    /// </summary>
    public const string Resolve = "resolve";

    /// <summary>
    /// 装配缺省内核（注册当前已实现的全部谓词）。
    /// <para>装配点唯一：新增谓词只改本方法一处，规则目录不必感知。</para>
    /// </summary>
    public static StaticContractKernel Kernel()
        => new StaticContractKernel()
            .Register(Closure, EvaluateClosure)
            .Register(Subset, EvaluateSubset)
            .Register(Unique, EvaluateUnique)
            .Register(Each, EvaluateEach)
            .Register(Exists, EvaluateExists)
            .Register(Cardinality, EvaluateCardinality)
            .Register(Acyclic, EvaluateAcyclic)
            .Register(Fresh, EvaluateFresh)
            .Register(Report, EvaluateReport)
            .Register(Resolve, EvaluateResolve);

    // ── closure ─────────────────────────────────────────────────────────

    /// <summary>
    /// 参数：<c>field</c>（事实字段，集合）、<c>targetKind</c>（目标事实种类）、
    /// <c>exemptPrefix</c>（豁免前缀，可选）、<c>minus</c>（要扣除的字段名，逗号分隔，可选）、
    /// <c>targetPrefixField</c>（目标标识前缀取值的字段名，可选；目标 id = <c>{前缀}/{项}</c>）、
    /// <c>guardKind</c>（前置存在性：前缀在 <c>guardKind</c> 中无对应事实 ⇒ 本条跳过，可选）。
    /// <para>
    /// <b>为何需要 targetPrefixField + guardKind</b>：跨面判据（声明 ↔ 实现）的目标标识是复合坐标
    /// <c>{fn}/{key}</c>；而事实文件只覆盖部分函数时，「该 fn 无事实」不等于「该 fn 什么都不产」，
    /// 必须由 guardKind 显式跳过 —— 否则覆盖率不足会放大成整片误报。
    /// </para>
    /// </summary>
    public static IEnumerable<StaticViolation> EvaluateClosure(StaticFactSet facts, StaticRuleSpec rule)
    {
        var field = Require(rule, "field");
        var target = TargetKind(rule);
        var exemptPrefix = rule.Arg("exemptPrefix");
        var targetPrefixField = rule.Arg("targetPrefixField");
        var guardKind = rule.Arg("guardKind");
        var minus = rule.Arg("minus")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var targets = facts.Ids(target);

        // 空表 ⇒ 该判据跳过：目标声明面未装载（单文件编译）时不得把全部引用误判为缺失，
        // 与闸A「未装载领域包 ⇒ 空表」的既有语义一致（装载缺失另由单文件 Info 码报出）。
        if (targets.Count == 0) yield break;

        foreach (var fact in facts.All(rule.Scope))
        {
            var excluded = minus
                .SelectMany(fieldName => fact.Set(fieldName))
                .ToHashSet(StringComparer.Ordinal);

            var prefix = targetPrefixField.Length == 0 ? null : fact.Field(targetPrefixField);
            if (targetPrefixField.Length > 0)
            {
                if (string.IsNullOrWhiteSpace(prefix)) continue;

                // 覆盖率守卫：前缀无对应事实 ⇒ 无事实可用，跳过（禁把缺事实判成缺产出）。
                if (guardKind.Length > 0 && !HasKind(guardKind, prefix!)) continue;
            }

            foreach (var item in fact.Set(field))
            {
                if (string.IsNullOrWhiteSpace(item)) continue;
                if (excluded.Contains(item)) continue;
                if (exemptPrefix.Length > 0 && item.StartsWith(exemptPrefix, StringComparison.Ordinal)) continue;

                var targetId = prefix is null ? item : $"{prefix}/{item}";
                if (targets.Contains(targetId)) continue;

                var where = prefix is null ? string.Empty : $"（{targetPrefixField}={prefix}）";
                yield return Violation(rule, fact,
                    $"{fact.Kind} '{fact.Id}' 的 {field} 项 '{item}' 在 {target} 声明面{where}中不存在（闭包无终点）",
                    $"{target}:{targetId}", "missing");
            }
        }

        bool HasKind(string kindName, string id)
            => StaticContractPredicates.HasKind(facts, kindName, id);
    }

    // ── resolve（多端点闭包 = 数据流来源判定）───────────────────────────

    /// <summary>
    /// 多端点闭包：集合里的每一项都必须在**任意一个**来源面中命中（不是单一目标面）。
    /// <para>
    /// 与 <see cref="Closure"/> 的分工：closure 判「引用必须在某个声明面里存在」（∃ 一个终点面）；
    /// resolve 判「数据从哪来」——同一条 inport 有**三个合法来源**：
    /// ① 同流程里**上游**步骤的 outport（步序 index 更小的产出）；
    /// ② 端口词表（<c>[KeySpace]</c> 的 <c>port</c> 行 = 实体端口）；
    /// ③ 流程自己声明的外部入参（<c>[Flow] input=</c>）。
    /// </para>
    /// <para>
    /// 为什么不能用 closure 顶替：closure 只认单一面，于是把「上游已产出」和「调用方传入」两类
    /// 合法 inport 全判成缺失 —— 实测 92 条 US1020 里 40 条属前者、52 条属后者，全部误报，
    /// 而误报经启动口径放大后直接 fail-closed（2026-12-09 17:33 运行：13 个节点域全 parse-failed）。
    /// 判据必须与「数据实际有来源」同粒度，否则红线只会教人绕过它。
    /// </para>
    /// <para>参数：<c>field</c>（载体集合字段）、<c>nodeKind</c>/<c>flowKind</c>/<c>stepKind</c>/<c>portKind</c>
    /// （事实种类）、<c>upstreamField</c>（步骤节点的产出字段）、<c>inputField</c>（流程外部入参字段）、
    /// <c>outputField</c>（子流对外产出字段，可选）、<c>exemptPrefix</c>（豁免前缀，可选）。</para>
    /// </summary>
    public static IEnumerable<StaticViolation> EvaluateResolve(StaticFactSet facts, StaticRuleSpec rule)
    {
        var field = Require(rule, "field");
        var upstreamField = Require(rule, "upstreamField");
        var inputField = Require(rule, "inputField");
        var outputField = rule.Arg("outputField");
        var nodeKind = KindOf(rule, "nodeKind");
        var flowKind = KindOf(rule, "flowKind");
        var stepKind = KindOf(rule, "stepKind");
        var portKind = KindOf(rule, "portKind");
        var exemptPrefix = rule.Arg("exemptPrefix");

        var flows = facts.All(flowKind);
        // 流声明面未装载（单文件编译 / 无 [Flow]）⇒ 不判：与 closure「空表跳过」同一语义，
        // 避免装载缺失被放大成整片误报。
        if (flows.Count == 0) yield break;

        var ports = facts.Ids(portKind);
        // 端口词表为空 ⇒ 三端点里最强的那个端点缺失 ⇒ 判定**不可判定**，必须跳过而不是判缺失。
        // 单文件编译（RoundSpecLoader 按 .ushar 逐个编译）恰好是这个形态：没有 [KeySpace] ⇒ 词表空，
        // 若在此继续判，agent-loop.ushar 立刻产出 21 条「inport 无来源」假阳性并把主循环回退到内置骨架
        // （实测 17:50 运行：闸A 拦截 22 条，FrameworkSegmentB fail-closed）。
        // 「单文件路径整体不判」是既有盲区，另由装载面报出，不能靠误报来补。
        if (ports.Count == 0) yield break;
        var steps = facts.All(stepKind);
        var nodes = facts.All(nodeKind);

        foreach (var flow in flows)
        {
            var ordered = steps
                .Where(s => string.Equals(s.Field("flow"), flow.Id, StringComparison.Ordinal))
                .Select(s => (
                    Fact: s,
                    Key: s.Field("key") ?? string.Empty,
                    Index: int.TryParse(s.Field("index"), out var i) ? i : int.MaxValue))
                .Where(s => s.Key.Length > 0)
                .OrderBy(s => s.Index)
                .ToList();
            if (ordered.Count == 0) continue;

            var declared = new HashSet<string>(flow.Set(inputField), StringComparer.Ordinal);
            var produced = new HashSet<string>(StringComparer.Ordinal);

            foreach (var step in ordered)
            {
                // 节点名是**文件内命名空间**（[Node] 可按文件重名，见 US1022 的 scope=file）：
                // 跨文件按名取节点会把 A 文件的同名节点错配到 B 文件的流程 —— 坐标必须带文件。
                var node = nodes.FirstOrDefault(n =>
                    string.Equals(n.Id, step.Key, StringComparison.Ordinal)
                    && string.Equals(n.File, step.Fact.File, StringComparison.OrdinalIgnoreCase));
                if (node is null)
                {
                    // 步骤指向子流：把该子流的对外产出并入本流「已产出」面（同样按文件匹配，避免同名流错配）。
                    if (outputField.Length == 0) continue;
                    var subFlow = flows.FirstOrDefault(f =>
                        string.Equals(f.Id, step.Key, StringComparison.Ordinal)
                        && string.Equals(f.File, step.Fact.File, StringComparison.OrdinalIgnoreCase));
                    if (subFlow is not null)
                        foreach (var port in subFlow.Set(outputField)) produced.Add(port);
                    continue;
                }

                foreach (var item in node.Set(field))
                {
                    if (string.IsNullOrWhiteSpace(item)) continue;
                    if (exemptPrefix.Length > 0 && item.StartsWith(exemptPrefix, StringComparison.Ordinal)) continue;
                    if (ports.Contains(item)) continue;
                    if (declared.Contains(item)) continue;
                    if (produced.Contains(item)) continue;

                    yield return Violation(rule, node,
                        $"{nodeKind} '{node.Id}' 的 {field} 项 '{item}' 在流程 '{flow.Id}' 无来源"
                        + "（上游未产出 / 端口词表未声明 / 流程未声明 input=）",
                        "upstream|port|input", "none");
                }

                // 本步产出只在**后续**步骤可见（写入顺序即依赖方向）：先判后并入。
                foreach (var port in node.Set(upstreamField)) produced.Add(port);
            }
        }
    }

    // ── each（∀ 目标）───────────────────────────────────────────────────

    /// <summary>
    /// 参数：<c>field</c>（来源集合字段）、<c>targetKind</c>（目标事实种类）、
    /// <c>targetPrefixField</c>（目标 <c>fn</c> 过滤字段名，可选）、<c>guardKind</c>（覆盖率守卫，可选）、
    /// <c>exemptPrefix</c>（豁免前缀，可选）、<c>minus</c>（要扣除的来源字段名，可选）。
    /// <para>对每个目标事实逐一判「来源集合 ⊆ 目标集合」，缺口按目标逐条报出（带分支归因）。</para>
    /// </summary>
    public static IEnumerable<StaticViolation> EvaluateEach(StaticFactSet facts, StaticRuleSpec rule)
    {
        var field = Require(rule, "field");
        var target = TargetKind(rule);
        var targetPrefixField = rule.Arg("targetPrefixField");
        var guardKind = rule.Arg("guardKind");
        var exemptPrefix = rule.Arg("exemptPrefix");
        var minus = rule.Arg("minus")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var targets = facts.All(target);
        if (targets.Count == 0) yield break;

        foreach (var fact in facts.All(rule.Scope))
        {
            var prefix = targetPrefixField.Length == 0 ? null : fact.Field(targetPrefixField);
            if (targetPrefixField.Length > 0)
            {
                if (string.IsNullOrWhiteSpace(prefix)) continue;
                if (guardKind.Length > 0 && !HasKind(facts, guardKind, prefix!)) continue;
            }

            var declared = fact.Set(field)
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Where(item => exemptPrefix.Length == 0 || !item.StartsWith(exemptPrefix, StringComparison.Ordinal))
                .ToList();
            if (declared.Count == 0) continue;

            var excluded = minus
                .SelectMany(fieldName => fact.Set(fieldName))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var targetFact in targets)
            {
                if (prefix is not null
                    && !string.Equals(targetFact.Field("fn"), prefix, StringComparison.Ordinal))
                    continue;

                var keys = targetFact.Set("keys").ToHashSet(StringComparer.Ordinal);
                var missing = declared
                    .Where(item => !excluded.Contains(item) && !keys.Contains(item))
                    .ToList();
                if (missing.Count == 0) continue;

                var branch = targetFact.Field("branch") ?? targetFact.Id;
                yield return Violation(rule, fact,
                    $"{fact.Kind} '{fact.Id}' 的 {field} 项 {string.Join("、", missing)} 在实现分支 '{branch}' 的产出键集中不存在"
                    + "（声明↔实现矛盾；该分支走到即 exec.port-missing）",
                    $"{target}:{targetFact.Id}",
                    $"keys=[{string.Join(",", keys)}]");
            }
        }
    }

    // ── subset ──────────────────────────────────────────────────────────

    /// <summary>参数：<c>left</c>/<c>right</c>（事实字段名，集合）、<c>exempt</c>（逗号分隔豁免项，可选）。</summary>
    public static IEnumerable<StaticViolation> EvaluateSubset(StaticFactSet facts, StaticRuleSpec rule)
    {
        var leftField = Require(rule, "left");
        var rightField = Require(rule, "right");
        var exempt = rule.Arg("exempt")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var fact in facts.All(rule.Scope))
        {
            var left = fact.Set(leftField);
            if (left.Count == 0) continue;

            var right = fact.Set(rightField);
            var extra = left
                .Where(item => !right.Contains(item, StringComparer.Ordinal)
                               && !exempt.Contains(item, StringComparer.Ordinal))
                .ToList();
            if (extra.Count == 0) continue;

            yield return Violation(rule, fact,
                $"{fact.Kind} '{fact.Id}' 的 {leftField} 含未在 {rightField} 声明的项：{string.Join(",", extra)}",
                $"{rightField}=[{string.Join(",", right)}]",
                $"{leftField}=[{string.Join(",", left)}]");
        }
    }

    // ── unique ──────────────────────────────────────────────────────────

    /// <summary>
    /// 参数：<c>scope</c>（可选，唯一性作用域：<c>file</c> = 按文件分组；其他值 = 该事实字段名；
    /// 缺省 = 全局）。重复一律报出，首见位置作为归因证据。
    /// <para>作用域是判据的一部分：「同名」只有在同一命名空间内才是缺陷。跨流同名的复用写法
    /// （region 骨架 vs 主链）在全局唯一下会产生整片误报，故作用域必须由规则声明，不可写死。</para>
    /// </summary>
    public static IEnumerable<StaticViolation> EvaluateUnique(StaticFactSet facts, StaticRuleSpec rule)
    {
        var scope = rule.Arg("scope");
        var first = new Dictionary<string, (string File, int Line, string Id)>(StringComparer.Ordinal);

        foreach (var fact in facts.All(rule.Scope))
        {
            var group = string.IsNullOrWhiteSpace(scope)
                ? string.Empty
                : string.Equals(scope, "file", StringComparison.OrdinalIgnoreCase)
                    ? fact.File
                    : fact.Field(scope) ?? string.Empty;

            var key = group + "|" + fact.Id;
            if (first.TryGetValue(key, out var origin))
            {
                var where = group.Length > 0 ? $"（作用域 {scope}={group}）" : "（全局）";
                yield return Violation(rule, fact,
                    $"{fact.Kind} '{fact.Id}' 重复声明{where}（首次声明于 {origin.File}:{origin.Line}；重复即静默首胜）",
                    "unique", fact.Id);
                continue;
            }

            first[key] = (fact.File, fact.Line, fact.Id);
        }
    }

    // ── exists ──────────────────────────────────────────────────────────

    /// <summary>参数：<c>field</c>（事实字段，标量）、<c>targetKind</c>（目标事实种类）。</summary>
    public static IEnumerable<StaticViolation> EvaluateExists(StaticFactSet facts, StaticRuleSpec rule)
    {
        var field = Require(rule, "field");
        var target = TargetKind(rule);
        var targets = facts.Ids(target);
        if (targets.Count == 0) yield break;

        foreach (var fact in facts.All(rule.Scope))
        {
            var value = fact.Field(field);
            if (value is null)
            {
                yield return Violation(rule, fact,
                    $"{fact.Kind} '{fact.Id}' 缺 {field}（引用必须显式声明，禁推断）", $"{target}:?", "missing");
                continue;
            }

            if (!targets.Contains(value))
                yield return Violation(rule, fact,
                    $"{fact.Kind} '{fact.Id}' 的 {field}='{value}' 未在 {target} 声明面中存在",
                    $"{target}:{value}", "missing");
        }
    }

    // ── cardinality ─────────────────────────────────────────────────────

    /// <summary>参数：<c>field</c>（事实字段，集合）、<c>min</c>/<c>max</c>（整数，缺省为不设限）。</summary>
    public static IEnumerable<StaticViolation> EvaluateCardinality(StaticFactSet facts, StaticRuleSpec rule)
    {
        var field = Require(rule, "field");
        var min = ParseBound(rule, "min", int.MinValue);
        var max = ParseBound(rule, "max", int.MaxValue);

        foreach (var fact in facts.All(rule.Scope))
        {
            var count = fact.Set(field).Count;
            if (count >= min && count <= max) continue;

            yield return Violation(rule, fact,
                $"{fact.Kind} '{fact.Id}' 的 {field} 元素数 {count} 不在 [{BoundText(min)}, {BoundText(max)}] 内",
                $"[{BoundText(min)}, {BoundText(max)}]", count.ToString());
        }
    }

    // ── acyclic ─────────────────────────────────────────────────────────

    /// <summary>参数：<c>type</c>（引用语义名，对应 <see cref="StaticFactSet.Links"/>）。</summary>
    public static IEnumerable<StaticViolation> EvaluateAcyclic(StaticFactSet facts, StaticRuleSpec rule)
    {
        var type = Require(rule, "type");
        var adjacency = facts.Links(type)
            .GroupBy(l => l.From.ToString(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(l => l.To.ToString()).ToList(), StringComparer.Ordinal);

        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=未访问 1=在栈 2=完成
        var stack = new List<string>();

        foreach (var node in adjacency.Keys)
        {
            foreach (var cycle in Walk(node))
                yield return new StaticViolation(
                    rule.RuleId, rule.Code, rule.Scope, cycle[0], string.Empty, 0,
                    $"{type} 链路存在环：{string.Join(" → ", cycle)}",
                    "acyclic", string.Join("→", cycle));
        }

        yield break;

        IEnumerable<IReadOnlyList<string>> Walk(string start)
        {
            var path = new List<string>();
            foreach (var cycle in Visit(start, path)) yield return cycle;
        }

        IEnumerable<IReadOnlyList<string>> Visit(string node, List<string> path)
        {
            if (state.TryGetValue(node, out var mark))
            {
                if (mark == 1)
                {
                    var at = path.IndexOf(node);
                    yield return path.Skip(at < 0 ? 0 : at).Append(node).ToList();
                }

                yield break;
            }

            state[node] = 1;
            path.Add(node);
            if (adjacency.TryGetValue(node, out var next))
                foreach (var child in next)
                    foreach (var cycle in Visit(child, path))
                        yield return cycle;
            path.RemoveAt(path.Count - 1);
            state[node] = 2;
        }
    }

    // ── fresh ───────────────────────────────────────────────────────────

    /// <summary>参数：<c>expectedField</c>/<c>actualField</c>（同一事实上的两处指纹字段）。</summary>
    public static IEnumerable<StaticViolation> EvaluateFresh(StaticFactSet facts, StaticRuleSpec rule)
    {
        var expectedField = Require(rule, "expectedField");
        var actualField = Require(rule, "actualField");

        foreach (var fact in facts.All(rule.Scope))
        {
            var expected = fact.Field(expectedField);
            var actual = fact.Field(actualField);
            if (expected is null || actual is null)
            {
                yield return Violation(rule, fact,
                    $"{fact.Kind} '{fact.Id}' 缺 {expectedField}/{actualField}（新鲜度不可判定）",
                    "both-present", $"{expectedField}={expected ?? "∅"}; {actualField}={actual ?? "∅"}");
                continue;
            }

            if (string.Equals(expected, actual, StringComparison.Ordinal)) continue;
            yield return Violation(rule, fact,
                $"{fact.Kind} '{fact.Id}' 指纹不一致（生成物陈旧）",
                expected, actual);
        }
    }

    // ── 辅助 ───────────────────────────────────────────────────────────

    /// <summary>事实种类是否已有该标识（覆盖率守卫的唯一实现）。</summary>
    private static bool HasKind(StaticFactSet facts, string kindName, string id)
        => Enum.TryParse<StaticFactKind>(kindName, ignoreCase: true, out var kind)
           && facts.Ids(kind).Contains(id);

    // ── report（事实 → 诊断投影）────────────────────────────────────────

    /// <summary>
    /// 参数：<c>field</c>（作为细节读出的字段名，可选；缺省用事实标识）、<c>text</c>（诊断文案前缀，可选）。
    /// <para>对作用种类的**每条**事实各报一条，不做对错判定 —— 「事实存在」即「需人类知晓」。
    /// 这是盲区可见化的唯一通道：抽取器抽不出的函数必须能在 CI 输出里出现，而不是只打在 stderr。</para>
    /// </summary>
    public static IEnumerable<StaticViolation> EvaluateReport(StaticFactSet facts, StaticRuleSpec rule)
    {
        var field = rule.Arg("field");
        var text = rule.Arg("text");
        var lead = text.Length == 0 ? "事实未被任何判据覆盖" : text;

        foreach (var fact in facts.All(rule.Scope))
        {
            var detail = field.Length == 0 ? fact.Id : fact.Field(field) ?? fact.Id;
            yield return Violation(rule, fact, $"{lead}：{detail}", fact.Id, "uncovered");
        }
    }

    private static StaticFactKind TargetKind(StaticRuleSpec rule)
    {
        var raw = Require(rule, "targetKind");
        if (!Enum.TryParse<StaticFactKind>(raw, ignoreCase: true, out var kind))
            throw new InvalidOperationException($"规则 '{rule.RuleId}' 的 targetKind='{raw}' 不是合法事实种类");
        return kind;
    }

    private static StaticFactKind KindOf(StaticRuleSpec rule, string name)
    {
        var raw = Require(rule, name);
        if (!Enum.TryParse<StaticFactKind>(raw, ignoreCase: true, out var kind))
            throw new InvalidOperationException($"规则 '{rule.RuleId}' 的 {name}='{raw}' 不是合法事实种类");
        return kind;
    }

    private static string Require(StaticRuleSpec rule, string name)
    {
        var value = rule.Arg(name);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"规则 '{rule.RuleId}' 的谓词 '{rule.Predicate}' 缺必填参数 '{name}'");
        return value;
    }

    private static int ParseBound(StaticRuleSpec rule, string name, int fallback)
        => int.TryParse(rule.Arg(name), out var value) ? value : fallback;

    private static string BoundText(int value)
        => value == int.MinValue || value == int.MaxValue ? "*" : value.ToString();

    private static StaticViolation Violation(
        StaticRuleSpec rule, StaticFact fact, string detail, string expected, string actual)
        => new(rule.RuleId, rule.Code, fact.Kind, fact.Id, fact.File, fact.Line, detail, expected, actual);
}
