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
/// <para>
/// 二进制兼容纪律：<see cref="Open(GatherPointCatalog, Func{string, GatherViewSpec}, string, string, object?, IReadOnlyCollection{string}?)"/>
/// 与 <see cref="Open(GatherViewSpec, IGatherModule, IReadOnlyCollection{string}?)"/> 的**参数表不得变化**
/// （可选参数是编译期语法，签名变了会让已烘焙的调用方在运行期 MissingMethodException）。
/// 带轨迹消费者的重载单列为 <see cref="OpenWithTrace"/>。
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
    public static GatherSession Open(
        GatherPointCatalog catalog,
        Func<string, GatherViewSpec> viewResolver,
        string pointId,
        string viewId,
        object? context,
        IReadOnlyCollection<string>? changedScopes = null)
        => OpenWithTrace(catalog, viewResolver, pointId, viewId, context, trace: null,
            changedScopes: changedScopes);

    /// <summary>按点目录打开会话并装配轨迹消费者（参数表与原 Open 分离，保二进制兼容）。</summary>
    /// <param name="catalog">聚拢点目录。</param>
    /// <param name="viewResolver">视图键 → effective 视图（不可用 ⇒ 抛）。</param>
    /// <param name="pointId">聚拢点身份。</param>
    /// <param name="viewId">视图键（须在该点 Views 内）。</param>
    /// <param name="context">宿主上下文（由点工厂解释）。</param>
    /// <param name="trace">阶段/need 轨迹消费者（null ⇒ 零观测开销）。</param>
    /// <param name="changedScopes">本拍变更作用域（null ⇒ 全量取数）。</param>
    public static GatherSession OpenWithTrace(
        GatherPointCatalog catalog,
        Func<string, GatherViewSpec> viewResolver,
        string pointId,
        string viewId,
        object? context,
        Action<GatherTraceEvent>? trace,
        IReadOnlyCollection<string>? changedScopes = null)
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
        IReadOnlyCollection<string>? changedScopes = null)
        => new(view, module, changedScopes);

    /// <summary>以已解析视图 + 模块打开会话并装配轨迹消费者（保二进制兼容的独立重载）。</summary>
    public static GatherSession OpenWithTrace(
        GatherViewSpec view,
        IGatherModule module,
        Action<GatherTraceEvent>? trace,
        IReadOnlyCollection<string>? changedScopes = null)
        => new(view, module, changedScopes, trace);

    /// <summary>
    /// 按点目录打开会话并装配轨迹消费者与跨会话复用策略（新增独立重载，不改既有参数表）。
    /// </summary>
    public static GatherSession OpenWithTraceAndReuse(
        GatherPointCatalog catalog,
        Func<string, GatherViewSpec> viewResolver,
        string pointId,
        string viewId,
        object? context,
        Action<GatherTraceEvent>? trace,
        IReadOnlyCollection<string>? changedScopes,
        GatherReusePolicy? reuse)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(viewResolver);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewId);

        var assembly = catalog.Assemble(pointId, viewResolver(viewId), context);
        return new GatherSession(assembly.View, assembly.Module, changedScopes, trace, reuse);
    }
}
