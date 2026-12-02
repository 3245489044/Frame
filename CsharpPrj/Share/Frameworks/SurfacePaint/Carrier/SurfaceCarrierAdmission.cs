#nullable enable

using Card.Contract.Plan;

namespace Share.SurfacePaint.Carrier;

/// <summary>
/// 载体无关的写出口准入（L4 唯一裁决）：参与方式 × 写者 × 出口 ⇒ 允许/拒绝 + 受控原因码。
/// <para>为什么必须共享：WinForms 与 HTML 若各自实现同一组约束，同一份绘制契约会在两条载体上
/// 得到不同结论（载体特例）。适配器只负责「把已准入的面落到本载体的像素通道」。</para>
/// <para>不做什么：目标存活、线程亲和、出口是否本载体支持（<see cref="CarrierCapabilitySpec.OutletOf"/>）
/// 都属载体事实，仍由适配器/端口注入。</para>
/// </summary>
public static class SurfaceCarrierAdmission
{
    /// <summary>载体无关的受控原因码（词表唯一实现在 <see cref="SurfaceCarrierReasons"/>）。</summary>
    public static class Reasons
    {
        /// <summary>继承父面：不拥有表面、不写像素。</summary>
        public const string InheritedNoWrite = SurfaceCarrierReasons.InheritedNoWrite;

        /// <summary>平台面：明确不承诺玻璃，不落笔。</summary>
        public const string PlatformNoWrite = SurfaceCarrierReasons.PlatformNoWrite;

        /// <summary>写者为平台原生：像素不归合成/属性通道。</summary>
        public const string PlatformWriterNoWrite = SurfaceCarrierReasons.PlatformWriterNoWrite;

        /// <summary>Composer 的控件不得再写 BackColor，否则像素所有权被旁路。</summary>
        public const string ComposerNoBackColor = SurfaceCarrierReasons.ComposerNoBackColor;

        /// <summary>Property 的控件不得再贴切片/位图面。</summary>
        public const string PropertyNoImage = SurfaceCarrierReasons.PropertyNoImage;

        /// <summary>绘制契约未声明任何区。</summary>
        public const string ZonesEmpty = SurfaceCarrierReasons.ZonesEmpty;

        /// <summary>出口无法写声明的区（前缀码，后接区名）。</summary>
        public const string ZoneNotWritable = SurfaceCarrierReasons.ZoneNotWritable;
    }

    /// <summary>
    /// 裁决一个绘制契约是否允许落笔。判定顺序与历史适配器实现一致（原因码逐字不变）。
    /// </summary>
    /// <param name="contract">绘制契约。</param>
    public static SurfaceWriteAdmission Decide(in SurfacePaintContract contract)
    {
        if (contract.Participation == SurfaceParticipation.Inherited)
            return SurfaceWriteAdmission.Deny(Reasons.InheritedNoWrite);

        if (contract.Participation == SurfaceParticipation.Platform)
            return SurfaceWriteAdmission.Deny(Reasons.PlatformNoWrite);

        if (contract.Writer == SurfaceWriterKind.Platform)
            return SurfaceWriteAdmission.Deny(Reasons.PlatformWriterNoWrite);

        if (contract.Writer == SurfaceWriterKind.Composer && contract.Outlet == UiWriteOutlet.ControlBackColor)
            return SurfaceWriteAdmission.Deny(Reasons.ComposerNoBackColor);

        if (contract.Writer == SurfaceWriterKind.Property
            && contract.Outlet is UiWriteOutlet.CompositeSlice or UiWriteOutlet.BitmapFace)
            return SurfaceWriteAdmission.Deny(Reasons.PropertyNoImage);

        // 区序执行面：Zones 不是文档字段——出口必须能兑现声明的每个区，否则 fail-closed。
        if (contract.Zones.Count == 0)
            return SurfaceWriteAdmission.Deny(Reasons.ZonesEmpty);

        foreach (var zone in contract.Zones)
        {
            if (!Writable(contract.Outlet, zone))
                return SurfaceWriteAdmission.Deny(Reasons.ZoneNotWritable + ":" + zone.ToString().ToLowerInvariant());
        }

        return SurfaceWriteAdmission.Allow();
    }

    private static bool Writable(UiWriteOutlet outlet, SurfacePaintZone zone)
        => outlet switch
        {
            // 属性面只有一条不透明底色通道，可兑现填充区与内容区；其余区属位图/合成出口。
            UiWriteOutlet.ControlBackColor => zone is SurfacePaintZone.Fill or SurfacePaintZone.Content,
            _ => true,
        };
}

/// <summary>写出口准入结果：拒绝时原因码必须非空；允许时可携带说明。</summary>
/// <param name="Allowed">是否允许落笔。</param>
/// <param name="Reason">原因码/说明（拒绝时非空）。</param>
public readonly record struct SurfaceWriteAdmission(bool Allowed, string Reason)
{
    /// <summary>允许落笔。</summary>
    /// <param name="reason">可选说明（例如"solid-face"之外的通道约束）。</param>
    public static SurfaceWriteAdmission Allow(string reason = "") => new(true, reason);

    /// <summary>拒绝落笔（原因码必填）。</summary>
    /// <param name="reason">受控原因码。</param>
    public static SurfaceWriteAdmission Deny(string reason) => new(false, reason);
}
