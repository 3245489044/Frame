#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using MathematicalAlgorithms.Surface;
using ContractFramework.Tokens;
using Share.Conversation.Rendering.Surface;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 影响像素的**全部输入**（卡片面指纹 / 整帧指纹的唯一派生源）。
/// <para>为什么必须收进一个类型：卡片面指纹与整帧指纹曾各自手写字段列表，两处都漏了
/// 「backdrop 版本」与「本帧是否分层」——backdrop 每 2s 换一次、分层被回退关掉时像素确实变了，
/// 但指纹仍相等 ⇒ 交付被判 <c>Unchanged</c>、不失效、不交付，屏上停在旧合成（色块与文字不同步、
/// 关层后整块颜色不切换）。字段列表一旦分散，漏项就是静默的；本类型是唯一字段列表，
/// 两个 <see cref="Token"/> 都由 <see cref="Materialize"/> 派生，禁止调用方再拼字段。</para>
/// <para>负对照由编码方式保证：所有字段按「长度 + 分隔符」写入（<see cref="AppendText"/>），
/// 字符串段不可互相吞并，字段顺序固定 ⇒ 任一输入字段变化必然改变 <see cref="Materialize"/> 文本，
/// 从而改变 <see cref="Token"/>。
/// </para>
/// </summary>
public readonly record struct SurfacePixelInputs
{
    // ── 帧级输入（卡级构造时保持默认值）────────────────────────────────────────
    /// <summary>窗口标识。</summary>
    public string WindowId { get; init; }

    /// <summary>宿主客户区宽（像素）。</summary>
    public int HostWidth { get; init; }

    /// <summary>宿主客户区高（像素）。</summary>
    public int HostHeight { get; init; }

    /// <summary>宿主 DPI。</summary>
    public int HostDpi { get; init; }

    /// <summary>卡在宿主客户区内的 X 偏移（像素；页场切片口径）。</summary>
    public int OffsetX { get; init; }

    /// <summary>卡在宿主客户区内的 Y 偏移（像素；页场切片口径）。</summary>
    public int OffsetY { get; init; }

    /// <summary>窗口级光态令牌（静态；不含指针位置）。</summary>
    public string FrameLightToken { get; init; }

    /// <summary>画质档（影响模糊/降级路径的像素）。</summary>
    public string Quality { get; init; }

    /// <summary>
    /// 交互相位令牌（悬停卡 + 按下态；不含指针坐标）。
    /// <para>必须进整帧指纹：合成模式下 hover/press 没有平台像素，相位变化不改变光斑/卡面，
    /// 若指纹不含它，渲染器会把"相位变了"判成输入等价而丢弃帧。</para>
    /// </summary>
    public string FramePointerStateToken { get; init; }

    /// <summary>页场位图宽（像素；0 ⇒ 无页场）。</summary>
    public int PageFieldWidth { get; init; }

    /// <summary>页场位图高（像素；0 ⇒ 无页场）。</summary>
    public int PageFieldHeight { get; init; }

    /// <summary>帧级 backdrop 令牌（见 <see cref="BackdropTokenOf"/>）。</summary>
    public string FrameBackdropToken { get; init; }

    /// <summary>本帧是否真的分层（累加器建成；false ⇒ 卡面按窗口级背景渲染色）。</summary>
    public bool FrameLayered { get; init; }

    /// <summary>逐卡输入（整帧令牌按 <see cref="Key"/> 排序后拼接，与采集顺序无关）。</summary>
    public IReadOnlyList<SurfacePixelInputs>? Cards { get; init; }

    // ── 卡级输入（整帧构造时由 <see cref="Cards"/> 承载同类实例）────────────────
    /// <summary>卡片键。</summary>
    public string Key { get; init; }

    /// <summary>卡在宿主客户区内的矩形（DIP；原点参与像素）。</summary>
    public Rectangle CardBoundsDip { get; init; }

    /// <summary>面矩形（DIP；含材质 pad 外扩 ⇒ 面尺寸与几何）。</summary>
    public RectangleF FaceBoundsDip { get; init; }

    /// <summary>材质代次（材质指纹：槽参数变化必须重绘）。</summary>
    public string MaterialToken { get; init; }

    /// <summary>材质槽（材质解析失败时仍能区分卡）。</summary>
    public string MaterialSlot { get; init; }

    /// <summary>角色（host | card | nested | leaf）。</summary>
    public string Role { get; init; }

    /// <summary>父链深度（层序参与叠色）。</summary>
    public int Depth { get; init; }

    /// <summary>是否继承父面（继承卡不产面，但遮挡关系改变像素）。</summary>
    public bool Inherited { get; init; }

    /// <summary>本卡实际参与的光令牌（指针命中用动态令牌，否则静态令牌）。</summary>
    public string LightToken { get; init; }

    /// <summary>指针是否命中本卡（命中 ⇒ 光斑位置进令牌）。</summary>
    public bool PointerTouched { get; init; }

    /// <summary>本卡采样到的 backdrop 令牌（裁片版本随帧变化）。</summary>
    public string CardBackdropToken { get; init; }

    /// <summary>本卡产面时是否走了分层裁片。</summary>
    public bool CardLayered { get; init; }

    /// <summary>本卡选层结论的指纹（档位/光学有效值/准入/降级项；玻璃参数变化必须换像素）。</summary>
    public string GlassToken { get; init; }

    /// <summary>本卡实际产面来源（Engine/Cpu/Inherit；换源即换像素，不得复用旧裁片）。</summary>
    public string RenderedKind { get; init; }

    /// <summary>本输入是否代表整帧（由 <see cref="Frame"/> 置位；决定 <see cref="Materialize"/> 写哪一段）。</summary>
    public bool IsFrame { get; init; }

    /// <summary>
    /// 单卡像素输入（**唯一构造入口**）。
    /// </summary>
    /// <param name="card">卡片几何（键/矩形/槽）。</param>
    /// <param name="entry">装饰条目（角色/深度）。</param>
    /// <param name="faceBoundsDip">面矩形（DIP；含 pad，取自 <see cref="Geometry.SurfaceFaceGeometry"/> 正算）。</param>
    /// <param name="light">本卡光态（无 ⇒ 无光）。</param>
    /// <param name="material">已解析材质（无 ⇒ 无材质）。</param>
    /// <param name="pointerTouched">指针是否命中本卡。</param>
    /// <param name="backdrop">本卡实际采样的 backdrop（无 ⇒ 不可用）。</param>
    /// <param name="layered">本卡是否走分层裁片。</param>
    /// <param name="glass">本卡选层结论（玻璃参数与来源都进指纹）。</param>
    /// <param name="renderedKind">本卡实际产面来源（Engine/Cpu/Inherit/unknown）。</param>
    public static SurfacePixelInputs Card(
        SurfaceCardGeometry card,
        SurfaceDecorEntry entry,
        RectangleF faceBoundsDip,
        SurfaceLightState? light,
        ResolvedMaterial? material,
        bool pointerTouched,
        SurfaceTextureFrame? backdrop,
        bool layered,
        SurfaceGlassSpec? glass = null,
        string renderedKind = "unknown")
        => new()
        {
            Key = card.Key,
            CardBoundsDip = card.BoundsDip,
            FaceBoundsDip = faceBoundsDip,
            MaterialToken = material is null ? "no-material" : SurfacePaintSession.FingerprintOf(material),
            MaterialSlot = entry.MaterialSlot,
            Role = entry.Role,
            Depth = entry.Depth,
            Inherited = entry.Inherits,
            LightToken = light is { } value
                ? (pointerTouched ? value.CacheToken : value.StaticCacheToken)
                : "no-light",
            PointerTouched = pointerTouched,
            CardBackdropToken = BackdropTokenOf(backdrop),
            CardLayered = layered,
            GlassToken = GlassTokenOf(glass),
            RenderedKind = string.IsNullOrEmpty(renderedKind) ? "unknown" : renderedKind,
            IsFrame = false,
        };

    /// <summary>
    /// 玻璃选层结论的**唯一指纹载荷**（门键与逐卡指纹共用）。
    /// <para>只取影响像素的字段：档位/光学有效值/染色/准入/内容型降级项；`Reason` 进键以免「同值不同因」假命中。</para>
    /// </summary>
    /// <param name="spec">选层结论（null ⇒ 无玻璃）。</param>
    public static string GlassTokenOf(SurfaceGlassSpec? spec)
    {
        if (spec is null) return "no-glass";

        var writer = new InputTokenWriter(192);
        writer.Text(spec.Tier.ToString())
            .Text(spec.Reason ?? "-")
            .Bool(spec.EmitsBackdrop)
            .Bool(spec.SupportsBlur)
            .Text(spec.Admission.ToString())
            .Text(spec.Fallback.ToString())
            .Double(spec.BlurSigma)
            .Double(spec.RefractStrength)
            .Double(spec.Dispersion)
            .Double(spec.FresnelStrength)
            .Int(spec.TintArgb)
            .Int(spec.OpticsDegrades.Count);
        foreach (var degrade in spec.OpticsDegrades)
        {
            writer.Text(degrade.Key).Text(degrade.Actual);
        }

        return writer.ToString();
    }

    /// <summary>
    /// 整帧像素输入（**唯一构造入口**）：帧级事实 + 逐卡输入。
    /// </summary>
    /// <param name="windowId">窗口标识。</param>
    /// <param name="viewport">窗口视口（尺寸/DPI/偏移/原点）。</param>
    /// <param name="light">窗口级光态。</param>
    /// <param name="quality">画质档文本（<c>gather.Budget.Quality.ToString()</c>）。</param>
    /// <param name="pointerStateToken">交互相位令牌（悬停卡 + 按下态；非空）。</param>
    /// <param name="pageField">页场位图（可空）。</param>
    /// <param name="backdrop">本帧窗口级 backdrop（可空）。</param>
    /// <param name="layered">本帧是否真的分层。</param>
    /// <param name="cards">逐卡输入。</param>
    public static SurfacePixelInputs Frame(
        string windowId,
        SurfaceViewport viewport,
        SurfaceLightState? light,
        string quality,
        string pointerStateToken,
        Bitmap? pageField,
        SurfaceTextureFrame? backdrop,
        bool layered,
        IEnumerable<SurfacePixelInputs> cards)
        => new()
        {
            IsFrame = true,
            WindowId = windowId,
            HostWidth = viewport.HostWidth,
            HostHeight = viewport.HostHeight,
            HostDpi = viewport.HostDpi,
            OffsetX = viewport.OffsetX,
            OffsetY = viewport.OffsetY,
            FrameLightToken = light is { } value ? value.StaticCacheToken : "no-light",
            Quality = quality,
            FramePointerStateToken = pointerStateToken,
            PageFieldWidth = pageField?.Width ?? 0,
            PageFieldHeight = pageField?.Height ?? 0,
            FrameBackdropToken = BackdropTokenOf(backdrop),
            FrameLayered = layered,
            Cards = cards as IReadOnlyList<SurfacePixelInputs> ?? cards.ToArray(),
        };

    /// <summary>backdrop 令牌（种类 + 版本 + 覆盖区 + DPI；版本是「换了 backdrop」的唯一事实）。</summary>
    /// <param name="backdrop">背景纹理帧（可空）。</param>
    public static string BackdropTokenOf(SurfaceTextureFrame? backdrop)
    {
        if (backdrop is null) return "no-backdrop";
        var coverage = backdrop.Coverage;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}:{1}:{2:F3},{3:F3},{4:F3},{5:F3}@{6}",
            backdrop.Kind, backdrop.Version, coverage.X, coverage.Y, coverage.Width, coverage.Height,
            backdrop.Dpi);
    }

    /// <summary>指纹（SHA256；由 <see cref="Materialize"/> 派生）。</summary>
    public string Token() => SurfaceFrameContract.Fingerprint(Materialize());

    /// <summary>
    /// 指纹载荷文本（**唯一字段列表**）：帧段只在 <see cref="IsFrame"/> 时写入，卡段逐卡写入。
    /// <para>公开只用于负对照取证（改动任一字段 ⇒ 文本必变）；生产判定只读 <see cref="Token"/>。</para>
    /// </summary>
    public string Materialize()
    {
        var writer = new InputTokenWriter(512);
        if (IsFrame)
        {
            writer.Text(WindowId)
                .Int(HostWidth)
                .Int(HostHeight)
                .Int(HostDpi)
                .Int(OffsetX)
                .Int(OffsetY)
                .Text(FrameLightToken)
                .Text(Quality)
                .Text(FramePointerStateToken)
                .Int(PageFieldWidth)
                .Int(PageFieldHeight)
                .Text(FrameBackdropToken)
                .Bool(FrameLayered)
                .Int(Cards?.Count ?? 0);
            if (Cards is { Count: > 0 } cards)
            {
                foreach (var card in cards.OrderBy(item => item.Key, StringComparer.Ordinal))
                {
                    AppendCard(writer, card);
                }
            }

            return writer.ToString();
        }

        AppendCard(writer, this);
        return writer.ToString();
    }

    private static void AppendCard(InputTokenWriter writer, SurfacePixelInputs card)
    {
        writer.Text(card.Key)
            .Int(card.CardBoundsDip.X)
            .Int(card.CardBoundsDip.Y)
            .Int(card.CardBoundsDip.Width)
            .Int(card.CardBoundsDip.Height)
            .Double(card.FaceBoundsDip.X)
            .Double(card.FaceBoundsDip.Y)
            .Double(card.FaceBoundsDip.Width)
            .Double(card.FaceBoundsDip.Height)
            .Text(card.MaterialToken)
            .Text(card.MaterialSlot)
            .Text(card.Role)
            .Int(card.Depth)
            .Bool(card.Inherited)
            .Text(card.LightToken)
            .Bool(card.PointerTouched)
            .Text(card.CardBackdropToken)
            .Bool(card.CardLayered)
            .Text(card.GlassToken)
            .Text(card.RenderedKind);
    }
}
