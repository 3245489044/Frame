#nullable enable

using System;

namespace Modules.Frameworks.LayoutKernel.Geometry;

/// <summary>
/// DIP ↔ 物理像素的唯一换算口径。
/// <para>DIP 的 96 是定义基准，不是"未知 DPI 的替代值"：调用方传入真实 DeviceDpi；本类只负责取整方向。</para>
/// <para>取整方向与 FED 现役实现逐值一致（AwayFromZero / Ceiling），迁移期以对拍锁定。</para>
/// </summary>
public static class DipScale
{
    /// <summary>DIP 参考 DPI（配置里的 minWidth/minHeight 以 96 dpi 为基准）。</summary>
    public const int ReferenceDpi = 96;

    /// <summary>DIP → 物理像素（四舍五入 AwayFromZero）；dip ≤ 0 返回 0。</summary>
    public static int ToPixels(int dip, int dpi)
    {
        if (dip <= 0)
            return 0;

        var effectiveDpi = dpi <= 0 ? ReferenceDpi : dpi;
        return (int)Math.Round(dip * effectiveDpi / (double)ReferenceDpi, MidpointRounding.AwayFromZero);
    }

    /// <summary>物理像素 → DIP（向上取整，保证最小宽不被低估）；px ≤ 0 返回 0。</summary>
    public static int ToDip(int px, int dpi)
    {
        if (px <= 0)
            return 0;

        var effectiveDpi = dpi <= 0 ? ReferenceDpi : dpi;
        return (int)Math.Ceiling(px * ReferenceDpi / (double)effectiveDpi);
    }
}
