#nullable enable

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Share.SurfacePaint.Carrier;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>视口解析来源（迁移期双读的结构事实）。</summary>
public enum SurfaceViewportResolutionSource
{
    /// <summary>窗口作用域命中（含该窗口显式 Unavailable：不得跨窗借用）。</summary>
    WindowScoped,

    /// <summary>无窗口作用域 ⇒ 回落到进程级 <see cref="SurfaceViewportRegistry"/>（迁移期兜底）。</summary>
    LegacyProcess,
}

/// <summary>一次视口解析结果：值 + 来源（来源参与判定，不只作日志）。</summary>
/// <param name="Viewport">视口快照（永不为 null；不可用由 HasValue/Reason 表达）。</param>
/// <param name="Source">命中来源。</param>
public readonly record struct SurfaceViewportResolution(
    SurfaceViewportState Viewport,
    SurfaceViewportResolutionSource Source)
{
    /// <summary>是否命中窗口作用域。</summary>
    public bool IsWindowScoped => Source == SurfaceViewportResolutionSource.WindowScoped;
}

/// <summary>
/// 窗口作用域注册表（<see cref="WindowSurfaceKey.WindowId"/> 命名空间）。
/// <para>多窗口各注册一份，读取按窗口 id 解析，不再共用进程级单值。
/// 已注册窗口的 Unavailable 是**窗口事实**，解析恒命中该窗口，不回落进程级（防跨窗串值）。</para>
/// <para>迁移纪律：未注册窗口回落到进程级并计入 <see cref="LegacyFallbacks"/>，
/// 供迁移期观测；注册表只由窗口宿主写入，读取方只读。</para>
/// </summary>
public static class WindowSurfaceScopeRegistry
{
    private static readonly ConcurrentDictionary<string, IWindowSurfaceScope> Scopes =
        new(StringComparer.Ordinal);

    private static long _windowScopedResolutions;
    private static long _legacyFallbacks;
    private static long _missingWindowScopes;

    /// <summary>当前已注册的窗口数（诊断）。</summary>
    public static int Count => Scopes.Count;

    /// <summary>窗口作用域命中次数（诊断）。</summary>
    public static long WindowScopedResolutions => Interlocked.Read(ref _windowScopedResolutions);

    /// <summary>回落进程级次数（迁移期指标；趋 0 才可删除兜底）。</summary>
    public static long LegacyFallbacks => Interlocked.Read(ref _legacyFallbacks);

    /// <summary>带窗口 id 但未注册的解析次数（诊断；与「无窗口 id」区分）。</summary>
    public static long MissingWindowScopes => Interlocked.Read(ref _missingWindowScopes);

    /// <summary>注册（同 id 重复注册 = 新宿主接管该窗口，整值替换）。</summary>
    /// <param name="scope">窗口作用域（id 由 <see cref="IWindowSurfaceScope.Key"/> 取得）。</param>
    public static void Register(IWindowSurfaceScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var windowId = scope.Key.WindowId;
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        Scopes[windowId] = scope;
    }

    /// <summary>注销窗口作用域（窗口关闭/宿主卸载）。</summary>
    /// <param name="windowId">窗口唯一 id。</param>
    /// <returns>是否确有注册项被移除。</returns>
    public static bool Unregister(string? windowId)
        => !string.IsNullOrWhiteSpace(windowId) && Scopes.TryRemove(windowId, out _);

    /// <summary>按窗口 id 取作用域（只读）。</summary>
    /// <param name="windowId">窗口唯一 id。</param>
    /// <param name="scope">命中的作用域。</param>
    public static bool TryGet(string? windowId, [NotNullWhen(true)] out IWindowSurfaceScope? scope)
    {
        if (!string.IsNullOrWhiteSpace(windowId) && Scopes.TryGetValue(windowId, out var found))
        {
            scope = found;
            return true;
        }

        scope = null;
        return false;
    }

    /// <summary>
    /// 解析视口：窗口级优先；仅「没有该窗口作用域」才回落进程级并记账。
    /// </summary>
    /// <param name="windowId">窗口唯一 id（空 ⇒ 直接走进程级兜底）。</param>
    public static SurfaceViewportResolution Resolve(string? windowId)
    {
        if (TryGet(windowId, out var scope))
        {
            Interlocked.Increment(ref _windowScopedResolutions);
            return new SurfaceViewportResolution(scope.Viewport, SurfaceViewportResolutionSource.WindowScoped);
        }

        Interlocked.Increment(ref _legacyFallbacks);
        if (!string.IsNullOrWhiteSpace(windowId)) Interlocked.Increment(ref _missingWindowScopes);
        return new SurfaceViewportResolution(
            SurfaceViewportRegistry.Current, SurfaceViewportResolutionSource.LegacyProcess);
    }
}
