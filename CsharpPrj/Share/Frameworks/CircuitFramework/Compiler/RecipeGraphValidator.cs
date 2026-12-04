using Share.CircuitFramework.Projection;

namespace Share.CircuitFramework.Compiler;

/// <summary>
/// 装配配方产物图校验（声明层判据，线程非安全、装配期调用一次）：
/// <list type="bullet">
///   <item>产物身份 = <c>(NodeId, Port)</c>：同一步骤内 outport 重复 → Error；跨步骤同名合法（与运行时 <c>$node.port</c> 同构）；</item>
///   <item>Wire 源 <c>(FromNode, FromPort)</c> 必须由该节点声明产出 → 否则 Error（缺失产物）；</item>
///   <item>输入端口必须显式供给（Wire / Entry / Literal / 本步自产）→ 否则 Error（inport-unwired）。</item>
/// </list>
/// 与 <see cref="CircuitValidator"/> 分工：环 / 端口解析 / fan-in 由电路框架管；
/// 「产物身份 / 显式供给」是配方域 invariant。图校验器不感知声明序，只认显式供给；
/// 「最近前序生产者」的语义由 <c>RoundFlowSpecMapper</c> 生成 Wire 时负责（禁在 validator 猜）。
/// </summary>
public static class RecipeGraphValidator
{
    public static IReadOnlyList<string> Validate(CircuitRecipeSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var errors = new List<string>();

        // ① 产物身份 = (NodeId, Port)：同一步骤内重复 outport 非法；跨步骤同名合法。
        // 端口名统一 Trim 后比较：与加载期 WorkflowPortContracts / DC3 门禁同一归一（禁三处各写一套）。
        var producers = new Dictionary<(string Node, string Port), int>();
        for (var i = 0; i < spec.Steps.Count; i++)
        {
            var s = spec.Steps[i];
            var withinStep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawPort in s.OutPorts)
            {
                var p = (rawPort ?? string.Empty).Trim();
                if (p.Length == 0) continue;
                if (!withinStep.Add(p))
                    errors.Add($"duplicate-outport-within-step: {s.Id}.{p}（同一步骤的输出端口重复声明：产物必须唯一）");
                producers[(s.Id, p)] = i;
            }
        }

        // ② 缺失产物：Wire 源必须由指定节点产出（不再接受「任意步骤同名产出」的隐式供给）。
        foreach (var f in spec.Flows)
            if (!producers.ContainsKey((f.FromNode, (f.FromPort ?? string.Empty).Trim())))
                errors.Add($"wire-source-unproduced: {f.FromNode}.{f.FromPort} -> {f.ToNode}.{f.ToPort}（依赖产物无任何产出者）");

        // ③ 输入未供给：判据单一来源 = IsSupplied（区域判定端口 CFG-020 复用同一探针，禁第二份实现）
        foreach (var s in spec.Steps)
            foreach (var p in s.InPorts)
                if (!IsSupplied(spec, s.Id, p))
                    errors.Add($"inport-unwired: {s.Id}.{p}（无 Wire 进入、非入口绑定、非常量注入、非本步自产）");

        return errors;
    }

    /// <summary>
    /// 输入端口是否已供给 ——「缺失产物 / 输入未供给」判据的**单一来源**（配方域 ③ 与区域域 CFG-020 共用）：
    /// Wire 进入 ∨ 入口同名绑定 ∨ 常量注入 ∨ 本步自产（carry-over）。
    /// 不再接受「其它步骤隐式产出同名端口」：显式供给使「编译绿 ⇒ 图上依赖完整」可判、可复算。
    /// </summary>
    /// <param name="excludeSelfProducer">true = 不计**承载节点自产**（区域条件迭代的判定端口用严格口径：
    /// 判定值须来自上游/入口/常量；自产即等于把判定值接到自己的输出上、无外部事实来源）。</param>
    public static bool IsSupplied(CircuitRecipeSpec spec, string nodeId, string port, bool excludeSelfProducer = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var key = (port ?? string.Empty).Trim();

        if (spec.Flows.Any(f =>
                string.Equals(f.ToNode, nodeId, StringComparison.Ordinal)
                && string.Equals((f.ToPort ?? string.Empty).Trim(), key, StringComparison.Ordinal)))
            return true;

        if (spec.EntryPorts.Any(e => string.Equals((e ?? string.Empty).Trim(), key, StringComparison.Ordinal))) return true;

        if ((spec.Literals ?? Array.Empty<CircuitLiteralSpec>()).Any(l =>
                string.Equals(l.NodeId, nodeId, StringComparison.Ordinal)
                && string.Equals((l.Port ?? string.Empty).Trim(), key, StringComparison.Ordinal)))
            return true;

        if (excludeSelfProducer) return false;

        return spec.Steps.Any(s =>
            string.Equals(s.Id, nodeId, StringComparison.Ordinal)
            && s.OutPorts.Any(o => string.Equals((o ?? string.Empty).Trim(), key, StringComparison.Ordinal)));
    }

    /// <summary>是否无 Error 级问题。</summary>
    public static bool IsValid(CircuitRecipeSpec spec) => Validate(spec).Count == 0;
}
