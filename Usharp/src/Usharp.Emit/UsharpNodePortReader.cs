using Plate.DslMethod.Model;
using Plate.DslMethod.Schema;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>
/// 一个 <c>[Node]</c> 声明的可执行体规格：<c>fn=</c> 解析出的函数名 + <c>inports/outports</c> 端口键
/// （端口键序 = 声明序，即 <c>RoundStep.ParameterKeys/ResultKeys</c> 的键序）。
/// <para><b>收集式输入端口</b>（<c>NodeExecutionKeys.CollectNodePorts</c>，形如 <c>nodes.*</c>）在 <see cref="InputPorts"/> 中
/// **原样保留**：它不是具名键，而是「本作用域全部节点输出源键整包入参」的保留标记 —— 语义在运行期由
/// <c>NodeStepExecutionService.ResolveInputsAsync</c> 展开；本读取器不做任何改写/过滤（声明面即真源）。</para>
/// </summary>
public sealed record UsharpNodeSpec(
    string Name,
    string FuncName,
    IReadOnlyList<string> InputPorts,
    IReadOnlyList<string> OutputPorts,
    string SourceFile,
    int LineNumber,
    string? Kind = null,
    string? Skill = null,
    string? Llm = null,
    string? DeclaredFn = null,
    string? Executor = null)
{
    /// <summary>显式可空端口（<c>nullable=</c>）：允许显式 null，不改变 outports 语法。</summary>
    public IReadOnlyList<string> NullablePorts { get; init; } = Array.Empty<string>();

    /// <summary>条件产出端口（<c>conditional=</c>）：允许缺席（未触发 = 合法）。</summary>
    public IReadOnlyList<string> ConditionalPorts { get; init; } = Array.Empty<string>();

    /// <summary>效果类（<c>effect=</c>）：纯读取；未声明 ⇒ null（不推断）。校验由 Iteration 装配面负责。</summary>
    public string? Effect { get; init; }

    /// <summary>幂等模式（<c>idempotent=</c>）：纯读取；未声明 ⇒ null。</summary>
    public string? Idempotent { get; init; }

    /// <summary>频率档（<c>tier=</c>）：纯读取；未声明 ⇒ null。</summary>
    public string? Tier { get; init; }

    /// <summary>
    /// 具名入参来源（<c>in=&lt;入参&gt;:&lt;来源&gt;,…</c>；来源 ∈ <c>caller</c> / <c>upstream</c> / 视图 need 名）。
    /// <para>键 = 声明面原样入参名（**不做归一**：与 <c>inports</c> / 数据空间键同形，避免运行期错配）；
    /// 缺省空表 = 未声明来源（运行期不据此取视图数据）。</para>
    /// </summary>
    public IReadOnlyDictionary<string, string> InputSources { get; init; }
        = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>必填端口（<c>required=</c>）：绑定前须实际注入（机读步骤契约；缺省空 = 无约束）。</summary>
    public IReadOnlyList<string> RequiredPorts { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 上下文槽位原文（<c>context=port:scope:command:role:format[:key]</c>，逗号分隔）。
    /// <para>框架只承载声明文本；Agent 内核在绑定阶段解析并按声明供给/编码。</para>
    /// </summary>
    public IReadOnlyList<string> ContextSlots { get; init; } = Array.Empty<string>();

    /// <summary>结果适配器名（<c>result_adapter=</c>）：函数返回值归一；缺省 null = 不归一。</summary>
    public string? ResultAdapter { get; init; }

    /// <summary>决策适配器名（<c>decision_adapter=</c>）：域决策词映射；缺省 null = 不映射。</summary>
    public string? DecisionAdapter { get; init; }

    /// <summary>错误映射（<c>error_map=</c>）：函数错误键 → 框架错误码；缺省空。</summary>
    public IReadOnlyDictionary<string, string> ErrorMap { get; init; }
        = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// <c>[Node]</c> 可执行体读取器：端口经既有 <see cref="ResourceNodeType.ParsePorts"/> 解析（单一口径），
/// 函数名取 <c>fn=</c> 字段（未声明时回退节点名 —— 节点名即可执行体登记键）。
/// </summary>
public static class UsharpNodePortReader
{
    /// <summary>读取全部 <c>[Node]</c> 声明（重复节点号保留首个，与闸A 的「声明即登记」一致）。</summary>
    public static IReadOnlyDictionary<string, UsharpNodeSpec> Read(UsharpDeclarationIndex declarations)
        => Read(declarations, sourceFile: null);

    /// <summary>
    /// 读取 <c>[Node]</c> 声明，可限定**来源文件**（<paramref name="sourceFile"/> 为 null ⇒ 全量，等价无参重载）。
    /// <para>文件作用域用于 <c>[Flow]</c> 步骤解析的**同文件优先**语义：消除「跨文件同名 <c>[Node]</c> 静默首胜」
    /// 造成的步骤 → 可执行体错配（例如会话阶段名与区域阶段名同名）。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, UsharpNodeSpec> Read(
        UsharpDeclarationIndex declarations, string? sourceFile)
    {
        ArgumentNullException.ThrowIfNull(declarations);

        var map = new Dictionary<string, UsharpNodeSpec>(StringComparer.Ordinal);
        foreach (var decl in declarations.Nodes)
        {
            if (string.IsNullOrWhiteSpace(decl.Name)) continue;
            if (sourceFile is not null && !string.Equals(decl.SourceFile, sourceFile, StringComparison.Ordinal)) continue;

            var fn = decl.Field("fn");
            // kind=（T8）：FuncCall 分类声明（internal/external/composition）；未声明 ⇒ null（默认 internal 语义，零回归）。
            var kind = decl.Field("kind");
            // skill=/llm=（执行体归属三态）：引用 [Skill] / [LLMDecl] 名；与 fn= 互斥完备（闸A US7802）。
            var skill = decl.Field("skill");
            var llm = decl.Field("llm");
            // executor=（执行单元）：折叠引擎执行端名；与 fn=（注册函数名）分属两套命名空间。
            var executor = decl.Field("executor");
            // Iteration 三属性：effect= / idempotent= / tier=（纯读取，校验在装配面单点）。
            var effect = decl.Field("effect");
            var idempotent = decl.Field("idempotent");
            var tier = decl.Field("tier");
            var outports = ResourceNodeType.ParsePorts(decl.Field("outports")).Keys.ToList();
            var spec = new UsharpNodeSpec(
                decl.Name,
                string.IsNullOrWhiteSpace(fn) ? decl.Name : fn.Trim(),
                ResourceNodeType.ParsePorts(decl.Field("inports")).Keys.ToList(),
                outports,
                decl.SourceFile,
                decl.LineNumber,
                string.IsNullOrWhiteSpace(kind) ? null : kind.Trim(),
                string.IsNullOrWhiteSpace(skill) ? null : skill.Trim(),
                string.IsNullOrWhiteSpace(llm) ? null : llm.Trim(),
                // 显式 fn=（**未声明 ⇒ null**）——「缺省 FuncName=节点名」不是声明，禁据此判为执行体归属。
                string.IsNullOrWhiteSpace(fn) ? null : fn.Trim(),
                string.IsNullOrWhiteSpace(executor) ? null : executor.Trim())
            {
                NullablePorts = ParsePortNames(decl.Field("nullable")),
                ConditionalPorts = ParsePortNames(decl.Field("conditional")),
                Effect = string.IsNullOrWhiteSpace(effect) ? null : effect.Trim(),
                Idempotent = string.IsNullOrWhiteSpace(idempotent) ? null : idempotent.Trim(),
                Tier = string.IsNullOrWhiteSpace(tier) ? null : tier.Trim(),
                InputSources = ParseInputSources(decl.Field(UsharpLanguage.FieldInBindings)),
                RequiredPorts = ParsePortNames(decl.Field(UsharpLanguage.FieldRequiredPorts)),
                ContextSlots = ParsePortNames(decl.Field(UsharpLanguage.FieldContext)),
                ResultAdapter = NullIfBlank(decl.Field(UsharpLanguage.FieldResultAdapter)),
                DecisionAdapter = NullIfBlank(decl.Field(UsharpLanguage.FieldDecisionAdapter)),
                ErrorMap = ParseErrorMap(decl.Field(UsharpLanguage.FieldErrorMap)),
            };
            map.TryAdd(decl.Name, spec);
        }
        return map;
    }

    /// <summary>解析具名入参来源（<c>入参:来源</c> 逗号分隔；形状不合法项静默跳过，由闸A/门禁判红）。</summary>
    private static IReadOnlyDictionary<string, string> ParseInputSources(string? field)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(field)) return map;

        foreach (var pair in field.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = pair.IndexOf(':');
            if (colon <= 0 || colon >= pair.Length - 1) continue;
            var key = pair[..colon].Trim();
            var source = pair[(colon + 1)..].Trim();
            if (key.Length == 0 || source.Length == 0) continue;
            map[key] = source;
        }

        return map;
    }

    /// <summary>空/空白 ⇒ null（未声明与声明空串同义）。</summary>
    private static string? NullIfBlank(string? field)
        => string.IsNullOrWhiteSpace(field) ? null : field.Trim();

    /// <summary>解析错误映射（<c>错误键=框架码</c>，逗号分隔；形状不合法项跳过，由闸A判红）。</summary>
    private static IReadOnlyDictionary<string, string> ParseErrorMap(string? field)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(field)) return map;

        foreach (var pair in field.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0 || eq >= pair.Length - 1) continue;
            var key = pair[..eq].Trim();
            var code = pair[(eq + 1)..].Trim();
            if (key.Length == 0 || code.Length == 0) continue;
            map[key] = code;
        }
        return map;
    }

    /// <summary>解析能力端口列表（逗号分隔；不去重写 outports，能力字段独立）。</summary>
    private static IReadOnlyList<string> ParsePortNames(string? field)
        => string.IsNullOrWhiteSpace(field)
            ? Array.Empty<string>()
            : field.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(static p => p.Length > 0)
                .ToArray();
}
