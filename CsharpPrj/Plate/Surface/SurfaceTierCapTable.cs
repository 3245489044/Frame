#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// 轴上限表（**唯一轴上限换算数据源**）：声明 <c>tier_cap_&lt;family&gt;_&lt;variant&gt;</c> 的值 → 该轴序数。
/// <para>每个轴（画质 / 合成 / 背板）独立给出自己的上限；求值时由各光学项按声明的依赖读相关轴，
/// **不再把这些轴先合成一个全局档序再取 min**。</para>
/// <para>此前三处宿主（预算 / 合成 / 背板）各写一套 <c>0/2/4</c>、<c>4/3/2/1/0</c>、<c>0/2/3/3/4</c>；
/// 收口后只读本表，声明改一行三处同步。</para>
/// <para>未发布（Runtime 尚未装载声明）时回退 <see cref="LegacyOrder"/> 的<b>单点</b>缺省：
/// 缺省数值只存在本类一处，不再散落在各宿主；生产路径由 <c>SurfaceRuntime</c> 发布覆盖。</para>
/// </summary>
public sealed class SurfaceTierCapTable
{
    /// <summary>声明键前缀（值 = 档 id，如 <c>t2</c>）。</summary>
    public const string KeyPrefix = "tier_cap_";

    /// <summary>空表（只有 <see cref="LegacyOrder"/> 缺省，不伪造声明）。</summary>
    public static readonly SurfaceTierCapTable Empty = new(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));

    private readonly IReadOnlyDictionary<string, int> _orders;

    private SurfaceTierCapTable(IReadOnlyDictionary<string, int> orders) => _orders = orders;

    /// <summary>当前生效表（未发布 = <see cref="Empty"/>）。</summary>
    public static SurfaceTierCapTable Current { get; private set; } = Empty;

    /// <summary>发布声明派生的表（唯一写入口；null = 回到缺省）。</summary>
    /// <param name="table">表。</param>
    public static void Publish(SurfaceTierCapTable? table) => Current = table ?? Empty;

    /// <summary>回到缺省（卸载/测试隔离）。</summary>
    public static void Reset() => Current = Empty;

    /// <summary>全部已声明项（键 = 完整 settings 键，值 = 档序）。</summary>
    public IReadOnlyDictionary<string, int> Orders => _orders;

    /// <summary>从 settings 构建（只认 <c>tier_cap_*</c>；值解析失败 ⇒ 不登记，由缺省兜底）。</summary>
    /// <param name="settings">声明 settings。</param>
    public static SurfaceTierCapTable FromSettings(IReadOnlyDictionary<string, string>? settings)
    {
        var orders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (settings is null) return Empty;
        foreach (var pair in settings)
        {
            if (!pair.Key.StartsWith(KeyPrefix, StringComparison.Ordinal)) continue;
            var order = SurfaceTierCompat.OrderOfId(pair.Value);
            if (order >= 0) orders[pair.Key] = order;
        }

        return orders.Count == 0 ? Empty : new SurfaceTierCapTable(orders);
    }

    /// <summary>查 <c>tier_cap_&lt;family&gt;_&lt;variant&gt;</c>；未声明 ⇒ false。</summary>
    /// <param name="family">轴族（quality / composition / backdrop）。</param>
    /// <param name="variant">轴取值（小写词）。</param>
    /// <param name="order">档序。</param>
    public bool TryOrder(string family, string variant, out int order)
        => _orders.TryGetValue(KeyPrefix + family + "_" + variant, out order);

    /// <summary>查表；声明的值优先，未声明 ⇒ <see cref="LegacyOrder"/>；仍无 ⇒ -1（未达层）。</summary>
    /// <param name="family">轴族。</param>
    /// <param name="variant">轴取值。</param>
    public int OrderOr(string family, string variant)
        => TryOrder(family, variant, out var order) ? order : LegacyOrder(family, variant);

    /// <summary>画质档 → 档序（声明优先）。</summary>
    /// <param name="quality">画质档。</param>
    public int QualityOrder(SurfaceFrameQuality quality) => OrderOr("quality", VariantOf(quality));

    /// <summary>合成通道 → 档序（声明优先）。</summary>
    /// <param name="mode">合成通道。</param>
    public int CompositionOrder(SurfaceCompositionMode mode) => OrderOr("composition", VariantOf(mode));

    /// <summary>背板来源 → 档序（声明优先）。</summary>
    /// <param name="kind">来源种类。</param>
    public int BackdropOrder(SurfaceTextureKind kind) => OrderOr("backdrop", VariantOf(kind));

    /// <summary>
    /// 缺省档序（**全仓唯一缺省数值点**）：仅在声明未装载/未声明该轴时生效。
    /// <para>取值与迁移前各宿主硬编码一致（零行为漂移）；声明一旦声明该键即被覆盖。</para>
    /// </summary>
    /// <param name="family">轴族。</param>
    /// <param name="variant">轴取值。</param>
    public static int LegacyOrder(string family, string variant) => (family, variant) switch
    {
        ("quality", "minimal") => 0,
        ("quality", "balanced") => 2,
        ("quality", "full") => 4,
        ("composition", "none") => 0,
        ("composition", "layered") => 2,
        ("composition", "dwm") => 1,
        ("composition", "engine") => 4,
        ("composition", "direct") => 3,
        ("backdrop", "page") => 0,
        ("backdrop", "parent") => 2,
        ("backdrop", "screen") => 3,
        ("backdrop", "engine_texture") => 3,
        ("backdrop", "engine") => 4,
        _ => -1,
    };

    /// <summary>画质档 → 轴取值词。</summary>
    /// <param name="quality">画质档。</param>
    public static string VariantOf(SurfaceFrameQuality quality) => quality switch
    {
        SurfaceFrameQuality.Minimal => "minimal",
        SurfaceFrameQuality.Full => "full",
        _ => "balanced",
    };

    /// <summary>合成通道 → 轴取值词（<c>DirectComposition</c> 用 <c>direct</c>，声明缺项时按缺省）。</summary>
    /// <param name="mode">合成通道。</param>
    public static string VariantOf(SurfaceCompositionMode mode) => mode switch
    {
        SurfaceCompositionMode.WholeWindowDwm => "dwm",
        SurfaceCompositionMode.LayeredWindow => "layered",
        SurfaceCompositionMode.DirectComposition => "direct",
        SurfaceCompositionMode.EngineComposition => "engine",
        _ => "none",
    };

    /// <summary>背板来源 → 轴取值词（<c>EngineTexture</c> 无独立声明键 ⇒ 用 <c>engine_texture</c>，按缺省）。</summary>
    /// <param name="kind">来源种类。</param>
    public static string VariantOf(SurfaceTextureKind kind) => kind switch
    {
        SurfaceTextureKind.PageContent => "page",
        SurfaceTextureKind.ParentSnapshot => "parent",
        SurfaceTextureKind.ScreenCapture => "screen",
        SurfaceTextureKind.EngineTexture => "engine_texture",
        SurfaceTextureKind.EngineScene => "engine",
        _ => "none",
    };
}
