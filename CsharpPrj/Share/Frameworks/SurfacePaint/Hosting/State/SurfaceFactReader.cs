#nullable enable

using System;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 宿主事实的**唯一寻址入口**：窗口源优先（含覆盖层），未装配回落进程级基础层；
/// 载体键读到空槽时**显式**回落默认键并给出可见原因码。
/// <para>为什么必须单点：同一帧曾出现「渲染器按载体键、聚拢按默认键、逐面表按视图键」三种寻址，
/// 数值相等只靠装配期把同一份声明写多键的巧合；任一键策略漂移都会让玻璃静默归零，
/// 且原因码仍是合法的 <c>glass-undeclared</c>。</para>
/// </summary>
public static class SurfaceFactReader
{
    /// <summary>默认键的宿主事实（不产生载体回落）。</summary>
    /// <param name="window">窗口级事实源（null ⇒ 进程级基础层）。</param>
    public static SurfaceHostFactsSnapshot Read(ISurfaceHostFactSource? window)
        => Read(window, SurfaceFactKey.Default, out _);

    /// <summary>指定键的宿主事实（不产生载体回落）。</summary>
    /// <param name="window">窗口级事实源（null ⇒ 进程级基础层）。</param>
    /// <param name="key">事实键。</param>
    public static SurfaceHostFactsSnapshot Read(ISurfaceHostFactSource? window, in SurfaceFactKey key)
        => Read(window, key, out _);

    /// <summary>指定键的宿主事实；载体键读不到 Composition 时显式回落默认键。</summary>
    /// <param name="window">窗口级事实源（null ⇒ 进程级基础层）。</param>
    /// <param name="key">事实键。</param>
    /// <param name="fallbackReason">
    /// 回落原因码（未回落 ⇒ null）：<c>facts-carrier-unresolved:&lt;carrier&gt;</c>。
    /// <para>回退必须可见：读到空槽会让玻璃归零，而选层原因码仍是合法的 <c>glass-undeclared</c>。</para>
    /// </param>
    public static SurfaceHostFactsSnapshot Read(
        ISurfaceHostFactSource? window, in SurfaceFactKey key, out string? fallbackReason)
    {
        var facts = ReadCore(window, key);
        fallbackReason = null;
        if (key.IsDefault) return facts;
        if (facts.LayerOf(SurfaceHostFactField.Composition) != SurfaceHostFactLayer.Undeclared) return facts;

        // 载体别名/未登记：显式回落到默认键，并把回落写成可见降级。
        facts = ReadCore(window, SurfaceFactKey.Default);
        fallbackReason = "facts-carrier-unresolved:" + key.Carrier;
        return facts;
    }

    private static SurfaceHostFactsSnapshot ReadCore(ISurfaceHostFactSource? window, in SurfaceFactKey key)
        => window is null
            ? SurfaceHostFacts.CurrentFor(key)
            : window.CurrentFor(key.Carrier, key.View);
}
