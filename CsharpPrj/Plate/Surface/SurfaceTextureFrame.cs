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

    /// <summary>
    /// 背板像素足以支撑方向性光学：采样层上测得足够比例的相邻细节（折射/色散/模糊均可兑现）。
    /// <para>判据是背板自身的结构证据，不是「有没有控件」——本代背板 = 声明页场，控件层不参与。</para>
    /// </summary>
    Present = 1,

    /// <summary>
    /// 内容层为空。本代背板 = 声明页场：页场不可得属**供给轴**（帧显式不可用 + <c>backdrop.state</c>），
    /// 内容轴不据此判 <c>Empty</c>；保留该值只用于词表闭合与旧载体上报。
    /// </summary>
    Empty = 2,

    /// <summary>背板层与页底色零像素差分（平坦；<c>blur(flat)=flat</c>）。</summary>
    Flat = 3,

    /// <summary>
    /// 低频内容态：背板层有可卷积结构，但**方向性细节不足**（相邻采样对的细节占比低于阈值）。
    /// <para>只兑现模糊（blur）；折射/色散需要方向性细节，此时不可兑现 ⇒ 必须摘除。
    /// 它**不是**「有内容」：日志与诊断的措辞只能是 <c>lowfreq</c>。</para>
    /// </summary>
    LowFrequency = 4,
}

/// <summary>
/// 背景源的**显式封闭状态**（与「来源种类」分离：状态说明能不能等，种类说明等到什么）。
/// <para>只有 <see cref="Unavailable"/> 是降档依据；<see cref="NotRequested"/> / <see cref="InProgress"/>
/// 是等待态，不得据此扣档，也不得据此冒充已有像素。</para>
/// </summary>
public enum SurfaceSourceState
{
    /// <summary>不可用（无来源 / 无捕获许可 / 显式失败）。缺省值 = fail-closed。</summary>
    Unavailable = 0,

    /// <summary>未请求（宿主从未声明要背板）。可等待，不扣档。</summary>
    NotRequested = 1,

    /// <summary>进行中（采集/合成尚未产出）。可等待，不扣档。</summary>
    InProgress = 2,

    /// <summary>可用（有真实内容源）。</summary>
    Available = 3,
}

/// <summary>
/// 来源状态的**唯一判定点**（状态推导与档位上限都只在这里）。
/// <para>别处不得再对 <see cref="SurfaceTextureKind.None"/> 分支推断「有没有来源」或「可不可等」——
/// 那正是「采集进行中」与「来源不可用」被同一个 <c>Kind=None</c> 混淆的成因。</para>
/// </summary>
public static class SurfaceSourceStateRules
{
    /// <summary>「进行中」的受控原因码（采集侧声明可等待时使用；与「不可用」区分）。</summary>
    public const string TokenPending = "source-pending";

    /// <summary>「未请求」的受控原因码（宿主从未声明要背板时使用）。</summary>
    public const string TokenNotRequested = "source-not-requested";

    /// <summary>「不可用」的受控原因码（与既有 <c>backdrop-unavailable</c> 同值）。</summary>
    public const string TokenUnavailable = "backdrop-unavailable";

    /// <summary>
    /// 判定来源状态（**唯一推导**）：有载荷即可用；无载荷只按受控原因码区分等待态与不可用，
    /// 未标识的一律按不可用（fail-closed，不以「没信息」冒充「可以等」）。
    /// </summary>
    /// <param name="kind">来源种类。</param>
    /// <param name="reason">来源原因码（成功帧为空）。</param>
    public static SurfaceSourceState Of(SurfaceTextureKind kind, string? reason)
    {
        if (kind != SurfaceTextureKind.None) return SurfaceSourceState.Available;
        if (string.Equals(reason, TokenPending, StringComparison.Ordinal)) return SurfaceSourceState.InProgress;
        if (string.Equals(reason, TokenNotRequested, StringComparison.Ordinal)) return SurfaceSourceState.NotRequested;
        return SurfaceSourceState.Unavailable;
    }

    /// <summary>是否等待态（未请求 / 进行中）：等待态不得作为降档依据。</summary>
    /// <param name="state">来源状态。</param>
    public static bool IsWaitable(this SurfaceSourceState state)
        => state is SurfaceSourceState.NotRequested or SurfaceSourceState.InProgress;

    /// <summary>
    /// 状态 → 降级码（**唯一映射**）：只有「不可用」给出已登记码 <see cref="TokenUnavailable"/>；
    /// 等待态与可用态返回空串——**等待不是降级**，不得让降级清单在正常等待时长出条目。
    /// <para>调用方按返回值是否为空决定是否入降级清单；禁再把帧的 <c>Reason</c> 当码名推进去
    /// （<c>Reason</c> 只做不可用时的细节/状态 token，不是码位）。</para>
    /// </summary>
    /// <param name="state">来源状态。</param>
    public static string DegradeCodeOf(SurfaceSourceState state)
        => state == SurfaceSourceState.Unavailable ? TokenUnavailable : string.Empty;

    /// <summary>
    /// 状态 × 种类 → 玻璃档上限；<c>null</c> = 未判定（等待态），不参与扣档。
    /// <para>只有 <see cref="SurfaceSourceState.Unavailable"/> 得到 <see cref="GlassTier.Unsupported"/>；
    /// 种类 → 档仍只有 <see cref="SurfaceTextureFrame.MaxTierOf"/> 一份映射。</para>
    /// </summary>
    /// <param name="state">来源状态。</param>
    /// <param name="kind">来源种类。</param>
    public static GlassTier? MaxTierOf(SurfaceSourceState state, SurfaceTextureKind kind) => state switch
    {
        SurfaceSourceState.Available => SurfaceTextureFrame.MaxTierOf(kind),
        SurfaceSourceState.Unavailable => GlassTier.Unsupported,
        _ => null,
    };
}

/// <summary>
/// 内容层事实的**词表与派生谓词**（判定点已上移为采集侧结构化字段，见 <see cref="SurfaceTextureFrame.ContentState"/>）。
/// <para>不再提供「原因码字符串 → 内容态」的桥：同一事实只能由一个写者写入，跨层字面量会让新增内容态漏改一处。</para>
/// </summary>
public static class SurfaceBackdropContentRules
{
    /// <summary>内容态 → 机器词（小写、无空格；用于帧 Detail 与诊断行）。</summary>
    /// <param name="content">内容层状态。</param>
    public static string TokenOf(SurfaceBackdropContent content) => content switch
    {
        SurfaceBackdropContent.Present => "present",
        SurfaceBackdropContent.Empty => "empty",
        SurfaceBackdropContent.Flat => "flat",
        SurfaceBackdropContent.LowFrequency => "lowfreq",
        _ => "unknown",
    };

    /// <summary>内容层是否为空或平坦（= 依赖背板像素的光学项必须全部摘除）。</summary>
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
    /// <summary>来源的显式状态（推导只有一份：<see cref="SurfaceSourceStateRules.Of"/>）。</summary>
    public SurfaceSourceState State => SurfaceSourceStateRules.Of(Kind, Reason);

    /// <summary>是否有真实内容源（= 状态可用；等待态不是可用）。</summary>
    public bool Available => State == SurfaceSourceState.Available;

    /// <summary>是否等待态（未请求 / 进行中）：调用方必须等待，不得据此降级或冒充有像素。</summary>
    public bool Awaiting => State.IsWaitable();

    /// <summary>
    /// 内容层的像素事实（**单写者 = 采集侧**，分类见 <c>SurfaceBackdropContentClassifier</c>）。
    /// <para>与 <see cref="Available"/> 是两个事实：<c>Available=false</c> 只说明没有载荷，
    /// 内容为空/平坦（<see cref="SurfaceBackdropContent.Empty"/> / <see cref="SurfaceBackdropContent.Flat"/>）
    /// 时玻璃仍可画，只摘掉依赖背板像素的光学项。<see cref="SurfaceBackdropContent.Unknown"/> = 未判定，不据此降级。</para>
    /// </summary>
    public SurfaceBackdropContent ContentState { get; init; } = SurfaceBackdropContent.Unknown;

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
        SurfaceSourceStateRules.TokenUnavailable);

    /// <summary>采集进行中（可等待；**不得**据此扣档，也不得冒充有像素）。</summary>
    public static readonly SurfaceTextureFrame Pending = new(
        SurfaceTextureKind.None,
        new SurfaceLightCoverage(0f, 0f, 1f, 1f),
        96,
        0f,
        0f,
        0L,
        null,
        string.Empty,
        SurfaceSourceStateRules.TokenPending);

    /// <summary>宿主未请求背板（可等待；不扣档，但也不得产出 backdrop 像素）。</summary>
    public static readonly SurfaceTextureFrame NotRequested = new(
        SurfaceTextureKind.None,
        new SurfaceLightCoverage(0f, 0f, 1f, 1f),
        96,
        0f,
        0f,
        0L,
        null,
        string.Empty,
        SurfaceSourceStateRules.TokenNotRequested);

    /// <summary>
    /// 该来源可达的玻璃上限；<c>null</c> = 未判定（等待态），不参与扣档。
    /// <para>只有「不可用」得到 <see cref="GlassTier.Unsupported"/>；「进行中」不得被读成不可达。</para>
    /// </summary>
    public GlassTier? MaxTier => SurfaceSourceStateRules.MaxTierOf(State, Kind);

    /// <summary>
    /// 背景源种类 → 玻璃档上限（**唯一映射表**：<see cref="SurfaceBackdropFrame.MaxTier"/> 也转调本方法）。
    /// <para>新增/改名来源只改这里；别处再写一份 switch 即第二真值。</para>
    /// </summary>
    /// <param name="kind">背景源种类。</param>
    public static GlassTier MaxTierOf(SurfaceTextureKind kind)
        => kind == SurfaceTextureKind.None
            ? GlassTier.Unsupported
            : SurfaceTierCompat.FromOrder(SurfaceTierCapTable.Current.BackdropOrder(kind));

    /// <summary>
    /// 载体词表种类 → 帧种类（**唯一映射表**）：HTML 声明与旧类型兼容面都转调本方法。
    /// <para>双射：<c>EngineScene</c> 不折成 <c>EngineTexture</c>；新增来源只改这里。</para>
    /// <para>新来源（页场/父面板合成/整窗合成/桌面）映射到语义最近的帧种类而不是 <c>None</c>：
    /// 落 <c>None</c> 会被读成「无来源」并把玻璃档压到 <c>Unsupported</c>。</para>
    /// </summary>
    /// <param name="kind">载体词表来源种类。</param>
    public static SurfaceTextureKind ToTextureKind(SurfaceBackdropKind kind) => kind switch
    {
        SurfaceBackdropKind.PageContent => SurfaceTextureKind.PageContent,
        SurfaceBackdropKind.ParentSnapshot => SurfaceTextureKind.ParentSnapshot,
        SurfaceBackdropKind.ScreenCapture => SurfaceTextureKind.ScreenCapture,
        SurfaceBackdropKind.EngineTexture => SurfaceTextureKind.EngineTexture,
        SurfaceBackdropKind.EngineScene => SurfaceTextureKind.EngineScene,
        // 页场 = 页内内容层，档位上限与 PageContent 同族。
        SurfaceBackdropKind.PageField => SurfaceTextureKind.PageContent,
        // 父面板/整窗合成 = 控件树快照，档位上限与 ParentSnapshot 同族。
        SurfaceBackdropKind.ParentComposite => SurfaceTextureKind.ParentSnapshot,
        SurfaceBackdropKind.WindowComposite => SurfaceTextureKind.ParentSnapshot,
        // 桌面捕获 = 逐像素屏幕内容，档位上限与 ScreenCapture 同族。
        SurfaceBackdropKind.Desktop => SurfaceTextureKind.ScreenCapture,
        _ => SurfaceTextureKind.None,
    };
}

/// <summary>
/// 过渡适配：旧 <see cref="SurfaceBackdropFrame"/> 与 <see cref="SurfaceTextureFrame"/> 互转（兼容面，保留一个版本）。
/// <para>新代码一律用 <see cref="SurfaceTextureFrame"/>；生产路径转换调用点由 SurfaceChainSingle 棘轮
/// <c>BackdropTypeAdapterCalls</c> 钉为 0（只减不增）。</para>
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
            frame.Detail)
        {
            // 内容事实按字段转发：适配器不再参与「内容态」的推导（单写者 = 采集侧）。
            ContentState = frame.ContentState,
        };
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
            frame.Detail)
        {
            ContentState = frame.ContentState,
        };
    }

    /// <summary>旧种类 → 新种类（兼容面转发；唯一映射表在 <see cref="SurfaceTextureFrame.ToTextureKind"/>）。</summary>
    /// <param name="kind">旧背景源种类。</param>
    public static SurfaceTextureKind ToTextureKind(SurfaceBackdropKind kind)
        => SurfaceTextureFrame.ToTextureKind(kind);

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
