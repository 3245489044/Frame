using Plate.DslMethod;
using Share.LogicComposition.Conversion.Packs;
using Share.LogicComposition.Conversion.Validation;
using Usharp.Syntax;

namespace Usharp.Semantics;

/// <summary>
/// Usharp 领域包：把 Usharp 的身份（<c>usharp</c>）、诊断码段（<c>US</c>）、**facet provider 集**与闸A 规则集
/// 绑定为可注册单元（实现内核 <see cref="IDomainPack{TModel}"/> + Usharp <see cref="IUsharpDomainPack"/>）。
/// 规则执行序 = 声明序，与既有校验顺序逐字一致；facet provider 序 = 既有编译流序（保诊断归因序）。
/// </summary>
public sealed class UsharpDomainPack : IDomainPack<UsharpGateModel>, IUsharpGrammarPack, IUsharpPackCacheIdentity
{
    /// <summary>单例（规则集/facet 集无状态，可安全复用）。</summary>
    public static readonly UsharpDomainPack Instance = new();

    private static readonly IReadOnlyList<string> CodePrefixes = new[] { "US" };

    private static readonly IReadOnlyList<IGateRule<UsharpGateModel>> Rules = new IGateRule<UsharpGateModel>[]
    {
        new DeclarationIdentityGateRule(),
        new RefGateRule(),
        new MatrixGateRule(),
        new FlowGateRule(),
        new HierarchyGateRule(),
        new ProcessBindingGateRule(),
        new ProcessPlanGateRule(),
        new ConnectGateRule(),
        new CrossReferenceGateRule(),
        new ObsGateRule(),
        new DecisionGateRule(),
        new BindingDuplicateGateRule(),
        new DomainGateRule(),
        new GatherGateRule(),
        new KeySpaceGateRule(),
        new CommandGateRule(),
        new SegmentFieldGateRule(),
        new ReadModelGateRule(),
        new TableGateRule(),
        new RecordGateRule(),
        new RuleGateRule(),
        new ConfigGateRule(),
        new ConstGateRule(),
        new RelationGateRule(),
        new MountGateRule(),
        new ProductGateRule(),
        new KeyIdentityGateRule(),
        // 状态机声明面（[Machine]）：类型级定义 + 词元/迁移/步骤/实例字段判据（US1201–US1209）
        new MachineGateRule(),
        // 基础片段声明面（[Fragment]）：种类/端口/绑定/组合端口闭合（US1301–US1304）
        new FragmentGateRule(),
        // [Flow] 组合图：环检测 + 组件入口唯一（US1307/US1308）
        new FlowGraphGateRule(),
        // 事实内核声明面（[FactEntity]/[Carrier]/[Criterion]/[Scenario]）：载体/判据/场景闭合（US1401–US1411）
        new FactGateRule(),
    };

    /// <summary>默认 facet provider 集（序 = <see cref="UsharpUnitRegistry.Providers"/>，保既有诊断归因序与产物序）。</summary>
    private static readonly IReadOnlyList<IUsharpFacetProvider> Providers = UsharpUnitRegistry.Providers;

    private UsharpDomainPack()
    {
    }

    public string Id => "usharp";

    public string CacheKey => "usharp";

    public IReadOnlyList<string> DiagnosticCodePrefixes => CodePrefixes;

    public IReadOnlyList<IGateRule<UsharpGateModel>> GateRules => Rules;

    public IReadOnlyList<IUsharpFacetProvider> FacetProviders => Providers;

    /// <summary>
    /// 本包私有前缀（B1 暂为全量 35 条：核心结构 13 + 业务领域 22）。
    /// B2 拆分后降级为核心包（13 核心闸 + 核心 provider），领域前缀随各 <c>Usharp.Packs.*</c> 走。
    /// </summary>
    public IReadOnlyList<DslPrefixDef> Prefixes => UsharpPrefixes.OwnPrefixes;

    /// <summary>本包消费的符号种类（前缀声明序去重）。</summary>
    public IReadOnlyList<DslSymbolKind> Kinds =>
        Prefixes.Select(p => p.Kind).Distinct().ToArray();

    /// <summary>构造本包的闸A 执行器（规则集有序，产出诊断序稳定）。</summary>
    public GateEngine<UsharpGateModel> CreateEngine() => new GateEngine<UsharpGateModel>(Rules);
}
