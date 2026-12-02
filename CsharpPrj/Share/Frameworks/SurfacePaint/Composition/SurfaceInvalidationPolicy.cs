#nullable enable

using Share.SurfacePaint.Carrier;

namespace Share.SurfacePaint.Composition;

/// <summary>
/// 失效语义的**唯一判定点**：把共享 <see cref="SurfaceInvalidationScope"/>（Flags）映射为缓存动作。
/// <para>只处理 face 缓存相关范围：Material / Window / Geometry / Backdrop / Target；
/// 预算档（模糊配方）与光场（Sheen）属于其它层的缓存，本层不越权解释。</para>
/// <para>优先级：Material/Window &gt; Backdrop &gt; Geometry &gt; Target；
/// Target 变化本就由修订键（StateId）分派，不预丢缓存。</para>
/// </summary>
public static class SurfaceInvalidationPolicy
{
    /// <summary>是否有 face 需要被淘汰（Target-only / None 不淘汰）。</summary>
    public static bool EvictsFaces(SurfaceInvalidationScope scope)
        => (scope & (SurfaceInvalidationScope.Material | SurfaceInvalidationScope.Window
                     | SurfaceInvalidationScope.Geometry | SurfaceInvalidationScope.Backdrop)) != 0;

    /// <summary>是否整窗全清（材质/主题或整窗范围）。</summary>
    public static bool ClearsEverything(SurfaceInvalidationScope scope)
        => (scope & (SurfaceInvalidationScope.Material | SurfaceInvalidationScope.Window)) != 0;

    /// <summary>是否只淘汰依赖背板的 face（纯实心面保留）。</summary>
    public static bool BackdropDependentOnly(SurfaceInvalidationScope scope)
        => (scope & (SurfaceInvalidationScope.Material | SurfaceInvalidationScope.Window
                     | SurfaceInvalidationScope.Geometry)) == 0
           && (scope & SurfaceInvalidationScope.Backdrop) != 0;

    /// <summary>是否保留「上一张已知正确」切片（仅几何/DPI 变化；不得清成实心页色）。</summary>
    public static bool RetainsLastKnown(SurfaceInvalidationScope scope)
        => (scope & (SurfaceInvalidationScope.Material | SurfaceInvalidationScope.Window
                     | SurfaceInvalidationScope.Backdrop)) == 0
           && (scope & SurfaceInvalidationScope.Geometry) != 0;
}
