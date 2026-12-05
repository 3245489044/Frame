using DataCenter.Protocol.Standards;

namespace DataCenter.Standards;

/// <summary>
/// 端口 → 产品符号 边提取（L3 关系层）：把 <c>impl</c> 声明面里出现的**目标类型 / 成员**抽成符号节点，
/// 使影响分析能回答「改这个产品符号 → 波及哪些端口」。
/// <para>
/// 单源纪律：只读标准目录（<see cref="IStandardCatalog.Ports"/> 与其 <c>PortImplStandard</c> 子模型），
/// **不另造实体表**；符号 id 为不透明字符串，仅 Ordinal 比较。零领域词汇、零磁盘写、零执行。
/// </para>
/// <para>
/// 覆盖声明面全部出现位：<c>target</c>·<c>method</c>；<c>deps[].new</c>/<c>.contract</c>/<c>.elementType</c>；
/// <c>calls[]</c>；<c>script</c> 步骤（<c>new</c>/<c>invoke</c>/<c>foreach</c>）；<c>deliver.capture</c>·<c>deliver.deferSteps</c>；
/// <c>scenarios.cases[*]</c>；取值来源内嵌 <c>construct</c>·<c>delegate</c>；表达式（含内联 <c>invoke</c>、<c>fold.step</c> 链、<c>concat</c> 段）；
/// 构造 <c>chain</c>（归属宿主类型）；<c>init</c>；<c>scopes[].invoke</c>·<c>save</c>·<c>open</c>·<c>close</c>·<c>files</c>。
/// </para>
/// </summary>
public static class StandardPortRelations
{
    /// <summary>端口 → 产品符号 边（端口键序 → 声明序；同键同符号去重）。</summary>
    public static IReadOnlyList<RelationEdge> PortSymbolEdges(IStandardCatalog catalog)
    {
        var edges = new List<RelationEdge>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var port in catalog.Ports)
        {
            if (port.Impl is not { } impl) continue;

            var from = StandardRelations.PortId(port.Key);
            var symbols = new List<string>();
            CollectImpl(impl, symbols);

            foreach (var symbol in symbols)
                if (seen.Add(from + "\u0000" + symbol))
                    edges.Add(new RelationEdge(from, StandardRelations.SymbolId(symbol), RelationKind.PortSymbol));
        }

        return edges;
    }

    // ── 声明面遍历（逐位收符号；声明序 = 出现序） ────────────────────────────

    private static void CollectImpl(PortImplStandard impl, List<string> symbols)
    {
        Member(symbols, impl.Target, impl.Method);

        // 类型 / 成员符号统一从 StandardNodeWalk 的唯一子节点投影收集；本方法不再另写 Step/Source/Expr 下钻树。
        StandardNodeWalk.Visit(impl, node =>
        {
            switch (node)
            {
                case { Dep: { } dep }:
                    Type(symbols, dep.New);
                    if (dep.Contract is { Length: > 0 } contract)
                        foreach (var name in contract.Split(
                                     '|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            Type(symbols, name);
                    break;

                case { Call: { } call }:
                    Member(symbols, call.Target, call.Method);
                    break;

                case { New: { } construct }:
                    Type(symbols, construct.Type);
                    // ChainStandard 不携带父构造类型，链方法边在此登记；链实参仍由统一遍历下钻。
                    foreach (var link in construct.Chain ?? []) Member(symbols, construct.Type, link.Method);
                    break;

                case { Invoke: { } invoke }:
                    Member(symbols, invoke.Target, invoke.Method);
                    break;

                case { Throw: { } raised }:
                    Type(symbols, raised.Type);
                    break;

                case { Save: { } save }:
                    Member(symbols, save.Type, save.Key);
                    break;

                case { Delegate: { } handler }:
                    Type(symbols, handler.Kind);
                    break;

                case { Source: { } source }:
                    Type(symbols, source.Type);
                    Type(symbols, source.ElementType);
                    break;
            }
        });
    }

    // ── 符号登记（空值跳过；声明序 = 出现序） ────────────────────────────────

    private static void Type(List<string> symbols, string? type)
    {
        if (type is { Length: > 0 }) symbols.Add(type);
    }

    private static void Member(List<string> symbols, string? type, string? member)
    {
        if (type is not { Length: > 0 }) return;

        symbols.Add(member is { Length: > 0 } name ? $"{type}.{name}" : type);
    }
}
