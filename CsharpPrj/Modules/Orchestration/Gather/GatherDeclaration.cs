#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Modules.Gather;

/// <summary>
/// 受控声明种类（**闭集**）：聚拢框架只承认这五类声明，任何"顺手实现"都必须先落成声明。
/// <para>Need=要什么 / Stage=阶段 / Produce=产出 / Function=取数函数 / Class=实现体。</para>
/// <para>纪律：<c>Variable</c> 已删除（声明了「框架持有变量」却无任何读取点 = 声明幻觉；状态由 Hub 自身持有）。</para>
/// </summary>
public enum GatherDeclKind
{
    Need,
    Stage,
    Produce,
    Function,
    Class,
}

/// <summary>
/// 一条受控声明（统一的声明事实载体）：<see cref="GatherDeclKind"/> 决定必填字段。
/// <para>约束（<see cref="GatherSchema"/>）：名字受控、Kind 必填字段齐备、同名同 Kind 禁重。</para>
/// <para>纪律：<c>cost</c> / <c>retention</c> 已删除（全链路无读取点，禁止只登记不生效的字段）。</para>
/// </summary>
public sealed record GatherDecl(
    GatherDeclKind Kind,
    string Name,
    string? Type = null,
    string? Location = null,
    string? Scope = null,
    string? Crit = null,
    string? Recompute = null,
    IReadOnlyList<string>? Deps = null,
    bool Reusable = false);

/// <summary>
/// 声明 Schema（**集中约束**）：函数签名 / 类接口 / 变量形态 / 命名 / 必填项 只在这一处定义。
/// <para>装配期由 <see cref="GatherRegistry.Build"/> 调用；门禁 <c>Check-GatherDecl</c> 复用同一口径。</para>
/// </summary>
public static class GatherSchema
{
    /// <summary>受控命名：小写起，只允许 <c>a-z0-9._-</c>（禁空格/中文/大写，防同一事实两种写法）。</summary>
    public const string NamePattern = "^[a-z][a-z0-9._-]*$";

    /// <summary>
    /// 频率档闭集（Iteration 设计 §6.5）：视图属性 <c>tier</c> 的唯一取值域。
    /// <para>语义：base = 骨架常开；template = 跨工作流复用；variant = 可门控关闭；instance = 运行期插入不登记。</para>
    /// </summary>
    public static readonly IReadOnlyList<string> TierValues = new[] { "base", "template", "variant", "instance" };

    /// <summary>频率档合法性判定（null / 未登记 ⇒ false）。</summary>
    public static bool IsValidTier(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier))
        {
            return false;
        }

        foreach (var value in TierValues)
        {
            if (string.Equals(value, tier, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>取数函数的**唯一签名**（宿主不得自定义其它形态）。</summary>
    public const string ProducerSignature = "Func<GatherNeedSpec,CancellationToken,Task<object?>>";

    /// <summary>实现体的**唯一接口**（loc 反转的绑定面）。</summary>
    public const string ModuleInterface = "IGatherModule";

    /// <summary>
    /// 产物 <c>kind</c> → 允许的载荷类型名（**出口类型判据**，T3 方案 A）。
    /// <para>比较载体 = 载荷运行时类型名及其基类链（纯字符串比较：Modules.Gather 不引用领域类型）。</para>
    /// <para>未登记的 kind ⇒ 不做类型判定；新增 kind 须同时登记本表。</para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> PayloadKinds =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["dom-region"] = new[] { "String" },
            ["node-batch"] = new[] { "CanonNodeBatch" },
            ["snapshot"] = new[] { "String", "Dictionary`2" },
            ["declaration"] = new[] { "String", "RenderDeclarations" },
            ["report"] = new[] { "String", "RenderArtifact" },
            ["ui-surface"] = new[] { "SurfaceGlassPlan", "SurfaceCompositionCapability" },
            ["carrier-artifact"] = new[] { "SurfaceTextureFrame", "RenderArtifact" },
            ["bitmap-frame"] = new[] { "SurfaceFrameSnapshot" },
            ["window-frame"] = new[] { "SurfaceFrameSnapshot" },
        };

    /// <summary>
    /// 载荷类型名解析报告（D11 守卫）：声明条目总数 / 可在给定程序集解析的条目数 / 未能解析的清单。
    /// <para>
    /// 为什么需要：<see cref="PayloadKinds"/> 以"类型简单名"为判据，<see cref="IsPayloadAllowed"/> 在
    /// 未登记 kind 时直接返回 true；若某类型被改名、或承载它的程序集未分发，判定会**静默失效**。
    /// 因此装配期必须显式解析并计数，未解析名必须进入告警/门禁，禁止静默跳过。
    /// </para>
    /// </summary>
    public sealed record PayloadTypeReport(int Declared, int Resolved, IReadOnlyList<string> Unresolved)
    {
        /// <summary>全部声明条目均可解析（= 守卫通过）。</summary>
        public bool IsFullyResolved => Unresolved.Count == 0;
    }

    /// <summary>
    /// 把 <see cref="PayloadKinds"/> 中声明的类型名解析到给定程序集，返回计数与未解析清单。
    /// <para>纯函数；不引用领域类型。仅按 <see cref="Type.Name"/> 比对（与 <see cref="IsPayloadAllowed"/> 同口径）。</para>
    /// </summary>
    public static PayloadTypeReport ResolvePayloadTypeNames(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);

        var loaded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            if (assembly is null)
            {
                continue;
            }

            foreach (var type in SafeGetTypes(assembly))
            {
                loaded.Add(type.Name);
            }
        }

        var declared = 0;
        var resolved = 0;
        var unresolved = new List<string>();
        foreach (var pair in PayloadKinds)
        {
            foreach (var name in pair.Value)
            {
                declared++;
                if (loaded.Contains(name))
                {
                    resolved++;
                }
                else
                {
                    unresolved.Add($"{pair.Key}:{name}");
                }
            }
        }

        return new PayloadTypeReport(declared, resolved, unresolved);
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(static type => type is not null)!;
        }
    }

    /// <summary>出口类型判据：载荷类型（含基类链）必须命中该 <paramref name="kind"/> 的登记集合。</summary>
    /// <param name="kind">产物 kind（须 ∈ <see cref="ProduceKinds"/>）。</param>
    /// <param name="payload">载荷（null ⇒ 不合格）。</param>
    public static bool IsPayloadAllowed(string kind, object? payload)
    {
        if (payload is null)
        {
            return false;
        }

        if (!PayloadKinds.TryGetValue(kind, out var allowed) || allowed.Length == 0)
        {
            return true;
        }

        for (var type = payload.GetType(); type is not null; type = type.BaseType)
        {
            foreach (var name in allowed)
            {
                if (string.Equals(type.Name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 产物语义类目的**闭集**（<c>kind</c>）：运行期不据此分派，但必须落在已知类目内，
    /// 否则声明面会积累"自造 kind"的死字段（B6：kind 必须发射为判断）。
    /// </summary>
    public static readonly string[] ProduceKinds =
    {
        "dom-region", "node-batch", "snapshot", "declaration", "report",
        "ui-surface", "carrier-artifact", "bitmap-frame", "window-frame",
    };

    private static readonly Regex NameRegex = new(NamePattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>受控命名判定（**单源**）：实现侧声明与视图声明数据共用同一判据（防两侧同错即通过）。</summary>
    public static bool IsValidName(string? name)
        => !string.IsNullOrWhiteSpace(name) && NameRegex.IsMatch(name);

    /// <summary>声明合格性（纯函数；空 = 合格）。</summary>
    public static IReadOnlyList<string> Validate(IEnumerable<GatherDecl> declarations)
    {
        var issues = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var decl in declarations)
        {
            if (!IsValidName(decl.Name))
            {
                issues.Add($"[D1] 声明名非法：'{decl.Name}'（须匹配 {NamePattern}）");
                continue;
            }

            var identity = $"{decl.Kind}:{decl.Name}";
            if (!seen.Add(identity))
            {
                issues.Add($"[D2] 声明重复：{identity}");
            }

            switch (decl.Kind)
            {
                case GatherDeclKind.Need:
                    if (string.IsNullOrWhiteSpace(decl.Location))
                    {
                        issues.Add($"[D3] Need '{decl.Name}' 缺 location（声明了需求却不说由哪个实现体提供）");
                    }

                    if (string.IsNullOrWhiteSpace(decl.Scope))
                    {
                        issues.Add($"[D3] Need '{decl.Name}' 缺 scope（复用键须含作用域）");
                    }

                    break;

                case GatherDeclKind.Stage:
                    if (decl.Deps is null)
                    {
                        issues.Add($"[D4] Stage '{decl.Name}' 缺 deps（顺序只能由依赖边表达）");
                    }

                    break;

                case GatherDeclKind.Produce:
                    if (decl.Crit is not ("micro" or "macro"))
                    {
                        issues.Add($"[D5] Produce '{decl.Name}' 的 crit='{decl.Crit}' 非法（∈ micro|macro）");
                    }

                    if (decl.Crit == "macro" && string.IsNullOrWhiteSpace(decl.Recompute))
                    {
                        issues.Add($"[D5] Produce '{decl.Name}' 为 crit:macro 但缺 recompute");
                    }

                    if (!ProduceKinds.Contains(decl.Type ?? string.Empty, StringComparer.Ordinal))
                    {
                        issues.Add(
                            $"[D10] Produce '{decl.Name}' 的 kind='{decl.Type}' 非法（∈ {string.Join("|", ProduceKinds)}）");
                    }

                    break;

                case GatherDeclKind.Function:
                    if (!string.IsNullOrWhiteSpace(decl.Type) &&
                        !string.Equals(decl.Type, ProducerSignature, StringComparison.Ordinal))
                    {
                        issues.Add($"[D6] Function '{decl.Name}' 签名非法：'{decl.Type}'（唯一允许 = {ProducerSignature}）");
                    }

                    if (string.IsNullOrWhiteSpace(decl.Location))
                    {
                        issues.Add($"[D6] Function '{decl.Name}' 缺 location（函数必须绑定到某 Need）");
                    }

                    break;

                case GatherDeclKind.Class:
                    if (!string.IsNullOrWhiteSpace(decl.Type) &&
                        !string.Equals(decl.Type, ModuleInterface, StringComparison.Ordinal))
                    {
                        issues.Add($"[D7] Class '{decl.Name}' 接口非法：'{decl.Type}'（唯一允许 = {ModuleInterface}）");
                    }

                    break;

                default:
                    issues.Add($"[D9] 未知声明种类：{decl.Kind}");
                    break;
            }
        }

        return issues;
    }
}
