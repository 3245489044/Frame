#nullable enable

namespace UiBackend;

/// <summary>宿主合成通道（决定真玻璃的可达上限；未声明 ⇒ 不得推测能力）。</summary>
public enum SurfaceCompositionMode
{
    /// <summary>无合成通道（只有 GDI 自绘）。</summary>
    None = 0,

    /// <summary>整窗 DWM 材料（系统层模糊，无法逐元素）。</summary>
    WholeWindowDwm = 1,

    /// <summary>分层窗口（逐像素 alpha 上屏，可 capture 桌面）。</summary>
    LayeredWindow = 2,

    /// <summary>DirectComposition（逐元素 GPU 合成）。</summary>
    DirectComposition = 3,

    /// <summary>引擎合成（UI 帧由 Engine 产出，宿主只贴位图）。</summary>
    EngineComposition = 4,
}

/// <summary>上屏 alpha 口径（决定混合式与位图格式转换方向）。</summary>
public enum SurfaceAlphaMode
{
    /// <summary>忽略 alpha（不透明上屏）。</summary>
    Ignore = 0,

    /// <summary>预乘 alpha（SourceOver = One / OneMinusSrcAlpha）。</summary>
    Premultiplied = 1,
}

/// <summary>
/// 宿主合成能力（**唯一事实源**）：由宿主声明，载体只消费。
/// <para>缺省 = <see cref="Unavailable"/>（未声明不得冒充可用）；可达层级由 <see cref="MaxTier"/> 单一推导。</para>
/// </summary>
/// <param name="Mode">合成通道。</param>
/// <param name="AlphaMode">上屏 alpha 口径。</param>
/// <param name="SupportsOwnerDraw">是否允许载体 GDI 自绘（关掉即整窗系统外观）。</param>
/// <param name="SupportsGpuComposition">是否存在 GPU 合成面（DComp/Engine）。</param>
/// <param name="SupportsDesktopBackdrop">是否能取到桌面/窗口后方内容。</param>
/// <param name="Reason">不可用原因码（可用时为空）。</param>
public sealed record SurfaceCompositionCapability(
    SurfaceCompositionMode Mode,
    SurfaceAlphaMode AlphaMode,
    bool SupportsOwnerDraw,
    bool SupportsGpuComposition,
    bool SupportsDesktopBackdrop,
    string Reason = "")
{
    /// <summary>宿主未声明能力（显式 Unknown，不伪造）。</summary>
    public static readonly SurfaceCompositionCapability Unavailable =
        new(SurfaceCompositionMode.None, SurfaceAlphaMode.Ignore, false, false, false, "host-undeclared");

    /// <summary>
    /// 该宿主可达的玻璃上限（**唯一推导**：通道 + 两个自述能力位共同决定，禁只读通道）。
    /// <para>
    /// <see cref="SupportsGpuComposition"/> 是 T4/T3 的前提：没有 GPU 合成面就不能走引擎合成或
    /// DirectComposition 的逐元素合成，声明与能力互相矛盾时按「低者」兑现（不得自证为高 tier）。
    /// <see cref="SupportsDesktopBackdrop"/> 是 T3 的前提：取不到桌面内容就没有逐像素桌面透明。
    /// </para>
    /// </summary>
    public GlassTier MaxTier => TierOf(
        Mode, SupportsGpuComposition, SupportsDesktopBackdrop, SupportsOwnerDraw);

    /// <summary>可达档的唯一映射表（<see cref="MaxTier"/> 与诊断共用；别处再写一份 switch 即第二真值）。</summary>
    /// <param name="mode">合成通道。</param>
    /// <param name="supportsGpuComposition">是否存在 GPU 合成面。</param>
    /// <param name="supportsDesktopBackdrop">是否能取到桌面/窗口后方内容。</param>
    /// <param name="supportsOwnerDraw">是否允许载体自绘。</param>
    public static GlassTier TierOf(
        SurfaceCompositionMode mode,
        bool supportsGpuComposition,
        bool supportsDesktopBackdrop,
        bool supportsOwnerDraw)
    {
        // 档序唯一来源 = 声明 tier_cap_composition_*（未声明回退 SurfaceTierCapTable 的缺省点）。
        // 能力位只做「不得高于本通道可达档」的门控，不再各自写一套数字。
        var table = SurfaceTierCapTable.Current;
        var layered = table.CompositionOrder(SurfaceCompositionMode.LayeredWindow);
        return mode switch
        {
            SurfaceCompositionMode.EngineComposition => SurfaceTierCompat.FromOrder(
                supportsGpuComposition ? table.CompositionOrder(SurfaceCompositionMode.EngineComposition) : layered),
            SurfaceCompositionMode.DirectComposition => SurfaceTierCompat.FromOrder(
                supportsGpuComposition && supportsDesktopBackdrop
                    ? table.CompositionOrder(SurfaceCompositionMode.DirectComposition)
                    : layered),
            SurfaceCompositionMode.LayeredWindow => SurfaceTierCompat.FromOrder(layered),
            SurfaceCompositionMode.WholeWindowDwm => SurfaceTierCompat.FromOrder(
                table.CompositionOrder(SurfaceCompositionMode.WholeWindowDwm)),
            SurfaceCompositionMode.None => supportsOwnerDraw
                ? SurfaceTierCompat.FromOrder(table.CompositionOrder(SurfaceCompositionMode.None))
                : GlassTier.Unsupported,
            _ => GlassTier.Unsupported,
        };
    }
}
