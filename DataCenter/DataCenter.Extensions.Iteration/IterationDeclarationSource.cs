using System.Text.RegularExpressions;
using DataCenter.Protocol.Dataflow;

namespace DataCenter.Extensions.Iteration;

/// <summary>
/// Iteration 声明源（<see cref="IDeclarationSource"/> 的 Iteration 实现）：把产品/层/边声明交出为 <see cref="DeclaredGraph"/>。
/// <para>纪律：只做形态映射（同输入同输出、无随机/时间），不判定图语义、不写存储。</para>
/// </summary>
public sealed class IterationDeclarationSource : IDeclarationSource
{
    /// <summary>源标识（诊断/门禁归因）。</summary>
    public const string SourceKey = "iteration.catalog";

    public string SourceId => SourceKey;

    public DeclaredGraph Declare() => IterationDeclarationGraph.Graph;
}

/// <summary>
/// Iteration 声明图（**唯一组装点**）+ 装配期四闸。
/// <para>
/// 四闸（设计 §4.7）：① 产品 Id 形态；② 出字段闭合（含边端点）；③ 幂等键无易变分量；
/// ④ 边端点 / 边族 / 断言闭合。另有层闭包（产品层 Id 必须已声明）。
/// </para>
/// </summary>
public static class IterationDeclarationGraph
{
    private static readonly Regex ProductIdPattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>幂等键分词（按非字母数字切分；判据载体是词元，不是子串）。</summary>
    private static readonly Regex KeyTokenSeparator = new(
        @"[^A-Za-z0-9]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>易变分量词元（时间戳 / 随机量 / 自增序 / 环境时间）：命中即判红。</summary>
    private static readonly string[] VolatileKeyTokens =
    {
        "timestamp", "time", "utc", "now", "epoch", "millis", "milliseconds",
        "random", "rand", "guid", "uuid", "createdat", "updatedat",
        "autoincrement", "autoincrementid", "rowid", "tick",
    };

    /// <summary>声明面允许的边族（设计 §4.4：只用四族）。</summary>
    private static readonly string[] AllowedEdgeKinds =
    {
        DataEdgeKinds.StructureOwns,
        DataEdgeKinds.ControlSequence,
        DataEdgeKinds.Derives,
        DataEdgeKinds.Aggregates,
    };

    /// <summary>唯一声明图（静态内容，构造一次）。</summary>
    public static DeclaredGraph Graph { get; } = new(
        IterationProductCatalog.Products,
        IterationProductCatalog.Levels,
        IterationEdgeCatalog.Edges);

    /// <summary>装配期校验（空 = 闭合；非空 = 必须阻断装配）。</summary>
    public static IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();
        var graph = Graph;

        ValidateProducts(graph, issues);
        ValidateLevels(graph, issues);
        ValidateEdges(graph, issues);

        return issues;
    }

    /// <summary>校验并 fail-fast（装配期调用；禁静默带病装载）。</summary>
    public static void RequireValid()
    {
        var issues = Validate();
        if (issues.Count > 0)
        {
            throw new InvalidOperationException(
                $"Iteration 声明图不合格（{IterationDeclarationSource.SourceKey}）：{string.Join("；", issues)}");
        }
    }

    private static void ValidateProducts(DeclaredGraph graph, List<string> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var product in graph.Products)
        {
            var id = product.ProductId ?? string.Empty;

            // ① 形态 + 唯一
            if (!ProductIdPattern.IsMatch(id))
            {
                issues.Add($"[P1] 产品 Id 非法：'{id}'");
            }

            if (!seen.Add(id))
            {
                issues.Add($"[P1] 产品 Id 重复：'{id}'");
            }

            // ② 出字段闭合（非空 / 无重名）
            var outNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in product.OutFields)
            {
                if (string.IsNullOrWhiteSpace(field.Name))
                {
                    issues.Add($"[P2] 产品 '{id}' 存在空出字段名");
                    continue;
                }

                if (!outNames.Add(field.Name))
                {
                    issues.Add($"[P2] 产品 '{id}' 出字段重复：'{field.Name}'");
                }
            }

            if (outNames.Count == 0)
            {
                issues.Add($"[P2] 产品 '{id}' 未声明出字段（对外承诺为空）");
            }

            // ③ 幂等键无易变分量
            var key = product.IdempotencyKey ?? string.Empty;
            if (string.IsNullOrWhiteSpace(key))
            {
                issues.Add($"[P3] 产品 '{id}' 未声明幂等键");
            }
            else
            {
                foreach (var part in key.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (part.Length == 0)
                    {
                        issues.Add($"[P3] 产品 '{id}' 幂等键存在空分量");
                        continue;
                    }

                    foreach (var token in KeyTokenSeparator.Split(part))
                    {
                        if (token.Length == 0)
                        {
                            continue;
                        }

                        foreach (var volatileToken in VolatileKeyTokens)
                        {
                            if (string.Equals(token, volatileToken, StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add($"[P3] 产品 '{id}' 幂等键含易变分量 '{volatileToken}'（表达式: {key}）");
                            }
                        }
                    }
                }
            }

            // 层闭包
            if (!IterationLevels.All.Contains(product.LevelId, StringComparer.Ordinal))
            {
                issues.Add($"[P5] 产品 '{id}' 引用未声明层 '{product.LevelId}'");
            }
        }
    }

    private static void ValidateLevels(DeclaredGraph graph, List<string> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var level in graph.Levels)
        {
            if (string.IsNullOrWhiteSpace(level.LevelId))
            {
                issues.Add("[L1] 存在空层 Id");
                continue;
            }

            if (!seen.Add(level.LevelId))
            {
                issues.Add($"[L1] 层 Id 重复：'{level.LevelId}'");
            }
        }
    }

    private static void ValidateEdges(DeclaredGraph graph, List<string> issues)
    {
        var products = new Dictionary<string, DataProductLike>(StringComparer.Ordinal);
        foreach (var product in graph.Products)
        {
            products[product.ProductId] = new DataProductLike(
                product.ProductId,
                product.OutFields.Select(field => field.Name).ToArray());
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var edge in graph.Edges)
        {
            var key = $"{edge.FromProductId}|{edge.EdgeKind}|{edge.ToProductId}";
            if (!seen.Add(key))
            {
                issues.Add($"[E1] 边重复：{key}");
            }

            if (!AllowedEdgeKinds.Contains(edge.EdgeKind, StringComparer.Ordinal))
            {
                issues.Add($"[E2] 边族非法：{key}（∈ {string.Join("|", AllowedEdgeKinds)}）");
            }

            if (edge.Assertion != DependencyAssertion.Declared)
            {
                issues.Add($"[E3] 声明面边断言必须为 declared：{key}（实际 {edge.Assertion}）");
            }

            if (!products.TryGetValue(edge.FromProductId, out var from))
            {
                issues.Add($"[E4] 边源端产品未声明：{key}");
                continue;
            }

            if (!products.TryGetValue(edge.ToProductId, out var to))
            {
                issues.Add($"[E4] 边目标产品未声明：{key}");
                continue;
            }

            foreach (var field in edge.FromFields)
            {
                if (!from.OutFieldNames.Contains(field, StringComparer.Ordinal))
                {
                    issues.Add($"[E5] 边源字段越界：{key} 的 '{field}' 不在源产品出字段中");
                }
            }

            foreach (var field in edge.ToFields)
            {
                if (!to.OutFieldNames.Contains(field, StringComparer.Ordinal))
                {
                    issues.Add($"[E5] 边目标字段越界：{key} 的 '{field}' 不在目标产品出字段中");
                }
            }
        }
    }

    /// <summary>校验用的产品视图（只取判据需要的两项，避免把 Protocol 记录带进判定路径）。</summary>
    private sealed record DataProductLike(string ProductId, IReadOnlyList<string> OutFieldNames);
}
