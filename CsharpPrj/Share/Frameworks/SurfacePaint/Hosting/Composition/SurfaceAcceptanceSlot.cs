#nullable enable

namespace Share.SurfacePaint.Hosting;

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
/// <param name="Glass">是否玻璃身份（<c>IsGlass</c>）。</param>
/// <param name="BlurSigma">本槽**生效**的模糊 σ（DIP；0 = 不模糊）。</param>
/// <param name="Refract">本槽**生效**的折射强度（0..1）。</param>
/// <param name="Dispersion">本槽**生效**的色散（0..1）。</param>
/// <param name="Fresnel">本槽**生效**的菲涅尔边缘强度（0..1）。</param>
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
    bool Glass,
    float BlurSigma,
    float Refract,
    float Dispersion,
    float Fresnel,
    string OpticsReason,
    string BackdropContent,
    string BackdropSource,
    long BackdropGeneration,
    int BackdropWidthPx,
    int BackdropHeightPx,
    float BackdropOriginXPx,
    float BackdropOriginYPx);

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
