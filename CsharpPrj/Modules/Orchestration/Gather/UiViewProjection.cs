#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Gather;

/// <summary>
/// 视图投影执行器（通用件，唯一实现）：装配 + 执行 + 出口写回的薄门面。
/// <para>本类为 <see cref="GatherSession"/> 的薄适配器（保留既有调用面，禁留第二套缓存/第二套取数语义）；
/// 执行期一切都交给会话：装配闭合、快照、阶段序、出口票据同一生命周期。</para>
/// </summary>
public sealed class UiViewProjection
{
    private GatherSession? _session;

    /// <summary>整视图执行（多阶段、按 deps 拓扑序）：声明面（<see cref="GatherViewSpec"/>）+ 模块 ↔ 实现双向对账（R9/R10）。</summary>
    public async Task<IReadOnlyList<GatherStageResult>> RunAsync(
        GatherViewSpec view,
        IGatherModule module,
        IReadOnlyCollection<string>? changedScopes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(module);

        var session = GatherHost.Open(view, module, changedScopes);
        _session = session;
        return await session.RunAsync(ct).ConfigureAwait(false);
    }

    /// <summary>出口闭合判定（C-OUT）：返回票据；未声明产物 ⇒ 抛。
    /// <para>出口面 = 最近一次装配的会话（与取数同一装配）；未装配 ⇒ 抛（禁回落到未绑定 Hub）。</para></summary>
    public GatherEmitTicket Emit(GatherViewSpec view, string produceName, object payload)
    {
        ArgumentNullException.ThrowIfNull(view);
        var session = _session
                      ?? throw new GatherClosureViolationException(
                          $"视图 '{view.View}' 未执行取数即请求写回（出口面必须与取数同一装配）");
        return session.Emit(produceName, payload);
    }

    /// <summary>丢弃上拍快照（作用域切换 / 强制刷新时调用）。</summary>
    public void Reset()
    {
        _session?.Reset();
        _session = null;
    }
}
