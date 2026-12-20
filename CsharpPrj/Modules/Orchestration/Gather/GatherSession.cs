#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Gather;

/// <summary>
/// 一次聚拢执行会话（**唯一执行期权威**）：持有 视图 + 模块 + 注册表 + Hub + 快照，
/// 让「装配一次、多阶段执行、出口写回」成为一条生命周期。
/// <para>
/// 背景：改造前装配/执行/写回散落在各调用点（每处各自 <c>Build</c> + <c>new GatherHub</c>），
/// 导致同一次渲染里 bootstrap / secondary 各自建装配、快照与出口面不共享。
/// </para>
/// <para>纪律：<see cref="GatherHub"/> 的构造与执行只允许经本类（门禁 GP-G 强制）。</para>
/// </summary>
public sealed class GatherSession
{
    private readonly GatherViewSpec _view;
    private readonly IReadOnlyCollection<string>? _changedScopes;
    private readonly IReadOnlyDictionary<string, GatherStageSpec> _stages;
    private readonly Action<GatherTraceEvent>? _trace;
    private readonly GatherReusePolicy? _reuse;
    private IGatherModule _module;
    private GatherRegistry _registry;
    private GatherHub _hub;

    /// <summary>由 <see cref="GatherHost"/> 装配（构造即做闭合与阶段图预检）。</summary>
    internal GatherSession(
        GatherViewSpec view,
        IGatherModule module,
        IReadOnlyCollection<string>? changedScopes,
        Action<GatherTraceEvent>? trace = null,
        GatherReusePolicy? reuse = null)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _changedScopes = changedScopes;
        _trace = trace;
        _reuse = reuse;

        _stages = BuildStageIndex(view);
        _registry = Bind(view, module);
        _hub = GatherHub.For(_registry, BeginRound, _trace, _reuse);
    }

    /// <summary>本次会话的 effective 视图声明。</summary>
    public GatherViewSpec View => _view;

    /// <summary>整视图执行（多阶段；阶段序 = deps 拓扑序）。</summary>
    public Task<IReadOnlyList<GatherStageResult>> RunAsync(CancellationToken ct)
        => RunAsync(_changedScopes, ct);

    /// <summary>整视图执行；<paramref name="changedScopes"/> 为 null ⇒ 全量取数（禁静默复用）。</summary>
    public Task<IReadOnlyList<GatherStageResult>> RunAsync(
        IReadOnlyCollection<string>? changedScopes,
        CancellationToken ct)
        => _hub.RunAsync(_view, changedScopes, ct);

    /// <summary>单阶段执行（两段式视图：按声明面 stage 名取段，禁按序号/名字猜）。</summary>
    public Task<GatherStageResult> StageAsync(string stageName, CancellationToken ct)
        => StageAsync(stageName, null, ct);

    /// <summary>
    /// 单阶段执行 + 重新绑定模块（同一会话内切换取数上下文，如 bootstrap → secondary）。
    /// <para>rebind 后重新 Declare 并重建注册表；上拍快照保留（其它域仍可复用），
    /// 但**本段 force 全量重取**——语义变更的 producer 不得命中旧快照。</para>
    /// </summary>
    public async Task<GatherStageResult> StageAsync(
        string stageName,
        Action<IGatherModule>? rebind,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageName);
        if (!_stages.TryGetValue(stageName, out var stage))
        {
            throw new GatherClosureViolationException(
                $"视图 '{_view.View}' 未声明阶段 '{stageName}'（已声明: {string.Join(",", _stages.Keys)}）");
        }

        if (rebind is not null)
        {
            rebind(_module);
            _registry = Bind(_view, _module);
            var rebound = GatherHub.For(_registry, BeginRound, _trace, _reuse);
            rebound.ImportSnapshotFrom(_hub);
            _hub = rebound;
        }

        // rebind 后快照可能属于旧 producer 语义 ⇒ 绕过本会话旧快照（G3）；
        // 但跨会话复用仍按 (Domain, Scope, Session, Revision) 键判定，上下文/版本未变时可命中。
        return await _hub
            .GatherAsync(stage, _view.Needs, _changedScopes, ct, bypassSnapshot: rebind is not null)
            .ConfigureAwait(false);
    }

    /// <summary>出口闭合（C-OUT）：未声明产物 ⇒ 抛。</summary>
    public GatherEmitTicket Emit(string produceName, object payload)
        => _hub.Emit(_view, produceName, payload);

    /// <summary>丢弃上拍快照（作用域切换 / 强制刷新）。</summary>
    public void Reset() => _hub.Reset();

    /// <summary>阶段开始：把本轮共享槽转发给需要「同阶段共享一次构建」的模块。</summary>
    private void BeginRound(GatherRound round)
    {
        if (_module is IGatherRoundAware aware) aware.BeginRound(round);
    }

    private static GatherRegistry Bind(GatherViewSpec view, IGatherModule module)
    {
        var registry = GatherRegistry.Build(new[] { module }, view);
        if (!registry.IsClosed)
        {
            throw new GatherClosureViolationException(
                $"聚拢未闭合（视图 '{view.View}' / 模块 '{module.Name}'）：{string.Join("；", registry.Issues)}");
        }

        return registry;
    }

    /// <summary>阶段图预检：缺 deps 顶点 / 成环 ⇒ 装配期即抛（不留到运行期半途）。</summary>
    private static IReadOnlyDictionary<string, GatherStageSpec> BuildStageIndex(GatherViewSpec view)
    {
        GatherHub.OrderStages(view);

        var index = new Dictionary<string, GatherStageSpec>(view.Stages.Count, StringComparer.Ordinal);
        foreach (var stage in view.Stages)
        {
            index[stage.Name] = stage;
        }

        return index;
    }
}
