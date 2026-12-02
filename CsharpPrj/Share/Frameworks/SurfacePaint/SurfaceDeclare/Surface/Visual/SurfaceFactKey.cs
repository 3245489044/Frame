#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 宿主事实的键（**唯一编码**）：载体 × 视图。
/// <para>空值归一、默认键判定与「同一份声明写哪些键」的展开规则都只在本类型实现一次；
/// 基础层与窗口覆盖层的字典都以本类型为键，禁止再用裸字符串拼键。</para>
/// </summary>
/// <param name="Carrier">载体 id（空 = 默认载体）。</param>
/// <param name="View">视图 / 窗口键（空 = 默认视图）。</param>
public readonly record struct SurfaceFactKey(string Carrier, string View)
{
    /// <summary>兼容默认键（未区分载体/视图）。</summary>
    public static SurfaceFactKey Default { get; } = new(SurfaceHostFacts.DefaultCarrier, SurfaceHostFacts.DefaultView);

    /// <summary>是否默认键（不再有“默认键的另一种等价写法”）。</summary>
    public bool IsDefault
        => string.Equals(Carrier, SurfaceHostFacts.DefaultCarrier, StringComparison.Ordinal)
           && string.Equals(View, SurfaceHostFacts.DefaultView, StringComparison.Ordinal);

    /// <summary>
    /// 载体别名归一（**唯一实现**）：登记表命中的别名 ⇒ 登记载体 id；未登记 ⇒ 原样，空 ⇒ 默认载体。
    /// <para>为什么必须在键上归一：`html_page` / `webview2` 共用 `html` 的声明槽，
    /// 读侧按别名寻址会读到空槽，回落默认键又会串到另一个载体（比读空更危险）。</para>
    /// </summary>
    public SurfaceFactKey Canonical()
        => new(SurfaceCarrierRegistry.CanonicalCarrier(Carrier), View);

    /// <summary>规范化构造（<c>null</c> ⇒ 默认值；唯一空值归一实现）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图键。</param>
    public static SurfaceFactKey Of(string? carrier, string? view)
        => new(carrier ?? SurfaceHostFacts.DefaultCarrier, view ?? SurfaceHostFacts.DefaultView);

    /// <summary>
    /// 同一份声明应写入的键（**唯一展开规则**）：默认键恒写；载体非默认时另写载体键。
    /// <para>存在的理由：帧侧按默认键读、载体侧按载体键读，两条读面必须落在同一份声明上；
    /// 展开规则若分散到装配/采集两侧，任一处的去重或空值判断漂移都会让玻璃静默归零。</para>
    /// </summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图键。</param>
    public static IEnumerable<SurfaceFactKey> Expanded(string? carrier, string? view)
    {
        yield return Of(SurfaceHostFacts.DefaultCarrier, view);
        var canonical = Of(carrier, view).Canonical();
        if (!canonical.IsDefault)
        {
            yield return canonical;
        }
    }

    /// <summary>诊断词形（不参与存储/比较）。</summary>
    public override string ToString()
        => (Carrier.Length == 0 ? "-" : Carrier) + "/" + (View.Length == 0 ? "-" : View);
}
