#nullable enable

using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 旧样式色 → 表面角色的**唯一判定实现**（纯函数，零窗口/控件类型）。
/// <para>为什么上提：角色与 tint 是「材质如何吸收声明色」的语义，属于绘制框架；载体侧只应把
/// 「描述符的类型/BackColor」取出来转发。两处各判一次会让同一族槽产出两个 tint（双写者）。</para>
/// <para>入参只用字符串而不是描述符接口：描述符契约定义在载体侧工程，框架不得反向依赖它。</para>
/// </summary>
public static class SurfaceStyleRolePolicy
{
    /// <summary>accent 叠加强度（旧样式色只做提示，不覆盖玻璃面；非新色值）。</summary>
    public const int AccentTintAlpha = 0x26;

    /// <summary>样式色在表面体系中的角色（族声明是唯一真源；未登记 ⇒ 保留业务色）。</summary>
    /// <param name="controlType">控件类型键（族未传入时按登记表回查）。</param>
    /// <param name="family">已登记族（可空）。</param>
    public static SurfaceStyleRole RoleFor(string controlType, SurfaceControlFamilySpec? family)
        => (family ?? SurfaceControlFamilyRegistry.For(controlType))?.StyleRole ?? SurfaceStyleRole.DirectColor;

    /// <summary>AccentTint 的 tint ARGB（其余角色 ⇒ null）。</summary>
    /// <param name="declaredBackColor">描述符声明的 BackColor 文本（<c>#RRGGBB</c> 等）；空 ⇒ null。</param>
    /// <param name="role">样式角色。</param>
    public static int? TintFor(string? declaredBackColor, SurfaceStyleRole role)
    {
        if (role != SurfaceStyleRole.AccentTint || declaredBackColor is not { Length: > 0 } text) return null;
        if (!UiBackend.SurfaceColor.TryParseColor(text, out var argb)) return null;
        if (((argb >> 24) & 0xFF) == 0) return null;
        return (argb & 0x00FFFFFF) | (AccentTintAlpha << 24);
    }
}
