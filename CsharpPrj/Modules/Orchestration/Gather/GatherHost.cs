#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Gather;

/// <summary>
/// 聚拢执行器入口（**唯一 open 面**）：把「点目录 → 视图 → 模块」与「会话生命周期」收口为一条路径。
/// <para>
/// 调用点只认 PointId + 视图键（或已解析的视图 + 模块）；装配/闭合/预检/Hub 构造全部在
/// <see cref="GatherSession"/> 内部完成，宿主不得自行 <c>GatherRegistry.Build</c> 或 <c>GatherHub.For</c>。
/// </para>
/// </summary>
public static class GatherHost
{
    /// <summary>按点目录解析视图并打开会话（装配失败 ⇒ <see cref="GatherClosureViolationException"/>）。</summary>
    /// <param name="catalog">聚拢点目录。</param>
    /// <param name="viewResolver">视图键 → effective 视图（不可用 ⇒ 抛）。</param>
    /// <param name="pointId">聚拢点身份。</param>
    /// <param name="viewId">视图键（须在该点 Views 内）。</param>
    /// <param name="context">宿主上下文（由点工厂解释）。</param>
    /// <param name="changedScopes">本拍变更作用域（null ⇒ 全量取数）。</param>
    /// <param name="trace">阶段/need 轨迹消费者（null ⇒ 零观测开销）。</param>
    public static GatherSession Open(
        GatherPointCatalog catalog,
        Func<string, GatherViewSpec> viewResolver,
        string pointId,
        string viewId,
        object? context,
        IReadOnlyCollection<string>? changedScopes = null,
        Action<GatherTraceEvent>? trace = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(viewResolver);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewId);

        var assembly = catalog.Assemble(pointId, viewResolver(viewId), context);
        return new GatherSession(assembly.View, assembly.Module, changedScopes, trace);
    }

    /// <summary>以已解析视图 + 模块打开会话（点目录已在调用方解析完毕时使用）。</summary>
    public static GatherSession Open(
        GatherViewSpec view,
        IGatherModule module,
        IReadOnlyCollection<string>? changedScopes = null,
        Action<GatherTraceEvent>? trace = null)
        => new(view, module, changedScopes, trace);
}
