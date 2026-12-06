using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>
/// 表面状态的结构化作用域：窗口 × 声明视图 × 载体。
/// <para><see cref="WindowId"/> 与 <see cref="ViewKey"/> 为 null 时分别表示进程基线和窗口/进程基线；
/// 不使用控件名，也不把未知视图伪装成具体视图。</para>
/// </summary>
public sealed record SurfaceScopeId
{
    public SurfaceScopeId(string? windowId, string? viewKey, string carrierId)
    {
        if (string.IsNullOrWhiteSpace(carrierId))
        {
            throw new ArgumentException("载体标识不能为空。", nameof(carrierId));
        }

        WindowId = NormalizeOptional(windowId);
        ViewKey = NormalizeOptional(viewKey);
        CarrierId = carrierId.Trim();
    }

    /// <summary>窗口标识；null = 进程级基线。</summary>
    public string? WindowId { get; }

    /// <summary>声明视图键；null = 基线/聚合，不代表某个具体视图。</summary>
    public string? ViewKey { get; }

    /// <summary>声明载体标识。</summary>
    public string CarrierId { get; }

    /// <summary>是否为精确视图作用域。</summary>
    public bool IsViewSpecific => ViewKey is not null;

    /// <summary>是否为进程级基线。</summary>
    public bool IsProcessBaseline => WindowId is null;

    public static SurfaceScopeId Process(string carrierId) => new(null, null, carrierId);

    public static SurfaceScopeId Window(string windowId, string carrierId) => new(windowId, null, carrierId);

    public SurfaceScopeId ForView(string viewKey) => new(WindowId, viewKey, CarrierId);

    public SurfaceScopeId ForWindowBaseline() => new(WindowId, null, CarrierId);

    public SurfaceScopeId ForProcessBaseline() => new(null, null, CarrierId);

    /// <summary>
    /// 从精确视图到进程基线的确定性查找顺序；重复层级只出现一次。
    /// 窗口基线不会跨窗口回落，未知视图不得借用另一视图的决策。
    /// </summary>
    public IReadOnlyList<SurfaceScopeId> GetFallbackChain()
    {
        var chain = new List<SurfaceScopeId>(3);

        if (ViewKey is not null && WindowId is not null)
        {
            chain.Add(this);
            chain.Add(ForWindowBaseline());
        }
        else if (ViewKey is not null)
        {
            chain.Add(this);
        }
        else if (WindowId is not null)
        {
            chain.Add(this);
        }

        var process = ForProcessBaseline();
        if (chain.Count == 0 || !chain[^1].Equals(process))
        {
            chain.Add(process);
        }

        return chain;
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
