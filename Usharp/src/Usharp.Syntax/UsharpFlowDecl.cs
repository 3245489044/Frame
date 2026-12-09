using Plate.DslMethod;
using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>流的一步：节点键 + 可选子链引用（<c>~ subflow</c> ⇒ 工作流连接链的唯一语法）+ 可选发射绑定（<c>emit=k1,k2</c>）。</summary>
public sealed record UsharpFlowStep(string Key, string? SubFlow)
{
    /// <summary>本步发射的事件分类（<c>emit=</c> 缺省 → 空表 = 不发射）。</summary>
    public IReadOnlyList<string> Emits { get; init; } = Array.Empty<string>();

    /// <summary>步骤所在原始续行行号（0 = 未提供；诊断回退声明头）。</summary>
    public int LineNumber { get; init; }

    public static UsharpFlowStep? Parse(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return null;
        if (UsharpLanguage.HasStepMarker(text))
            text = text[UsharpLanguage.StepMarker.Length..].TrimStart(':', '=', ' ', '\t');

        // 发射绑定须先于 `~` 剥离：否则 `step k emit=a,b ~ Sub` 的 emit 段会被吞进子流名。
        var emits = ExtractEmits(ref text);

        string? sub = null;
        var tilde = text.IndexOf(UsharpLanguage.SubFlowMarker);
        if (tilde >= 0)
        {
            sub = text[(tilde + 1)..].Trim();
            text = text[..tilde].Trim();
            if (sub.Length == 0) sub = null;
        }
        return text.Length == 0 ? null : new UsharpFlowStep(text, sub) { Emits = emits };
    }

    /// <summary>从步骤行剥离 <c>emit=&lt;k1,k2&gt;</c>（值止于空白或 <c>~</c>），返回事件分类表。</summary>
    private static IReadOnlyList<string> ExtractEmits(ref string text)
    {
        var marker = UsharpLanguage.FieldEmit + "=";
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return Array.Empty<string>();

        var after = text[(at + marker.Length)..];
        var end = after.Length;
        for (var i = 0; i < after.Length; i++)
            if (char.IsWhiteSpace(after[i]) || after[i] == UsharpLanguage.SubFlowMarker) { end = i; break; }

        var value = after[..end];
        text = (text[..at] + after[end..]).Trim();

        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

/// <summary>
/// 链间连接声明的一条：<c>connects=&lt;UpstreamFlowId&gt;:&lt;EdgeType&gt;</c>（**方向即语义**：上游流号在前）。
/// <para>与 <see cref="UsharpContainmentDecl"/> 语义分离：此处的第一分量是**上游流号**（不是空间号），
/// 二者共用书写形状但不共用类型，避免一词双义。</para>
/// </summary>
public sealed record UsharpConnectDecl(string UpstreamFlowId, string EdgeType)
{
    /// <summary>解析 <c>&lt;上游流号&gt;:&lt;边类型&gt;</c> 列表（<c>;</c> 分段；形状校验留给闸A）。</summary>
    public static IReadOnlyList<UsharpConnectDecl> ParseList(string? field)
    {
        var items = new List<UsharpConnectDecl>();
        foreach (var segment in UsharpLanguage.SplitSegments(field))
        {
            var (upstream, edgeType) = UsharpLanguage.SplitPair(segment);
            items.Add(new UsharpConnectDecl(upstream, edgeType));
        }
        return items;
    }
}

/// <summary>[Flow] Name: over=&lt;SpaceId&gt; 的语法视图（链 / 工作流 = 以链为节点的图）。</summary>
public sealed record UsharpFlowDecl(
    string FlowId,
    string? OverSpaceId,
    string? SuccessCriterion,
    IReadOnlyList<UsharpFlowStep> Steps,
    string SourceFile,
    int LineNumber)
{
    /// <summary>
    /// 层处理器绑定（<c>process=&lt;ProcessId&gt;</c>；空 = 未绑定）——本流即该层的处理代数。
    /// **加法式 init 属性**（不改位置参数）；与 <c>[Matrix] process=</c> 共域，一层恰一个声明者（多者 → US1011）。
    /// </summary>
    public string? ProcessId { get; init; }

    /// <summary>
    /// 处理编排方向原文（<c>order=</c>；缺省 null = <c>bottom_up</c>）。
    /// **加法式 init 属性**；取值合法性/回退由 <c>UsharpPlanFields</c>（单一实现）裁决，闸A 对未知值报 US1018。
    /// </summary>
    public string? Order { get; init; }

    /// <summary>展开止层（<c>stop=&lt;LevelId&gt;</c>；null = 按 schema 展开到底）。</summary>
    public string? StopSpaceId { get; init; }

    /// <summary>
    /// <c>budget=</c> 字段原文（缺省 = null；**在场但非法** = 非空串）。
    /// 解析与合法性判定**唯一实现** = <c>UsharpPlanFields.TryBudget</c>（Syntax 层不再另存解析结果，
    /// 避免「null 的两种含义」被反推）。
    /// </summary>
    public string? BudgetRaw { get; init; }

    /// <summary>
    /// 链间连接（<c>connects=&lt;上游流号&gt;:&lt;边类型&gt;</c>；**方向即语义**：上游在前）——
    /// 补齐「块间连接」既有能力的前端声明面（连接算法仍归 WorkFlowMethod，不新增第二执行路径）。
    /// </summary>
    public IReadOnlyList<UsharpConnectDecl> Connects { get; init; } = Array.Empty<UsharpConnectDecl>();

    /// <summary>
    /// 必填提示词端口（<c>required_prompt_ports=system,l1,l2</c>；**加法式 init 属性**）——
    /// 声明面唯一来源；缺省空 ⇒ 执行体底线生效（不关闭前置）。
    /// </summary>
    public IReadOnlyList<string> RequiredPromptPorts { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 上下文视图绑定（<c>view=&lt;viewKey&gt;</c>；缺省 null = 未绑定）。
    /// **加法式 init 属性**：绑定真源仍在声明面，运行期是否取数由宿主开关裁决（默认关，零回归）。
    /// </summary>
    public string? ViewId { get; init; }

    /// <summary>
    /// 外部入参面（<c>input=a,b,c</c>；**加法式 init 属性**）——流程输入契约的唯一声明位置。
    /// <para>
    /// 语义：这些键由**调用方/上层流程**提供，不要求在本流内有上游节点产出。
    /// 缺省空 ⇒ 本流的每个 inport 都必须由上游产出或由端口词表提供（静态判据据此裁决）。
    /// </para>
    /// </summary>
    public IReadOnlyList<string> Inputs { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 外部出参面（<c>output=x,y</c>；**加法式 init 属性**）——本流对外交付的键。
    /// <para>作为子流被引用时，这些键并入上游流程的"已产出"集合（否则父流会误报缺来源）。</para>
    /// </summary>
    public IReadOnlyList<string> Outputs { get; init; } = Array.Empty<string>();

    /// <summary>无法解析为步骤的非空续行（原文 + 原始行号；注释/空行不算坏行）。</summary>
    public IReadOnlyList<UsharpLineIssue> UnparsedLineIssues { get; init; } = Array.Empty<UsharpLineIssue>();

    /// <summary>坏续行原文兼容视图。</summary>
    public IReadOnlyList<string> UnparsedLines
        => UnparsedLineIssues.Select(i => i.Text).ToList();

    public static UsharpFlowDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.FlowPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        var steps = new List<UsharpFlowStep>();
        var unparsed = new List<UsharpLineIssue>();
        foreach (var (text, lineNumber) in UsharpRowScanner.Scan(d))
        {
            var step = UsharpFlowStep.Parse(text);
            if (step is not null) steps.Add(step with { LineNumber = lineNumber });
            else unparsed.Add(new UsharpLineIssue(text, lineNumber));
        }
        var over = UsharpFieldReader.Field(d, UsharpLanguage.FieldOver);
        var success = UsharpFieldReader.Field(d, UsharpLanguage.FieldSuccess);
        var process = d.HasField(UsharpLanguage.FieldProcess)
            ? UsharpFieldReader.Field(d, UsharpLanguage.FieldProcess).Trim()
            : null;
        var order = d.HasField(UsharpLanguage.FieldOrder)
            ? UsharpFieldReader.Field(d, UsharpLanguage.FieldOrder).Trim()
            : null;
        var stop = d.HasField(UsharpLanguage.FieldStop)
            ? UsharpFieldReader.Field(d, UsharpLanguage.FieldStop).Trim()
            : null;
        var budgetRaw = d.HasField(UsharpLanguage.FieldBudget)
            ? UsharpFieldReader.Field(d, UsharpLanguage.FieldBudget).Trim()
            : null;
        var view = d.HasField(UsharpLanguage.FieldView)
            ? UsharpFieldReader.Field(d, UsharpLanguage.FieldView).Trim()
            : null;

        return new UsharpFlowDecl(d.Name,
            string.IsNullOrWhiteSpace(over) ? null : over.Trim(),
            string.IsNullOrWhiteSpace(success) ? null : success.Trim(),
            steps, d.SourceFile, d.LineNumber)
        {
            ProcessId = process,
            Order = string.IsNullOrWhiteSpace(order) ? null : order,
            StopSpaceId = string.IsNullOrWhiteSpace(stop) ? null : stop,
            BudgetRaw = string.IsNullOrWhiteSpace(budgetRaw) ? null : budgetRaw,
            ViewId = string.IsNullOrWhiteSpace(view) ? null : view,
            Connects = UsharpConnectDecl.ParseList(UsharpFieldReader.Field(d, UsharpLanguage.FieldConnects)),
            RequiredPromptPorts = d.HasField(UsharpLanguage.FieldRequiredPromptPorts)
                ? UsharpFieldReader.Field(d, UsharpLanguage.FieldRequiredPromptPorts)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>(),
            Inputs = d.HasField(UsharpLanguage.FieldFlowInput)
                ? UsharpFieldReader.Field(d, UsharpLanguage.FieldFlowInput)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>(),
            Outputs = d.HasField(UsharpLanguage.FieldFlowOutput)
                ? UsharpFieldReader.Field(d, UsharpLanguage.FieldFlowOutput)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>(),
            UnparsedLineIssues = unparsed,
        };
    }
}

/// <summary>[Ref] Name: &lt;SpaceId&gt;:&lt;Key&gt; 的语法视图（带空间归属的引用 = 引用图的一条边）。</summary>
public sealed record UsharpRefDecl(
    string Name,
    string SpaceId,
    string Key,
    string? Source,
    string? Target,
    string? Intent,
    string? Edge,
    string SourceFile,
    int LineNumber)
{
    /// <summary>
    /// 作用域归属（<c>scope=&lt;ScopeKey&gt;</c>；**加法式 init 属性**）——白名单 = <c>[Obs] kind=scope</c>
    /// 的既有声明面（零新语法）；未声明值 → US1014。<c>HasField</c> 区分「缺省」与「在场」。
    /// </summary>
    public string? Scope { get; init; }

    public static UsharpRefDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.RefPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var space = UsharpFieldReader.Field(d, UsharpLanguage.FieldSpace);
        var key = UsharpFieldReader.Field(d, UsharpLanguage.FieldKey);

        // 简写形态：`[Ref] Name: <SpaceId>:<Key>`（body 内含冒号）
        if (string.IsNullOrWhiteSpace(space) || string.IsNullOrWhiteSpace(key))
        {
            var body = d.Body?.Trim() ?? "";
            var colon = body.IndexOf(':');
            if (colon > 0)
            {
                if (string.IsNullOrWhiteSpace(space)) space = body[..colon];
                if (string.IsNullOrWhiteSpace(key)) key = body[(colon + 1)..];
            }
        }

        return new UsharpRefDecl(
            d.Name, (space ?? "").Trim(), (key ?? "").Trim(),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FieldSrc)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FieldTgt)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FieldIntent)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FieldEdge)),
            d.SourceFile, d.LineNumber)
        {
            Scope = d.HasField(UsharpLanguage.FieldScope) ? UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FieldScope)) : null,
        };
    }
}

/// <summary>把 DslDocument 投影为 Usharp 四类语法声明（按 <see cref="DslSymbolKind"/> 分派）。</summary>
public static class UsharpSyntaxProjector
{
    public static IReadOnlyList<UsharpSpaceDecl> Spaces(DslDocument doc)
        => Project<UsharpSpaceDecl>(doc, DslSymbolKind.Space);

    public static IReadOnlyList<UsharpMatrixDecl> Matrices(DslDocument doc)
        => Project<UsharpMatrixDecl>(doc, DslSymbolKind.Matrix);

    public static IReadOnlyList<UsharpFlowDecl> Flows(DslDocument doc)
        => Project<UsharpFlowDecl>(doc, DslSymbolKind.Flow);

    public static IReadOnlyList<UsharpRefDecl> Refs(DslDocument doc)
        => Project<UsharpRefDecl>(doc, DslSymbolKind.Ref);

    /// <summary><c>[Machine]</c> 状态机声明（类型级定义；实例状态不进声明）。</summary>
    public static IReadOnlyList<UsharpMachineDecl> Machines(DslDocument doc)
        => Project<UsharpMachineDecl>(doc, DslSymbolKind.Machine);

    /// <summary><c>[Fragment]</c> 基础片段声明（node/task/history/turn 的可组合声明单元）。</summary>
    public static IReadOnlyList<UsharpFragmentDecl> Fragments(DslDocument doc)
        => Project<UsharpFragmentDecl>(doc, DslSymbolKind.Fragment);

    /// <summary><c>[Obs]</c> 观测声明（作用域 / 实体 / 事件；第五语言单元）。</summary>
    public static IReadOnlyList<UsharpObsDecl> Obs(DslDocument doc)
        => Project<UsharpObsDecl>(doc, DslSymbolKind.Obs);

    /// <summary><c>[Branch]</c> 分支声明（R3 声明式控制流）。</summary>
    public static IReadOnlyList<UsharpBranchDecl> Branches(DslDocument doc)
        => Project<UsharpBranchDecl>(doc, DslSymbolKind.Branch);

    /// <summary><c>[Switch]</c> 多路分派声明（R3）。</summary>
    public static IReadOnlyList<UsharpSwitchDecl> Switches(DslDocument doc)
        => Project<UsharpSwitchDecl>(doc, DslSymbolKind.Switch);

    /// <summary><c>[Call]</c> 调用声明（R3）。</summary>
    public static IReadOnlyList<UsharpCallDecl> Calls(DslDocument doc)
        => Project<UsharpCallDecl>(doc, DslSymbolKind.Call);

    /// <summary><c>[Region]</c> 区域声明（R3+：父层单节点 + 子计划迭代）。</summary>
    public static IReadOnlyList<UsharpRegionDecl> Regions(DslDocument doc)
        => Project<UsharpRegionDecl>(doc, DslSymbolKind.Region);

    /// <summary><c>[When]</c> 受控边声明（R3+：judge 判真后边激活）。</summary>
    public static IReadOnlyList<UsharpWhenDecl> Whens(DslDocument doc)
        => Project<UsharpWhenDecl>(doc, DslSymbolKind.When);

    /// <summary><c>[Guard]</c> 受护作用域声明（R3+：失败吞并继续）。</summary>
    public static IReadOnlyList<UsharpGuardDecl> Guards(DslDocument doc)
        => Project<UsharpGuardDecl>(doc, DslSymbolKind.Guard);

    /// <summary><c>[Domain]</c> 域定义声明（节点域定义面：identity / placements / selections / retentions；U1）。</summary>
    public static IReadOnlyList<UsharpDomainDecl> Domains(DslDocument doc)
        => Project<UsharpDomainDecl>(doc, DslSymbolKind.Domain);

    /// <summary><c>[Gather]</c> 聚拢声明（收集端口枚举：族 / 塑形词表；U2）。</summary>
    public static IReadOnlyList<UsharpGatherDecl> Gathers(DslDocument doc)
        => Project<UsharpGatherDecl>(doc, DslSymbolKind.Gather);

    /// <summary><c>[NameSpace]</c> 表命名空间声明（数据层：族 → 物理名前缀的唯一派生面）。</summary>
    public static IReadOnlyList<UsharpNameSpaceDecl> NameSpaces(DslDocument doc)
        => Project<UsharpNameSpaceDecl>(doc, DslSymbolKind.NameSpace);

    /// <summary><c>[Table]</c> 表结构声明（数据层：让数据库表由声明派生）。</summary>
    public static IReadOnlyList<UsharpTableDecl> Tables(DslDocument doc)
        => Project<UsharpTableDecl>(doc, DslSymbolKind.Table);

    /// <summary><c>[Record]</c> 记录载荷声明（数据层：行/文档的 USharp 化载体）。</summary>
    public static IReadOnlyList<UsharpRecordDecl> Records(DslDocument doc)
        => Project<UsharpRecordDecl>(doc, DslSymbolKind.Record);

    /// <summary><c>[Config]</c> 配置声明（配置面：让配置项由声明派生）。</summary>
    public static IReadOnlyList<UsharpConfigDecl> Configs(DslDocument doc)
        => Project<UsharpConfigDecl>(doc, DslSymbolKind.Config);

    /// <summary><c>[Rule]</c> 规则声明（规则面：条件 → 动作）。</summary>
    public static IReadOnlyList<UsharpRuleDecl> Rules(DslDocument doc)
        => Project<UsharpRuleDecl>(doc, DslSymbolKind.Rule);

    /// <summary><c>[Const]</c> 成员级声明（C# 类型成员：名 + 值 + 类型身份）。</summary>
    public static IReadOnlyList<UsharpConstDecl> Consts(DslDocument doc)
        => Project<UsharpConstDecl>(doc, DslSymbolKind.Const);

    /// <summary><c>[KeySpace]</c> 键空间声明（键族/面/轴/端口/策略/回退链）。</summary>
    public static IReadOnlyList<UsharpKeySpaceDecl> KeySpaces(DslDocument doc)
        => Project<UsharpKeySpaceDecl>(doc, DslSymbolKind.KeySpace);

    /// <summary><c>[Command]</c> 连接点命令声明（action/op 路由 + 键配方）。</summary>
    public static IReadOnlyList<UsharpCommandDecl> Commands(DslDocument doc)
        => Project<UsharpCommandDecl>(doc, DslSymbolKind.Command);

    /// <summary><c>[ReadModel]</c> 读模型声明（模型 id → 源键/版本源/投影器/参数名表）。</summary>
    public static IReadOnlyList<UsharpReadModelDecl> ReadModels(DslDocument doc)
        => Project<UsharpReadModelDecl>(doc, DslSymbolKind.ReadModel);

    /// <summary><c>[Product]</c> 产品声明（产品键 → 层/角色/字段契约/幂等键）。</summary>
    public static IReadOnlyList<UsharpProductDecl> Products(DslDocument doc)
        => Project<UsharpProductDecl>(doc, DslSymbolKind.Product);

    /// <summary><c>[Face]</c> 面声明（面键 → 产品引用 + owner/channel 白名单）。</summary>
    public static IReadOnlyList<UsharpFaceDecl> Faces(DslDocument doc)
        => Project<UsharpFaceDecl>(doc, DslSymbolKind.Face);

    /// <summary><c>[Relation]</c> 关系操作声明（唯一写入口 operation）。</summary>
    public static IReadOnlyList<UsharpRelationDecl> Relations(DslDocument doc)
        => Project<UsharpRelationDecl>(doc, DslSymbolKind.Relation);

    /// <summary><c>[Invariant]</c> 关系不变量声明（单父 / 无环 / M:N / 端点存在）。</summary>
    public static IReadOnlyList<UsharpInvariantDecl> Invariants(DslDocument doc)
        => Project<UsharpInvariantDecl>(doc, DslSymbolKind.Invariant);

    /// <summary><c>[Derive]</c> 派生成员集声明（from → via 有序边链 → to）。</summary>
    public static IReadOnlyList<UsharpDeriveDecl> Derivations(DslDocument doc)
        => Project<UsharpDeriveDecl>(doc, DslSymbolKind.Derive);

    /// <summary><c>[Mount]</c> 挂载绑定声明（MountId → relation + trigger/stage/…）。</summary>
    public static IReadOnlyList<UsharpMountDecl> Mounts(DslDocument doc)
        => Project<UsharpMountDecl>(doc, DslSymbolKind.Mount);

    /// <summary><c>[FactEntity]</c> 可物化实体声明（载体集合的归属者）。</summary>
    public static IReadOnlyList<UsharpFactEntityDecl> FactEntities(DslDocument doc)
        => Project<UsharpFactEntityDecl>(doc, DslSymbolKind.FactEntity);

    /// <summary><c>[Carrier]</c> 实体载体声明（required/derived/optional + probe/repair）。</summary>
    public static IReadOnlyList<UsharpCarrierDecl> Carriers(DslDocument doc)
        => Project<UsharpCarrierDecl>(doc, DslSymbolKind.Carrier);

    /// <summary><c>[Criterion]</c> 判据声明（载体 + 期望 + 未知分支）。</summary>
    public static IReadOnlyList<UsharpCriterionDecl> Criteria(DslDocument doc)
        => Project<UsharpCriterionDecl>(doc, DslSymbolKind.Criterion);

    /// <summary><c>[Scenario]</c> 场景声明（判据集 + 复算 + 唯一根因）。</summary>
    public static IReadOnlyList<UsharpScenarioDecl> Scenarios(DslDocument doc)
        => Project<UsharpScenarioDecl>(doc, DslSymbolKind.Scenario);

    /// <summary>
    /// 声明种类 → 投影器的**单一注册表**：新增声明只在此登记一行，
    /// 禁再在各方法里散落「kind + From」二元组（SingleImplementation）。
    /// 投影器可返回 null（名字缺失 / 前缀不符），由 <see cref="Project{T}"/> 统一去空。
    /// </summary>
    private static readonly IReadOnlyDictionary<DslSymbolKind, Func<DslDeclaration, object?>> Projectors =
        new Dictionary<DslSymbolKind, Func<DslDeclaration, object?>>
        {
            [DslSymbolKind.Space] = d => UsharpSpaceDecl.From(d),
            [DslSymbolKind.Matrix] = d => UsharpMatrixDecl.From(d),
            [DslSymbolKind.Flow] = d => UsharpFlowDecl.From(d),
            [DslSymbolKind.Ref] = d => UsharpRefDecl.From(d),
            [DslSymbolKind.Machine] = d => UsharpMachineDecl.From(d),
            [DslSymbolKind.Fragment] = d => UsharpFragmentDecl.From(d),
            [DslSymbolKind.Obs] = d => UsharpObsDecl.From(d),
            [DslSymbolKind.Branch] = d => UsharpBranchDecl.From(d),
            [DslSymbolKind.Switch] = d => UsharpSwitchDecl.From(d),
            [DslSymbolKind.Call] = d => UsharpCallDecl.From(d),
            [DslSymbolKind.Region] = d => UsharpRegionDecl.From(d),
            [DslSymbolKind.When] = d => UsharpWhenDecl.From(d),
            [DslSymbolKind.Guard] = d => UsharpGuardDecl.From(d),
            [DslSymbolKind.Domain] = d => UsharpDomainDecl.From(d),
            [DslSymbolKind.Gather] = d => UsharpGatherDecl.From(d),
            [DslSymbolKind.NameSpace] = d => UsharpNameSpaceDecl.From(d),
            [DslSymbolKind.Table] = d => UsharpTableDecl.From(d),
            [DslSymbolKind.Record] = d => UsharpRecordDecl.From(d),
            [DslSymbolKind.Config] = d => UsharpConfigDecl.From(d),
            [DslSymbolKind.Rule] = d => UsharpRuleDecl.From(d),
            [DslSymbolKind.Const] = d => UsharpConstDecl.From(d),
            [DslSymbolKind.KeySpace] = d => UsharpKeySpaceDecl.From(d),
            [DslSymbolKind.Command] = d => UsharpCommandDecl.From(d),
            [DslSymbolKind.ReadModel] = d => UsharpReadModelDecl.From(d),
            [DslSymbolKind.Product] = d => UsharpProductDecl.From(d),
            [DslSymbolKind.Face] = d => UsharpFaceDecl.From(d),
            [DslSymbolKind.Relation] = d => UsharpRelationDecl.From(d),
            [DslSymbolKind.Invariant] = d => UsharpInvariantDecl.From(d),
            [DslSymbolKind.Derive] = d => UsharpDeriveDecl.FromDeclaration(d),
            [DslSymbolKind.Mount] = d => UsharpMountDecl.From(d),
            [DslSymbolKind.FactEntity] = d => UsharpFactEntityDecl.From(d),
            [DslSymbolKind.Carrier] = d => UsharpCarrierDecl.From(d),
            [DslSymbolKind.Criterion] = d => UsharpCriterionDecl.From(d),
            [DslSymbolKind.Scenario] = d => UsharpScenarioDecl.From(d),
        };

    /// <summary>统一投影：按 <see cref="DslSymbolKind"/> 过滤 → 注册表投影 → 去空/去错型（D9：消除 34 处样板）。</summary>
    private static IReadOnlyList<T> Project<T>(DslDocument doc, DslSymbolKind kind)
        where T : class
    {
        if (!Projectors.TryGetValue(kind, out var from)) return Array.Empty<T>();

        return doc.Declarations
            .Where(d => d.Kind == kind)
            .Select(from)
            .OfType<T>()
            .ToList();
    }
}
