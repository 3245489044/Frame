#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Kernel;
using System.Windows.Forms;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// C 类样式桥：把旧样式系统的 <c>BackColor</c>（<c>#F0F0F0</c> / <c>#2563EB</c> / <c>#2D2D2D</c> / <c>#3C3C3C</c>）
/// 收编为「表面角色」而不是第二写者。
/// <para>AccentTint → 只作为 tint 叠在材质面上；NeutralHint / Ignore → 不写；DirectColor → 保留业务色。</para>
/// </summary>
public static class SurfaceStyleBridge
{
    /// <summary>样式色在表面体系中的角色（薄转发：判定唯一实现在 <see cref="Share.SurfacePaint.Materials.SurfaceStyleRolePolicy"/>）。</summary>
    /// <param name="desc">控件描述符（族未传入时按 <see cref="ISurfaceDescriptor.Type"/> 回查登记表）。</param>
    /// <param name="family">已登记族（可空）。</param>
    public static SurfaceStyleRole RoleFor(ISurfaceDescriptor desc, SurfaceControlFamilySpec? family)
        => Share.SurfacePaint.Materials.SurfaceStyleRolePolicy.RoleFor(desc.Type, family);

    /// <summary>AccentTint 的 tint ARGB（薄转发；判定唯一实现在材质层）。</summary>
    /// <param name="desc">控件描述符。</param>
    /// <param name="role">样式角色。</param>
    public static int? TintFor(ISurfaceDescriptor desc, SurfaceStyleRole role)
        => Share.SurfacePaint.Materials.SurfaceStyleRolePolicy.TintFor(desc.BackColor, role);

    /// <summary>是否应剥离声明 <c>BackColor</c>（唯一写者归材质通道）。</summary>
    /// <param name="desc">控件描述符。</param>
    /// <param name="control">目标控件。</param>
    /// <summary>
    /// 是否应剥离声明 <c>ForeColor</c>（前景色唯一裁决 = 材质通道对比度）。
    /// <para>判据与 <see cref="SuppressStyleBackColor"/> 同族：玻璃族 / 非 DirectColor 角色。</para>
    /// </summary>
    /// <param name="desc">控件描述符。</param>
    /// <param name="control">目标控件。</param>
    public static bool SuppressStyleForeColor(ISurfaceDescriptor desc, Control control)
        => SuppressStyleColor(desc, control);

    public static bool SuppressStyleBackColor(ISurfaceDescriptor desc, Control control)
        => SuppressStyleColor(desc, control);

    /// <summary>剥离声明色判据（前景/背景同一条规则；实现唯一）。</summary>
    private static bool SuppressStyleColor(ISurfaceDescriptor desc, Control control)
    {
        var family = WinFormsControlFamilyMap.Resolve(control, desc.Type);
        // C3：玻璃族的声明色一律不写控件 BackColor（材质通道是唯一写者；
        // styles.json / 旧样式不得覆盖玻璃面，否则出现第二个写者）。
        // ERR-03：关肤（SkinDecorator.Enabled=false）时无人接盘 ⇒ 必须归还声明侧，禁剥成白岛。
        if (family?.FallbackPolicy == SurfaceFallbackPolicy.RequireGlassFace) return SkinDecorator.Enabled;
        var role = RoleFor(desc, family);
        if (role == SurfaceStyleRole.DirectColor) return false;
        return family?.OwnsBackColor ?? SkinDecorator.IsPropertyChannelOwned(control);
    }
}
