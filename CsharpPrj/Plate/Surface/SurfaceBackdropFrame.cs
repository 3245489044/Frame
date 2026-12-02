#nullable enable

namespace UiBackend;

// 背后内容来源的唯一身份已迁入 Ui.Vocabulary（UiBackdropKind）；
// 本项目经 VocabularyAliases.cs 做编译期名称绑定（不定义第二类型）。

/// <summary>
/// 玻璃背后的内容源（**兼容面，一个版本**）：生产路径已统一 <see cref="SurfaceTextureFrame"/>；
/// 本类型只经 <see cref="SurfaceTextureFrameAdapter"/> 与旧调用方对接，不得在新代码中使用。
/// <para>缺省 = <see cref="Unavailable"/>；<see cref="Available"/> 为 false 时调用方必须显式降级，禁以填充冒充。</para>
/// </summary>
/// <param name="Kind">来源种类。</param>
/// <param name="Coverage">覆盖的 UI 空间（屏幕 DIP）。</param>
/// <param name="Dpi">来源 DPI（坐标换算唯一依据）。</param>
/// <param name="OriginX">来源原点 X（屏幕 DIP）。</param>
/// <param name="OriginY">来源原点 Y（屏幕 DIP）。</param>
/// <param name="Version">内容版本（缓存键；内容变化必须递增）。</param>
/// <param name="Handle">载体私有句柄（位图/纹理；跨层传递不解释）。</param>
/// <param name="Reason">不可用原因码。</param>
/// <param name="Detail">结构事实明细（诊断用）。</param>
public sealed record SurfaceBackdropFrame(
    SurfaceBackdropKind Kind,
    SurfaceLightCoverage Coverage,
    int Dpi,
    float OriginX,
    float OriginY,
    long Version,
    object? Handle = null,
    string Reason = "",
    string Detail = "")
{
    /// <summary>来源的显式状态（转调唯一推导点；等待态不得当不可用）。</summary>
    public SurfaceSourceState State => SurfaceSourceStateRules.Of(TextureKind, Reason);

    /// <summary>是否有真实内容源（= 状态可用；等待态不是可用）。</summary>
    public bool Available => State == SurfaceSourceState.Available;

    /// <summary>
    /// 内容层的像素事实（**与 <see cref="SurfaceTextureFrame.ContentState"/> 同一个字段**，由采集侧单写）。
    /// <para>与 <see cref="Available"/> 分离：没有载荷 ≠ 玻璃不可画，空/平坦只摘依赖背板的光学项。</para>
    /// </summary>
    public SurfaceBackdropContent ContentState { get; init; } = SurfaceBackdropContent.Unknown;

    /// <summary>显式不可用（无背景纹理/无捕获许可）。</summary>
    public static readonly SurfaceBackdropFrame Unavailable = new(
        SurfaceBackdropKind.None,
        new SurfaceLightCoverage(0f, 0f, 1f, 1f),
        96,
        0f,
        0f,
        0L,
        null,
        SurfaceSourceStateRules.TokenUnavailable);

    /// <summary>
    /// 该来源可达的玻璃上限（转调状态规则：只有「不可用」得到未达层，等待态 = 未判定）。
    /// </summary>
    public GlassTier? MaxTier => SurfaceSourceStateRules.MaxTierOf(State, TextureKind);

    /// <summary>旧种类 → 新种类（唯一映射面在 <see cref="SurfaceTextureFrame.ToTextureKind"/>）。</summary>
    private SurfaceTextureKind TextureKind => SurfaceTextureFrame.ToTextureKind(Kind);
}
