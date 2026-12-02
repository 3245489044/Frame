#nullable enable

namespace Ui.Vocabulary;

/// <summary>
/// 换肤通道（**唯一身份**）：谁出像素。原 <c>SurfaceChannelKind</c> / <c>UiPipelineChannel</c> 合并于此。
/// </summary>
public enum UiPipelineChannel
{
    /// <summary>owner-draw：像素由窗口帧/合成器提供，材质必须挂载。</summary>
    OwnerDraw = 0,

    /// <summary>属性通道：材质投影器接管 BackColor 等属性，不要求绘制材质。</summary>
    Property = 1,

    /// <summary>不在任何换肤通道（永不换肤）。</summary>
    Unsupported = 2,
}

/// <summary>
/// 控件族策略词（**唯一身份**）：原 <c>SurfaceStrategy</c> / <c>UiControlStrategy</c> 合并于此。
/// </summary>
public enum UiControlStrategy
{
    /// <summary>宿主自绘容器（Panel 等）。</summary>
    OwnerDrawContainer = 0,

    /// <summary>属性通道（TextBox/Button/ListView 等原生 HWND）。</summary>
    PropertyFace = 1,

    /// <summary>原生 NC chrome，本批不接管。</summary>
    NativeSubclass = 2,

    /// <summary>后续批次接管绘制的原生控件。</summary>
    CustomPaint = 3,

    /// <summary>继承父级表面（SplitterPanel）。</summary>
    InheritParent = 4,

    /// <summary>明确不支持（ToolStrip/滚动条等）。</summary>
    Unsupported = 5,
}

/// <summary>
/// 面的 alpha 处理方式（**唯一身份**）：原 <c>SurfaceAlphaHandling</c> / <c>UiAlphaHandling</c> 合并于此。
/// </summary>
public enum UiAlphaHandling
{
    /// <summary>保留声明 alpha（面可透，交给合成/上屏链）。</summary>
    Preserve = 0,

    /// <summary>宿主预合成成 A=255（面不可透；解析期按不透明值域放行）。</summary>
    PrecompositeOpaque = 1,

    /// <summary>面不可表达（该通道没有任何可用实心面图元）。</summary>
    Unavailable = 2,
}

/// <summary>
/// 载体对图元的兑现等级（**唯一身份**）：原 <c>SurfaceBackdropAdmission</c> / <c>UiCarrierAdmission</c> 合并于此。
/// <para>数值沿用框架侧定义（Unknown=0 / Unsupported=1 / Emulated=2 / Supported=3）。</para>
/// </summary>
public enum UiCapabilityLevel
{
    /// <summary>未判定（载体/通道未声明）；与「不支持」是两个事实。</summary>
    Unknown = 0,

    /// <summary>该载体做不到（本槽在该载体上不成立）。</summary>
    Unsupported = 1,

    /// <summary>近似兑现（计入，但必须记降级）。</summary>
    Emulated = 2,

    /// <summary>原生兑现。</summary>
    Supported = 3,
}

/// <summary>真玻璃分层（**唯一身份**）：原 <c>GlassTier</c> 迁入；<see cref="Unsupported"/> = 未达层。</summary>
public enum UiGlassTier
{
    /// <summary>未达任何玻璃层（不得伪装）。</summary>
    Unsupported = -1,

    /// <summary>页内真模糊（内容自身可被模糊）。</summary>
    T0 = 0,

    /// <summary>整窗 DWM 材料。</summary>
    T1 = 1,

    /// <summary>快照毛玻璃（父级/窗口快照 + 模糊）。</summary>
    T2 = 2,

    /// <summary>逐像素桌面透明（分层窗口 + 捕获）。</summary>
    T3 = 3,

    /// <summary>3D 场景玻璃（引擎合成）。</summary>
    T4 = 4,
}

/// <summary>兑现计算路径（**唯一身份**）：原 <c>SurfaceGlassCompute</c> 迁入；值域与 <c>carrier.compute</c> 键同词。</summary>
public enum UiGlassCompute
{
    /// <summary>GDI+ 离屏自绘（<c>CpuSurfaceBackend</c>）。</summary>
    Cpu = 0,

    /// <summary>引擎帧泵（<c>SurfaceEngineFramePump</c>）。</summary>
    Engine = 1,

    /// <summary>CSS 投影（<c>backdrop-filter</c>）。</summary>
    Css = 2,
}

/// <summary>背后内容来源（**唯一身份**）：原 <c>SurfaceBackdropKind</c> 迁入；玻璃的「真」取决于它。</summary>
public enum UiBackdropKind
{
    /// <summary>无来源（显式不可用）。</summary>
    None = 0,

    /// <summary>页内内容（HTML <c>backdrop-filter</c> 的定位区）。</summary>
    PageContent = 1,

    /// <summary>父级表面快照（WinForms 子树截图）。</summary>
    ParentSnapshot = 2,

    /// <summary>屏幕捕获（逐像素桌面透明）。</summary>
    ScreenCapture = 3,

    /// <summary>引擎背景纹理（离屏 RT）。</summary>
    EngineTexture = 4,

    /// <summary>引擎场景（3D 场景玻璃）。</summary>
    EngineScene = 5,

    /// <summary>声明页场（窗口的页面场切片；无控件内容）。</summary>
    PageField = 6,

    /// <summary>父面板合成（控件所在父容器的子树快照）。</summary>
    ParentComposite = 7,

    /// <summary>整窗合成（窗口客户区的控件树快照）。</summary>
    WindowComposite = 8,

    /// <summary>桌面捕获（逐像素桌面透明）。</summary>
    Desktop = 9,
}

/// <summary>
/// 表面域原因码的**唯一格式化出口**（Code + 可选 Cause）。
/// <para>为什么必须单源：原因码被日志、健康行、测试断言同时读取；各处手写 <c>+ ":" +</c> 会让
/// 「同一失败两种文本」重新出现（<c>alpha-opaque-only</c> vs <c>alpha-opaque-only:outlet=…</c>）。</para>
/// </summary>
public static class UiReason
{
    /// <summary>Code 与 Cause 的分隔符（唯一）。</summary>
    public const char Separator = ':';

    /// <summary>拼装原因码：<paramref name="cause"/> 为空 ⇒ 只返回 Code（不产出悬空分隔符）。</summary>
    /// <param name="code">受控码（不含分隔符）。</param>
    /// <param name="cause">可选的细化因子（如 <c>outlet=bitmap-face</c>）。</param>
    public static string Format(string code, string? cause = null)
        => string.IsNullOrEmpty(cause) ? code : code + Separator + cause;
}

/// <summary>
/// 背板来源声明词 → 唯一取值域（**唯一解析点**）：机制层不得再各自写一张 <c>word ⇒ kind</c> 的 switch
/// （那样新增来源要改两处，漏改即静默落 <see cref="UiBackdropKind.None"/>）。
/// </summary>
public static class UiBackdropWords
{
    /// <summary>解析声明词；未声明/未知词 ⇒ <see cref="UiBackdropKind.None"/>（调用方显式判「未声明」）。</summary>
    /// <param name="word">声明词（大小写与首尾空白不敏感）。</param>
    public static UiBackdropKind Parse(string? word) => (word ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "page-content" => UiBackdropKind.PageContent,
        "parent-snapshot" => UiBackdropKind.ParentSnapshot,
        "screen-capture" => UiBackdropKind.ScreenCapture,
        "engine-texture" => UiBackdropKind.EngineTexture,
        "engine-scene" => UiBackdropKind.EngineScene,
        "pagefield" or "page-field" => UiBackdropKind.PageField,
        "parent-composite" => UiBackdropKind.ParentComposite,
        "window-composite" => UiBackdropKind.WindowComposite,
        "desktop" => UiBackdropKind.Desktop,
        _ => UiBackdropKind.None,
    };
}

/// <summary>
/// alpha 裁决（**唯一实现**）：面能力（可用性 × 是否接受 alpha）→ 处理方式。
/// <para>原先这份规则在 Card 契约层（<c>UiAlphaPolicyRules</c>）单独存在，Frame 解析器又另写调用面；
/// 下沉到词表后 Card 与 Frame 共用同一实现，机制层只承载结果。</para>
/// </summary>
public static class UiAlphaRules
{
    /// <summary>原因码：该通道面图元只接受不透明值（alpha 被预合成）。</summary>
    public const string ReasonOpaqueOnly = "alpha-opaque-only";

    /// <summary>唯一裁决：面是否可用 × 实心面是否接受 alpha。</summary>
    /// <param name="faceAvailable">该通道是否至少有一个可用的 fill/gradient 图元。</param>
    /// <param name="faceAcceptsAlpha">该通道的实心面图元是否全部接受 alpha 值域（任一受限即视为不可透）。</param>
    public static UiAlphaHandling Decide(bool faceAvailable, bool faceAcceptsAlpha)
        => !faceAvailable
            ? UiAlphaHandling.Unavailable
            : faceAcceptsAlpha ? UiAlphaHandling.Preserve : UiAlphaHandling.PrecompositeOpaque;
}

/// <summary>兑现判据（**唯一实现**）：<see cref="UiCapabilityLevel.Emulated"/> 计入；<see cref="UiCapabilityLevel.Unknown"/> 不据此否决。</summary>
public static class UiCapabilityRules
{
    /// <summary>该兑现等级是否被接受（<c>emulated</c> 计入，调用方必须记降级）。</summary>
    /// <param name="level">兑现等级。</param>
    public static bool Admits(this UiCapabilityLevel level)
        => level is UiCapabilityLevel.Supported or UiCapabilityLevel.Emulated;
}
