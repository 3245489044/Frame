#nullable enable

using System;

namespace Share.Conversation.Rendering.Surface;

/// <summary>载体单位换算（**唯一实现**）：令牌值保持单位less，单位只在载体边界换算一次。</summary>
public static class SurfaceCarrierUnits
{
    /// <summary>CSS / HTML 参考 DPI（px@96dpi 是字号令牌的声明口径）。</summary>
    public const float ReferenceDpi = 96f;

    /// <summary>点/英寸（排版单位定义，不随 DPI 变）。</summary>
    public const float PointsPerInch = 72f;

    /// <summary>
    /// 令牌值 → 目标载体单位。
    /// <para>WinForms 的 <c>Font.Size</c> 以 pt 计；令牌若声明为 dip（px@96dpi），必须换算，否则物理尺寸大 4/3。</para>
    /// </summary>
    /// <param name="value">令牌值（单位less）。</param>
    /// <param name="source">令牌单位。</param>
    /// <param name="target">目标单位。</param>
    public static float Convert(float value, TokenUnit source, TokenUnit target)
    {
        if (source == target) return value;

        // 统一经 dip（px@96dpi）中转：dip ↔ pt 是纯比例，不引入设备 DPI（字体点值本身与 DPI 无关）。
        var dip = source switch
        {
            TokenUnit.Dip => value,
            TokenUnit.Point => value * ReferenceDpi / PointsPerInch,
            _ => value,
        };

        return target switch
        {
            TokenUnit.Point => dip * PointsPerInch / ReferenceDpi,
            _ => dip,
        };
    }

    /// <summary>dip（px@96dpi）→ pt（WinForms 字体）。</summary>
    /// <param name="dips">像素值。</param>
    public static float DipToPoint(float dips) => dips * PointsPerInch / ReferenceDpi;
}

/// <summary>
/// 载体主题解析入口（唯一）：声明 + 皮肤 + 当前密度选择 → <see cref="ResolvedUi"/>。
/// <para>密度是选择源上的独立轴（默认取皮肤自身声明的密度），载体不再各自解释档位。</para>
/// </summary>
public static class UiThemeSelection
{
    /// <summary>解析载体主题（声明缺省 ⇒ null，调用方保持零主题路径）。</summary>
    /// <param name="declaration">UI 声明（可空）。</param>
    /// <param name="skin">载体皮肤（可空 ⇒ 声明缺省皮肤）。</param>
    /// <param name="density">密度档（可空 ⇒ 选择源当前值）。</param>
    public static ResolvedUi? Resolve(UiDeclaration? declaration, string? skin, string? density = null)
    {
        if (declaration is null) return null;

        var requested = string.IsNullOrWhiteSpace(density)
            ? Selection.SurfaceSelectionProvider.Current.DensityId
            : density!;
        return declaration.Resolve(
            skin,
            null,
            string.IsNullOrWhiteSpace(requested) ? null : requested);
    }
}
