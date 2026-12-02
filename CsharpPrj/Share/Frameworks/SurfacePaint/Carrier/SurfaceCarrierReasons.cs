#nullable enable

namespace Share.SurfacePaint.Carrier;

/// <summary>
/// 载体相关原因码词表（唯一实现）：所有适配器/裁决共用的受控码在此定义，
/// 适配器不得再写字面量；载体私有码（含载体名的细化码）留在该适配器内并登记语义。
/// <para>格式统一经 <c>UiReason.Format</c>；本类只负责「码」本身。</para>
/// </summary>
public static class SurfaceCarrierReasons
{
    // 写出口准入（SurfaceCarrierAdmission）
    /// <summary>继承父面：不拥有表面、不写像素。</summary>
    public const string InheritedNoWrite = "inherited-no-write";

    /// <summary>平台面：明确不承诺玻璃，不落笔。</summary>
    public const string PlatformNoWrite = "platform-no-write";

    /// <summary>写者为平台原生：像素不归合成/属性通道。</summary>
    public const string PlatformWriterNoWrite = "platform-writer-no-write";

    /// <summary>Composer 的控件不得再写 BackColor。</summary>
    public const string ComposerNoBackColor = "composer-no-backcolor";

    /// <summary>Property 的控件不得再贴切片/位图面。</summary>
    public const string PropertyNoImage = "property-no-image";

    // 目标与出口
    /// <summary>目标不是本载体可识别的对象。</summary>
    public const string TargetNotControl = "target-not-control";

    /// <summary>目标已释放。</summary>
    public const string TargetDisposed = "target-disposed";

    /// <summary>出口未在本载体能力中登记（fail-closed）。</summary>
    public const string OutletUnregistered = "outlet-unregistered";

    /// <summary>契约出口与调用入口不一致。</summary>
    public const string OutletMismatch = "outlet-mismatch";

    // 面与像素
    /// <summary>实心面（无几何像素）。</summary>
    public const string SolidFace = "solid-face";

    /// <summary>预合成不透明（alpha 已被压平）。</summary>
    public const string PrecompositeOpaque = "precomposite-opaque";

    /// <summary>属性出口无法兑现圆角（fail-closed）。</summary>
    public const string BackColorNoCornerRadius = "backcolor-no-corner-radius";

    /// <summary>取到的是父级采样（前缀码，后接细化原因）。</summary>
    public const string SampledParent = "sampled-parent";

    /// <summary>采样不可用（前缀码，后接细化原因）。</summary>
    public const string SampleUnavailable = "sample-unavailable";

    /// <summary>像素来自 face 自带。</summary>
    public const string FacePixels = "face-pixels";

    /// <summary>面没有可用像素。</summary>
    public const string PixelsUnavailable = "pixels-unavailable";

    /// <summary>位图转换失败。</summary>
    public const string BitmapConvertFailed = "bitmap-convert-failed";

    /// <summary>落笔应用失败（前缀码，后接异常名）。</summary>
    public const string ApplyFailed = "apply-failed";

    /// <summary>目标拒绝 alpha 底色。</summary>
    public const string AlphaRejected = "alpha-rejected";

    /// <summary>切片源矩形越界。</summary>
    public const string SourceOutOfBounds = "source-out-of-bounds";

    /// <summary>下方采样被压平（前缀码，后接细化原因）。</summary>
    public const string FlattenedBelow = "flattened-below";

    /// <summary>只用 Below/BackColor 压平。</summary>
    public const string FlattenedBackColor = "flattened-backcolor";

    // 窗口作用域
    /// <summary>face 与目标不在同一窗口。</summary>
    public const string WindowIdMismatch = "window-id-mismatch";

    /// <summary>face 与目标窗口几何不一致。</summary>
    public const string WindowGeometryMismatch = "window-geometry-mismatch";

    /// <summary>face 与目标窗口 DPI 不一致。</summary>
    public const string DpiMismatch = "dpi-mismatch";

    /// <summary>图元未在能力中登记（fail-closed）。</summary>
    public const string PrimitiveUnregistered = "primitive-unregistered";

    /// <summary>绘制契约未声明任何区（不知道写哪些区 ⇒ 拒绝）。</summary>
    public const string ZonesEmpty = "zones-empty";

    /// <summary>出口无法写声明的区（前缀码，后接区名）。</summary>
    public const string ZoneNotWritable = "zone-not-writable";
}
