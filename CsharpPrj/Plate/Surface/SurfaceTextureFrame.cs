#nullable enable

using System;

namespace UiBackend;

/// <summary>
/// 背板内容层的像素事实（与「有没有来源」分开：来源可用也可能内容为空/平坦）。
/// <para>它只决定「依赖背板像素的光学项能否兑现」，不决定「玻璃是否可画」——后者是准入判据（档位 ∧ 兑现）。</para>
/// </summary>
public enum SurfaceBackdropContent
{
    /// <summary>未判定（旧载体未上报/来源从未采集）；不据此降级，也不冒充有内容。</summary>
    Unknown = 0,

    /// <summary>内容层与页底存在像素差分（模糊/折射/色散可兑现）。页场属于页底，不计入本判定。</summary>
    Present = 1,

    /// <summary>内容层为空（零控件落成）。</summary>
    Empty = 2,

    /// <summary>内容层与页底零像素差分（平坦；<c>blur(flat)=flat</c>）。页场属于页底，不计入本判定。</summary>
    Flat = 3,
}

/// <summary>
/// 内容层事实的**唯一判定点**（受控原因码 → 内容状态）。
/// <para>Plate 不引用 <c>SurfacePaint.Contracts</c>（依赖方向相反），故按受控码字面量桥接；
/// 由采集侧直接写入结构化字段后本桥可删（见交付文档「跨范围申请」）。</para>
/// </summary>
public static class SurfaceBackdropContentRules
{
    /// <summary>内容层为空的受控原因码（与采集侧 <c>window-content-empty</c> 同值）。</summary>
    public const string TokenEmpty = "window-content-empty";

    /// <summary>内容层平坦的受控原因码（与采集侧 <c>window-content-flat</c> 同值）。</summary>
    public const string TokenFlat = "window-content-flat";

    /// <summary>判定内容层状态（原因码优先：即使帧声明了来源，平坦/空内容也按内容事实计）。</summary>
    /// <param name="kind">来源种类。</param>
    /// <param name="reason">不可用原因码（成功帧为空）。</param>
    public static SurfaceBackdropContent Of(SurfaceTextureKind kind, string? reason)
    {
        if (string.Equals(reason, TokenFlat, StringComparison.Ordinal)) return SurfaceBackdropContent.Flat;
        if (string.Equals(reason, TokenEmpty, StringComparison.Ordinal)) return SurfaceBackdropContent.Empty;
        return kind == SurfaceTextureKind.None ? SurfaceBackdropContent.Unknown : SurfaceBackdropContent.Present;
    }

    /// <summary>内容层是否为空或平坦（= 依赖背板像素的光学项必须摘除）。</summary>
    /// <param name="content">内容层状态。</param>
    public static bool IsAbsent(this SurfaceBackdropContent content)
        => content is SurfaceBackdropContent.Empty or SurfaceBackdropContent.Flat;
}

/// <summary>玻璃背后内容源的统一数据形态（跨宿主/泵/引擎/诊断，只有一个类型）。</summary>
public enum SurfaceTextureKind
{
    /// <summary>无来源（显式不可用）。</summary>
    None = 0,

    /// <summary>页内内容（HTML backdrop-filter 定位区）。</summary>
    PageContent = 1,

    /// <summary>父级表面快照（WinForms 子树截图）。</summary>
    ParentSnapshot = 2,

    /// <summary>屏幕捕获（逐像素桌面透明）。</summary>
    ScreenCapture = 3,

    /// <summary>引擎背景纹理（离屏 RT）。</summary>
    EngineTexture = 4,

    /// <summary>引擎场景（3D 场景玻璃；与 <see cref="EngineTexture"/> 分开：档位上限不同）。</summary>
    EngineScene = 5,
}

/// <summary>
/// 背景纹理帧（**跨节点唯一形态**）：宿主 Bitmap → 共享内存 → 引擎 D3D11Texture 均用本类型描述。
/// <para><see cref="Content"/> 是载体私有载荷（Bitmap 或 shm 名），跨层不解释；<see cref="Transport"/> 说明载荷形态。</para>
/// <para>缺省 = <see cref="Unavailable"/>；<see cref="Available"/> 为 false 时调用方必须显式降级，禁以填充冒充。</para>
/// </summary>
/// <param name="Kind">来源种类。</param>
/// <param name="Coverage">
/// 覆盖的 UI 空间（屏幕 DIP）。
/// <para><b>不含位图像素尺寸</b>：像素尺寸由 <c>Content</c>（Bitmap 的 Width/Height）或传输层的显式像素宽高提供；
/// 消费方按「像素 ÷ Coverage(DIP)」求 DPI 比。把物理像素写进本字段会让 150% 下取样区域只剩 2/3。</para>
/// </param>
/// <param name="Dpi">来源 DPI（坐标换算唯一依据）。</param>
/// <param name="OriginX">来源原点 X（屏幕 DIP）。</param>
/// <param name="OriginY">来源原点 Y（屏幕 DIP）。</param>
/// <param name="Version">内容版本（缓存键；内容变化必须递增/换值）。</param>
/// <param name="Content">
/// 载荷（Bitmap / shm 名 / 引擎纹理；跨层不解释）。
/// <para><b>借用期</b>：来自 <c>ISurfaceBackdropSource</c> 的帧由来源实现持有，仅在「下一次捕获 / 节流窗口（≤2s）前」有效；
/// 来源替换新帧时会释放旧 <c>Content</c>。消费方不得跨帧缓存或异步持有，长期使用必须自行拷贝。</para>
/// </param>
/// <param name="Transport">载荷形态：<c>bitmap</c> | <c>shm</c> | <c>texture</c>。</param>
/// <param name="Reason">不可用原因码。</param>
/// <param name="Detail">结构事实明细（诊断用）。</param>
public sealed record SurfaceTextureFrame(
    SurfaceTextureKind Kind,
    SurfaceLightCoverage Coverage,
    int Dpi,
    float OriginX,
    float OriginY,
    long Version,
    object? Content = null,
    string Transport = "",
    string Reason = "",
    string Detail = "")
{
    /// <summary>是否有真实内容源。</summary>
    public bool Available => Kind != SurfaceTextureKind.None;

    /// <summary>
    /// 内容层的像素事实（判定见 <see cref="SurfaceBackdropContentRules.Of"/>）。
    /// <para>与 <see cref="Available"/> 是两个事实：<c>Available=false</c> 只说明没有载荷，
    /// 内容为空/平坦（<see cref="SurfaceBackdropContent.Empty"/> / <see cref="SurfaceBackdropContent.Flat"/>）
    /// 时玻璃仍可画，只摘掉依赖背板像素的光学项。</para>
    /// </summary>
    public SurfaceBackdropContent ContentState => SurfaceBackdropContentRules.Of(Kind, Reason);

    /// <summary>显式不可用（无背景纹理/无捕获许可）。</summary>
    public static readonly SurfaceTextureFrame Unavailable = new(
        SurfaceTextureKind.None,
        new SurfaceLightCoverage(0f, 0f, 1f, 1f),
        96,
        0f,
        0f,
        0L,
        null,
        string.Empty,
        "backdrop-unavailable");

    /// <summary>该来源可达的玻璃上限。</summary>
    public GlassTier MaxTier => MaxTierOf(Kind);

    /// <summary>
    /// 背景源种类 → 玻璃档上限（**唯一映射表**：<see cref="SurfaceBackdropFrame.MaxTier"/> 也转调本方法）。
    /// <para>新增/改名来源只改这里；别处再写一份 switch 即第二真值。</para>
    /// </summary>
    /// <param name="kind">背景源种类。</param>
    public static GlassTier MaxTierOf(SurfaceTextureKind kind) => kind switch
    {
        SurfaceTextureKind.PageContent => GlassTier.T0,
        SurfaceTextureKind.ParentSnapshot => GlassTier.T2,
        SurfaceTextureKind.ScreenCapture => GlassTier.T3,
        SurfaceTextureKind.EngineTexture => GlassTier.T3,
        SurfaceTextureKind.EngineScene => GlassTier.T4,
        _ => GlassTier.Unsupported,
    };
}

/// <summary>
/// 过渡适配：旧 <see cref="SurfaceBackdropFrame"/> 与 <see cref="SurfaceTextureFrame"/> 互转（保留一个批次）。
/// <para>新代码一律用 <see cref="SurfaceTextureFrame"/>；旧类型只作为别名存在。</para>
/// </summary>
public static class SurfaceTextureFrameAdapter
{
    /// <summary>旧 → 新。</summary>
    public static SurfaceTextureFrame ToTextureFrame(this SurfaceBackdropFrame frame)
    {
        if (frame is null) return SurfaceTextureFrame.Unavailable;
        return new SurfaceTextureFrame(
            ToTextureKind(frame.Kind),
            frame.Coverage,
            frame.Dpi,
            frame.OriginX,
            frame.OriginY,
            frame.Version,
            frame.Handle,
            frame.Handle is string ? "shm" : frame.Handle is null ? string.Empty : "bitmap",
            frame.Reason,
            frame.Detail);
    }

    /// <summary>新 → 旧（选层/兼容读取面）。</summary>
    public static SurfaceBackdropFrame FromTextureFrame(this SurfaceTextureFrame frame)
    {
        if (frame is null) return SurfaceBackdropFrame.Unavailable;
        return new SurfaceBackdropFrame(
            ToBackdropKind(frame.Kind),
            frame.Coverage,
            frame.Dpi,
            frame.OriginX,
            frame.OriginY,
            frame.Version,
            frame.Content,
            frame.Reason,
            frame.Detail);
    }

    /// <summary>旧种类 → 新种类（**唯一映射表**，双射：<c>EngineScene</c> 不再折成 <c>EngineTexture</c>）。</summary>
    /// <param name="kind">旧背景源种类。</param>
    public static SurfaceTextureKind ToTextureKind(SurfaceBackdropKind kind) => kind switch
    {
        SurfaceBackdropKind.PageContent => SurfaceTextureKind.PageContent,
        SurfaceBackdropKind.ParentSnapshot => SurfaceTextureKind.ParentSnapshot,
        SurfaceBackdropKind.ScreenCapture => SurfaceTextureKind.ScreenCapture,
        SurfaceBackdropKind.EngineTexture => SurfaceTextureKind.EngineTexture,
        SurfaceBackdropKind.EngineScene => SurfaceTextureKind.EngineScene,
        _ => SurfaceTextureKind.None,
    };

    private static SurfaceBackdropKind ToBackdropKind(SurfaceTextureKind kind) => kind switch
    {
        SurfaceTextureKind.PageContent => SurfaceBackdropKind.PageContent,
        SurfaceTextureKind.ParentSnapshot => SurfaceBackdropKind.ParentSnapshot,
        SurfaceTextureKind.ScreenCapture => SurfaceBackdropKind.ScreenCapture,
        SurfaceTextureKind.EngineTexture => SurfaceBackdropKind.EngineTexture,
        SurfaceTextureKind.EngineScene => SurfaceBackdropKind.EngineScene,
        _ => SurfaceBackdropKind.None,
    };
}
