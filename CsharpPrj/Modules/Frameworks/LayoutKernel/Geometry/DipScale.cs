#nullable enable

using Modules.Foundations.Units;

namespace Modules.Frameworks.LayoutKernel.Geometry;

/// <summary>
/// DIP ↔ 物理像素的唯一换算口径。
/// <para>DIP 的 96 是定义基准，不是"未知 DPI 的替代值"：调用方传入真实 DeviceDpi；本类只声明取整策略。</para>
/// <para>实现：比值与换算委托 <see cref="DipUnitScale"/>（BCL-only 单源）；本类仅声明布局侧取整策略：
/// DIP→像素 = <see cref="DipRoundingPolicy.AwayFromZero"/>，像素→DIP = <see cref="DipRoundingPolicy.Ceiling"/>
/// （向上取整保证最小宽不被低估）。迁移期以对拍锁定，禁改变语义。</para>
/// </summary>
public static class DipScale
{
    /// <summary>DIP 参考 DPI（配置里的 minWidth/minHeight 以 96 dpi 为基准）。</summary>
    public const int ReferenceDpi = DipUnitScale.ContractDpi;

    /// <summary>DIP → 物理像素（四舍五入 AwayFromZero）；dip ≤ 0 返回 0。</summary>
    public static int ToPixels(int dip, int dpi)
    {
        if (dip <= 0)
            return 0;

        return DipUnitScale.FromDpi(dpi).DipToPxRoundedExact(dip, DipRoundingPolicy.AwayFromZero);
    }

    /// <summary>物理像素 → DIP（向上取整，保证最小宽不被低估）；px ≤ 0 返回 0。</summary>
    public static int ToDip(int px, int dpi)
    {
        if (px <= 0)
            return 0;

        return DipUnitScale.FromDpi(dpi).PxToDipRoundedExact(px, DipRoundingPolicy.Ceiling);
    }
}
