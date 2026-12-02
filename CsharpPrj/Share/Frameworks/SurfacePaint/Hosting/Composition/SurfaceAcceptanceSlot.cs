#nullable enable

using System.Collections.Generic;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>按登记表把一份 <see cref="SurfaceGlassSpec"/> 展开成落盘值列表（唯一构造口）。</summary>
internal static class SurfaceAcceptanceValues
{
    /// <summary>按登记表序展开生效值；新增光学项自动出现。</summary>
    /// <param name="spec">玻璃选层结论。</param>
    internal static IReadOnlyList<SurfaceGlassParameterValue> Of(SurfaceGlassSpec spec)
    {
        var all = SurfaceGlassParameterRegistry.All;
        var values = new SurfaceGlassParameterValue[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            values[i] = new SurfaceGlassParameterValue(all[i].DeclarationToken, spec.ValueOf(all[i].Feature));
        }

        return values;
    }
}

/// <summary>一条「声明令牌 → 本帧生效值」的落盘事实（按登记表序）。</summary>
/// <param name="DeclarationToken">声明令牌（如 <c>glass_blur_sigma</c>）。</param>
/// <param name="Value">本帧生效值（0 = 未生效/未声明）。</param>
public readonly record struct SurfaceGlassParameterValue(string DeclarationToken, float Value);

/// <summary>
/// 验收落盘的逐卡语义事实（**只读投影**）：由合成器在帧出口构造，供整窗合成按同一 gen 写 frame.json。
/// <para>为什么不从 <see cref="SurfaceCardFace"/> 反推：tier/channel/backdrop/optics/fidelity 属于逐槽规格，
/// 卡面只携带「是不是玻璃」；在合成器里取一次，落盘侧不再二次解析声明。</para>
/// </summary>
/// <param name="Key">卡键（与 <see cref="SurfaceComposedCard.Key"/> 对齐）。</param>
/// <param name="Slot">材质槽（region_surface / control_surface…）。</param>
/// <param name="Tier">选层档的机器词（<c>T0..T3/Unsupported</c>）。</param>
/// <param name="Channel">本帧实际算路（<c>cpu</c> / <c>engine</c>）。</param>
/// <param name="Backdrop">本槽本拍是否声明要背板像素。</param>
/// <param name="Optics">本槽实际兑现的光学项（<c>blur+refract</c> / <c>none</c> / <c>unknown</c>）。</param>
/// <param name="Fidelity">该卡在本帧的兑现等级（exact/emulated/opaque/none/unknown）。</param>
/// <param name="Delivered">本卡本帧是否真的产出了卡面。</param>
/// <param name="Absence">缺面环节的机器词（非缺面 = <c>delivered</c>）。</param>
/// <param name="Identity">卡面玻璃身份三态（与 <see cref="SurfaceCardFace.Identity"/> 同源，不是规格声明的第二份）。</param>
/// <param name="BackdropAvailable">本卡本拍背板供给是否可用（结构化事实，不取来源字符串）。</param>
/// <param name="Values">逐项生效值（按登记表序；新增光学项自动出现，不再改本 record 的参数表）。</param>
/// <param name="OpticsReason">生效数值的来源/摘除原因码（空 = 未降级）。</param>
/// <param name="BackdropContent">决定摘除哪些背板依赖项的内容态（<c>Present/LowFrequency/Flat/Empty/Unknown</c>）。</param>
/// <param name="BackdropSource">本卡实际取到的背板来源（<c>view/bitmap/shm/none</c>）。</param>
/// <param name="BackdropGeneration">背板代次（不可用 = -1）。</param>
/// <param name="BackdropWidthPx">背板纹理像素宽（0 = 不可用）。</param>
/// <param name="BackdropHeightPx">背板纹理像素高（0 = 不可用）。</param>
/// <param name="BackdropOriginXPx">**着色器输入**的卡片相对原点 X（像素）：卡片左上角在背板纹理里的位置。</param>
/// <param name="BackdropOriginYPx">**着色器输入**的卡片相对原点 Y（像素）。</param>
/// <remarks>
/// 为什么带生效数值而不是只带 <paramref name="Optics"/> 词：词只能表达「有哪些项」，无法表达「每项多大」，
/// 导致光学幅度只能从像素反推（R8 已证实该路径不可解）。数值与 <paramref name="Optics"/> 取自同一份
/// <c>SurfaceGlassSpec</c>，不存在第二条来源。
/// </remarks>
public readonly record struct SurfaceAcceptanceSlot(
    string Key,
    string Slot,
    string Tier,
    string Channel,
    bool Backdrop,
    string Optics,
    string Fidelity,
    bool Delivered,
    string Absence,
    SurfaceGlassIdentity Identity,
    bool BackdropAvailable,
    IReadOnlyList<SurfaceGlassParameterValue> Values,
    string OpticsReason,
    string BackdropContent,
    string BackdropSource,
    long BackdropGeneration,
    int BackdropWidthPx,
    int BackdropHeightPx,
    float BackdropOriginXPx,
    float BackdropOriginYPx)
{
    /// <summary>
    /// 本槽玻璃兑现事实（**唯一谓词**）：身份 × 需求 × 供给 × 交付。
    /// <para>验收落盘与补拍计数都读它，禁止再各自用 <see cref="Backdrop"/> 或来源字符串拼一遍。</para>
    /// </summary>
    public SurfaceGlassRealization Realization => new(Identity, Backdrop, BackdropAvailable, Delivered);

    /// <summary>本卡是否声称玻璃（<see cref="Identity"/> 的唯一投影）。</summary>
    public bool Glass => Identity.IsGlass();

    /// <summary>本卡本帧玻璃是否已兑现（<see cref="SurfaceGlassRealization.Realized"/> 的唯一投影）。</summary>
    public bool Realized => Realization.Realized;

    /// <summary>按声明令牌取生效值（未登记 ⇒ 0）。</summary>
    /// <param name="declarationToken">声明令牌。</param>
    public float ValueOf(string declarationToken)
    {
        if (Values is null) return 0f;
        for (var i = 0; i < Values.Count; i++)
        {
            if (string.Equals(Values[i].DeclarationToken, declarationToken, System.StringComparison.Ordinal))
            {
                return Values[i].Value;
            }
        }

        return 0f;
    }

    /// <summary>模糊 σ（兼容读取；唯一来源仍是 <see cref="Values"/>）。</summary>
    public float BlurSigma => ValueOf("glass_blur_sigma");

    /// <summary>折射强度（兼容读取）。</summary>
    public float Refract => ValueOf("glass_refract_strength");

    /// <summary>色散（兼容读取）。</summary>
    public float Dispersion => ValueOf("glass_dispersion");

    /// <summary>菲涅尔边缘强度（兼容读取）。</summary>
    public float Fresnel => ValueOf("glass_fresnel_strength");
}

/// <summary>
/// 背板身份（只读投影）：来源 / 代次 / 纹理尺寸 / **着色器实际收到的卡片相对原点（像素）**。
/// <para>存在的理由：25.9 的归因卡在「背板采样 → 着色器输入」这一段，只有把引擎的 UV 输入落盘，
/// 才能区分「采错位置」「纹理不是本卡的」「没采到」三种失败，不再靠像素反推。</para>
/// </summary>
public readonly record struct SurfaceAcceptedBackdrop(
    bool Available,
    string Source,
    long Generation,
    int WidthPx,
    int HeightPx,
    float OriginXPx,
    float OriginYPx);
