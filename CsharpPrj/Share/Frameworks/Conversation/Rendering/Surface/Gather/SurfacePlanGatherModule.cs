#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Card.Contract.Plan;
using Modules.Gather;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint;
using Share.SurfacePaint.Materials;

namespace Share.Conversation.Rendering.Surface.Gather;

/// <summary>
/// 声明域聚拢模块（**材质/结构唯一来源**）：surface-program / surface-selection / surface-plan / surface-degradations。
/// <para>产物 = <see cref="SurfacePlanBundle"/>（可被 Composer 直接消费）；解析只在这里发生一次。</para>
/// <para>纪律：本模块只产不用；未声明域由 <c>ProvideFor</c> 自动跳过。</para>
/// </summary>
public sealed class SurfacePlanGatherModule : IGatherModule
{
    private readonly GatherViewSpec _view;
    private readonly Func<SurfaceProgram?> _program;
    private readonly ISurfaceSelectionSource _selection;
    private readonly string _carrier;
    private readonly SurfaceFrameContext _context;
    private readonly Func<IUiSurfaceDecisionSource?>? _decisions;

    /// <summary>构造模块。</summary>
    /// <param name="view">聚拢视图声明。</param>
    /// <param name="program">表面程序取值（未装配 ⇒ null）。</param>
    /// <param name="selection">选择源。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="context">帧作用域共享槽（写 Plan）。</param>
    /// <param name="decisions">写出口决策源提供器（Card 计划；null ⇒ 产物不带决策）。</param>
    public SurfacePlanGatherModule(
        GatherViewSpec view,
        Func<SurfaceProgram?> program,
        ISurfaceSelectionSource selection,
        string carrier,
        SurfaceFrameContext context,
        Func<IUiSurfaceDecisionSource?>? decisions = null)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _program = program ?? throw new ArgumentNullException(nameof(program));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _carrier = carrier ?? string.Empty;
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _decisions = decisions;
    }

    /// <inheritdoc />
    public string Name => "surface-plan-gather";

    /// <inheritdoc />
    public void Declare(GatherModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.FromView(_view);

        builder.ProvideFor(_view, "surface-program", (_, _) => Task.FromResult<object?>(_program()));
        builder.ProvideFor(_view, "surface-selection",
            (_, _) => Task.FromResult<object?>(_selection.Select(_view.View, _carrier)));
        builder.ProvideFor(_view, "surface-plan", (_, _) => Task.FromResult<object?>(Bundle()));
        builder.ProvideFor(_view, "surface-degradations", (_, _) => Task.FromResult<object?>(Degradations()));
    }

    /// <summary>组装本载体在全部表面视图上的解析结果（唯一来源）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">表面视图键（仅用于诊断；产物覆盖程序内全部视图）。</param>
    public SurfacePlanBundle Bundle(string carrier, string view)
        => Build(carrier);

    private SurfacePlanBundle Bundle()
        // 帧内一次构建：surface-plan / surface-degradations 是同一产物的两个切片，
        // 由帧作用域槽（SurfaceFrameContext，每拍 Reset）仲裁，provider 数量不再放大构建次数。
        => _context.PlanOnce(() => Build(_carrier));

    private SurfacePlanBundle Build(string carrier)
    {
        var program = _program();
        if (program is null || !program.IsDeclared)
        {
            return new SurfacePlanBundle(carrier, string.Empty, EmptyViews(), Array.Empty<SurfaceIssue>());
        }

        return SurfacePlanBuilder.Build(
            program,
            carrier,
            _selection.Select(_view.View, carrier),
            decisions: _decisions,
            inputFacts: SurfacePlanInputFacts.FromHostFacts(
                null,
                declarationFingerprint: program.Fingerprint,
                catalogRevision: SurfaceMaterialCatalog.Revision,
                pageRevision: PageColorSource.Revision));
    }

    /// <summary>降级账本切片：与 <c>surface-plan</c> **逐项同源**（同一次构建的同一实例）。</summary>
    private IReadOnlyList<SurfaceIssue> Degradations() => Bundle().Degradations;

    private static IReadOnlyDictionary<string, ResolvedSurface> EmptyViews()
        => new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal);
}
