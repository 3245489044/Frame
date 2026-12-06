#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using Modules.Gather;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint;
using Share.SurfacePaint.Materials;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>
/// 表面聚拢模块（产品无关）：提供六个中性域，producer 由装配期注入。
/// <para>域：surface-program / surface-selection / surface-map / surface-capabilities / surface-plan / surface-degradations。</para>
/// <para>本模块只产不用：计划不接渲染；未声明域（视图未要求）⇒ <see cref="GatherModuleBuilder.ProvideFor"/> 自动跳过。</para>
/// </summary>
public sealed class SurfaceGatherModule : IGatherModule, IGatherRoundAware
{
    private const string PlanRoundKey = "surface-gather/plan";

    private readonly GatherViewSpec _view;
    private readonly Func<SurfaceProgram?> _program;
    private readonly ISurfaceSelectionSource _selection;
    private readonly string _carrier;
    private readonly Func<IUiSurfaceDecisionSource?>? _decisions;
    private GatherRound? _round;

    /// <summary>构造聚拢模块。</summary>
    /// <param name="view">聚拢视图声明。</param>
    /// <param name="program">表面程序取值（未装配 ⇒ null）。</param>
    /// <param name="selection">选择源（装配期注入）。</param>
    /// <param name="carrier">载体 id（由产品视图映射）。</param>
    /// <param name="decisions">写出口决策源提供器（Card 计划；null ⇒ 产物不带决策）。</param>
    public SurfaceGatherModule(
        GatherViewSpec view,
        Func<SurfaceProgram?> program,
        ISurfaceSelectionSource selection,
        string carrier,
        Func<IUiSurfaceDecisionSource?>? decisions = null)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _program = program ?? throw new ArgumentNullException(nameof(program));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _carrier = carrier ?? string.Empty;
        _decisions = decisions;
    }

    /// <inheritdoc />
    public string Name => "surface-gather";

    /// <summary>本次装配的载体 id（诊断用）。</summary>
    public string Carrier => _carrier;

    /// <summary>
    /// 上一轮（阶段）`surface-plan` 的实际构建次数：正常恒为 1；&gt;1 表示轮内共享失效。
    /// <para>与帧路径的 <c>LastPlanBuilds</c> 同一口径（帧路径 vs 投影路径）。</para>
    /// </summary>
    public int LastPlanBuilds => _round?.BuildCountOf(PlanRoundKey) ?? 0;

    /// <inheritdoc />
    public void BeginRound(GatherRound round) => _round = round;

    /// <inheritdoc />
    public void Declare(GatherModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.FromView(_view);

        builder.ProvideFor(_view, "surface-program", (_, _) => Task.FromResult<object?>(_program()));
        builder.ProvideFor(_view, "surface-selection", (_, _) => Task.FromResult<object?>(Selection(_program())));
        builder.ProvideFor(_view, "surface-map", (_, _) => Task.FromResult<object?>(MapOf(_program())));
        builder.ProvideFor(_view, "surface-capabilities", (_, _) => Task.FromResult<object?>(CapabilitiesOf(_program())));
        builder.ProvideFor(_view, "surface-plan", (_, _) => Task.FromResult<object?>(PlanOf(_program())));
        builder.ProvideFor(_view, "surface-degradations", (_, _) => Task.FromResult<object?>(DegradationsOf(_program())));
    }

    private SurfaceSelection Selection(SurfaceProgram? program)
        => _selection.Select(_view.View, _carrier);

    /// <summary>
    /// 本轮唯一计划（**同阶段共享一次构建**）：轮内 <c>surface-plan</c> 与 <c>surface-degradations</c>
    /// 是同一切片源，只构建一次；无轮（自由装配/诊断）⇒ 显式构建，行为与改造前一致。
    /// </summary>
    private SurfacePlanBundle BundleOnce()
        => _round is null
            ? BuildBundle(_carrier, _view.View)
            : _round.GetOrBuild(PlanRoundKey, () => BuildBundle(_carrier, _view.View));

    /// <summary>
    /// 组装可被 Composer 直接消费的计划产物（**只新增，不改既有方法**）。
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">表面视图键（诊断用；产物覆盖程序内全部视图）。</param>
    public SurfacePlanBundle Bundle(string carrier, string view)
        => BuildBundle(carrier, view);

    private SurfacePlanBundle BuildBundle(string carrier, string view)
    {
        var program = _program();
        var effectiveCarrier = string.IsNullOrEmpty(carrier) ? _carrier : carrier;
        if (program is null || !program.IsDeclared)
        {
            return new SurfacePlanBundle(
                effectiveCarrier,
                string.Empty,
                new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal),
                Array.Empty<SurfaceIssue>());
        }

        var selection = _selection.Select(_view.View, effectiveCarrier);
        return SurfacePlanBuilder.Build(
            program,
            effectiveCarrier,
            selection,
            decisions: _decisions,
            inputFacts: SurfacePlanInputFacts.FromHostFacts(
                null,
                declarationFingerprint: program.Fingerprint,
                catalogRevision: SurfaceMaterialCatalog.Revision,
                pageRevision: PageColorSource.Revision));
    }

    private static CapabilityMatrix CapabilitiesOf(SurfaceProgram? program)
        => program is null || !program.IsDeclared
            ? CapabilityMatrix.Empty
            : program.Capabilities;

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> MapOf(SurfaceProgram? program)
    {
        var map = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (program is null || !program.IsDeclared) return map;

        foreach (var mapping in program.Mappings.Values)
        {
            var carrier = mapping.Carrier(_carrier);
            if (carrier is not null)
            {
                map[mapping.Id] = carrier;
            }
        }

        return map;
    }

    /// <summary>
    /// 解析计划：按**表面视图**（history/task/node…）逐一解析当前载体。
    /// <para>聚拢视图键（render-surface-html…）与表面视图键不是同一坐标；一个载体计划覆盖程序内全部表面视图。</para>
    /// </summary>
    private IReadOnlyDictionary<string, ResolvedSurface> PlanOf(SurfaceProgram? program)
        => program is null || !program.IsDeclared
            ? new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal)
            : BundleOnce().Views;

    private IReadOnlyList<ResolutionIssue> DegradationsOf(SurfaceProgram? program)
    {
        if (program is null || !program.IsDeclared)
        {
            return new[] { new ResolutionIssue("program-unavailable", "surface.generated.json 未装配") };
        }

        return BundleOnce().Degradations
            .Select(issue => new ResolutionIssue(issue.Code, issue.Detail))
            .GroupBy(issue => issue.Code + "|" + issue.Detail, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
    }
}
