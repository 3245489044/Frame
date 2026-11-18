#nullable enable

using System;
using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Eval;

/// <summary>单 tile 求值结果的三态（禁静默：拒绝必须带原因码）。</summary>
public enum SurfaceEvalTileStatus
{
    /// <summary>已产出完整像素（长度 = stride × 高，覆盖整个像素矩形）。</summary>
    Composed = 0,

    /// <summary>无有效体积项（全部退化为恒等）：调用方回退到已烘面路径，不算求值。</summary>
    Skipped = 1,

    /// <summary>拒绝求值（数据不可用/超出实现能力）：调用方 fail-fast，不得当作空结果吞掉。</summary>
    Rejected = 2,
}

/// <summary>
/// 合成结果的像素格式。**α 语义在这里写死，两个出口（端口实现 / 内核单像素出口）都只能按这一份**：
/// <para><b>α = 1 − T</b>（T = 该像素沿视线的透射率，取值 0..1）。α=0 ⇒ 全透（已烘像素原样透出），
/// α=1 ⇒ 全遮挡（合成色完全覆盖）。<b>禁恒写 255</b>：那会把 D≥2 tile 内的已烘卡面（文字/描边/贴图）
/// 整块替换成「背景 × T + tint × α」。</para>
/// <para><b>通道口径 = 预乘 sRGB</b>：<c>SrgbRgba8</c> 的 R/G/B 是已乘 α/255 的值，因为上屏载体是
/// <c>Format32bppPArgb</c> 且以 <c>SourceOver</c> 叠加——直通色写进 PArgb 会过亮。
/// 求值端口的写入点一律经 <see cref="SurfaceEvalAlpha"/>（α 取整与预乘各只有一处）。</para>
/// </summary>
public enum SurfaceEvalPixelFormat
{
    /// <summary>RGBA 四通道 float32（线性光；每像素 16 字节）。</summary>
    LinearRgbaF32 = 0,

    /// <summary>RGBA 8 位（仅当实现被迫提前编码时使用；会引入量化差）。α 与预乘口径见类型注释。</summary>
    SrgbRgba8 = 1,
}

/// <summary>
/// α 通道的唯一换算（<see cref="SurfaceEvalPixelFormat"/> 的语义实现）：<c>α = 1 − T</c> + 预乘 sRGB。
/// </summary>
public static class SurfaceEvalAlpha
{
    /// <summary>透射率 → 8 位覆盖（<c>α = round(255·(1 − T))</c>；非有限/越界按 0/1 夹取）。</summary>
    public static byte Coverage(float transmittance)
    {
        var coverage = 1f - Math.Clamp(float.IsFinite(transmittance) ? transmittance : 0f, 0f, 1f);
        return (byte)Math.Clamp((int)MathF.Round(coverage * 255f), 0, 255);
    }

    /// <summary>sRGB 直通通道 → 预乘通道（<c>round(channel·α/255)</c>；只此一处取整）。</summary>
    public static byte Premultiply(byte channel, byte coverage)
        => (byte)((channel * coverage + 127) / 255);
}

/// <summary>
/// 一次求值调用的全部入参：**tile + 有序体积段 + 背景采样口 + 光学参数**。
/// <para><b>有序</b>：体积下标是全局 z 序的子序列（体积表已排定），实现端不得重排、不得跨 tile 复用。</para>
/// <para>ref struct：只为调用期借用体积表切片，不复制、不分配；实现端不得把任何切片保存到调用之后。</para>
/// </summary>
public readonly ref struct SurfaceEvalTileRequest
{
    private readonly int _tileIndex;
    private readonly SurfaceEvalPixelRect _pixelBounds;
    private readonly float _dpiScale;
    private readonly SurfaceVolumeTable _table;
    private readonly ReadOnlySpan<int> _volumeIndices;
    private readonly ISurfaceEvalBackdrop? _backdrop;
    private readonly float _sigmaPerDepthDip;
    private readonly float _incidentSinTheta;
    private readonly SurfaceEvalGlassProfile _glassProfile;

    /// <summary>构造一次 tile 求值请求（结构校验 fail-fast）。</summary>
    /// <param name="tileIndex">tile 下标（行主序）。</param>
    /// <param name="pixelBounds">本 tile 的设备像素矩形（已与视口求交）。</param>
    /// <param name="dpiScale">像素 / DIP（须为有限正数）。</param>
    /// <param name="table">体积表（数据真源；实现端只读）。</param>
    /// <param name="volumeIndices">有序体积下标（非空；顺序即求值序）。</param>
    /// <param name="backdrop">背景采样口（null ⇒ 由实现使用其兜底背景）。</param>
    /// <param name="sigmaPerDepthDip">深度→核宽系数（0 = 不做深度模糊）。</param>
    /// <param name="incidentSinTheta">视线入射角正弦（[0,1]；0 = 正视）。</param>
    /// <param name="glassProfile">玻璃像素尺度（默认全 0 = 不做边缘折射/色散）。</param>
    public SurfaceEvalTileRequest(
        int tileIndex,
        SurfaceEvalPixelRect pixelBounds,
        float dpiScale,
        SurfaceVolumeTable table,
        ReadOnlySpan<int> volumeIndices,
        ISurfaceEvalBackdrop? backdrop,
        float sigmaPerDepthDip,
        float incidentSinTheta,
        SurfaceEvalGlassProfile glassProfile = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (!(dpiScale > 0f) || !float.IsFinite(dpiScale))
            throw new ArgumentOutOfRangeException(nameof(dpiScale), $"DPI 缩放必须为有限正数（{dpiScale}）");
        if (volumeIndices.IsEmpty)
            throw new ArgumentException("求值请求必须至少含一个体积下标", nameof(volumeIndices));
        if (pixelBounds.IsEmpty)
            throw new ArgumentException($"tile {tileIndex} 像素矩形为空", nameof(pixelBounds));
        if (!float.IsFinite(sigmaPerDepthDip) || sigmaPerDepthDip < 0f)
            throw new ArgumentOutOfRangeException(nameof(sigmaPerDepthDip), $"核宽系数非法（{sigmaPerDepthDip}）");
        if (!float.IsFinite(incidentSinTheta) || incidentSinTheta < 0f || incidentSinTheta > 1f)
            throw new ArgumentOutOfRangeException(nameof(incidentSinTheta), $"入射角正弦须在 [0,1]（{incidentSinTheta}）");

        _tileIndex = tileIndex;
        _pixelBounds = pixelBounds;
        _dpiScale = dpiScale;
        _table = table;
        _volumeIndices = volumeIndices;
        _backdrop = backdrop;
        _sigmaPerDepthDip = sigmaPerDepthDip;
        _incidentSinTheta = incidentSinTheta;
        _glassProfile = glassProfile;
    }

    /// <summary>本 tile 的下标（行主序）。</summary>
    public int TileIndex => _tileIndex;

    /// <summary>本 tile 的设备像素矩形。</summary>
    public SurfaceEvalPixelRect PixelBounds => _pixelBounds;

    /// <summary>本 tile 的像素数（= 结果缓冲的像素个数）。</summary>
    public int PixelCount => (int)_pixelBounds.Area;

    /// <summary>像素 / DIP。</summary>
    public float DpiScale => _dpiScale;

    /// <summary>体积表（体积字段/候选表/事件表的唯一真源）。</summary>
    public SurfaceVolumeTable Table => _table;

    /// <summary>有序体积下标（全局 z 序子序列；取值域是 <c>Table.Volumes</c>）。</summary>
    public ReadOnlySpan<int> VolumeIndices => _volumeIndices;

    /// <summary>背景采样口（可为 null：实现使用自身兜底背景）。</summary>
    public ISurfaceEvalBackdrop? Backdrop => _backdrop;

    /// <summary>深度→核宽系数（1/DIP）。</summary>
    public float SigmaPerDepthDip => _sigmaPerDepthDip;

    /// <summary>视线入射角正弦。</summary>
    public float IncidentSinTheta => _incidentSinTheta;

    /// <summary>玻璃像素尺度（边缘折射/色散的换算参数；全 0 = 不做边缘效应）。</summary>
    public SurfaceEvalGlassProfile GlassProfile => _glassProfile;
}

/// <summary>
/// 一个 tile 的合成结果：像素所有权归实现端（按结果生命周期），调用方只读并立即落笔。
/// </summary>
public readonly struct SurfaceEvalTileResult
{
    private SurfaceEvalTileResult(
        SurfaceEvalTileStatus status,
        SurfaceEvalPixelFormat format,
        ReadOnlyMemory<byte> pixels,
        int width,
        int height,
        int strideBytes,
        string? reason)
    {
        Status = status;
        Format = format;
        Pixels = pixels;
        Width = width;
        Height = height;
        StrideBytes = strideBytes;
        Reason = reason;
    }

    /// <summary>结果三态。</summary>
    public SurfaceEvalTileStatus Status { get; }

    /// <summary>像素格式（<see cref="SurfaceEvalTileStatus.Composed"/> 时有意义）。</summary>
    public SurfaceEvalPixelFormat Format { get; }

    /// <summary>像素字节（长度 = <see cref="StrideBytes"/> × <see cref="Height"/>）。</summary>
    public ReadOnlyMemory<byte> Pixels { get; }

    /// <summary>结果宽（像素）。</summary>
    public int Width { get; }

    /// <summary>结果高（像素）。</summary>
    public int Height { get; }

    /// <summary>行字节数。</summary>
    public int StrideBytes { get; }

    /// <summary>拒绝原因码（<see cref="SurfaceEvalTileStatus.Rejected"/> 时非空）。</summary>
    public string? Reason { get; }

    /// <summary>已合成结果（结构校验：缓冲必须覆盖整 tile）。</summary>
    /// <param name="pixels">像素字节。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="width">宽（像素）。</param>
    /// <param name="height">高（像素）。</param>
    /// <param name="strideBytes">行字节数（≥ 宽 × 每像素字节）。</param>
    public static SurfaceEvalTileResult Composed(
        ReadOnlyMemory<byte> pixels, SurfaceEvalPixelFormat format, int width, int height, int strideBytes)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"结果尺寸非法（{width}×{height}）");
        if (strideBytes < width * BytesPerPixel(format))
            throw new ArgumentOutOfRangeException(nameof(strideBytes), $"行字节数 {strideBytes} 小于宽 × 每像素字节");
        if (pixels.Length < strideBytes * height)
            throw new ArgumentException("像素缓冲不足一个 tile（stride × 高）", nameof(pixels));

        return new SurfaceEvalTileResult(
            SurfaceEvalTileStatus.Composed, format, pixels, width, height, strideBytes, null);
    }

    /// <summary>无有效体积项（调用方走已烘面路径）。</summary>
    public static SurfaceEvalTileResult Skipped { get; } = new(
        SurfaceEvalTileStatus.Skipped, SurfaceEvalPixelFormat.LinearRgbaF32,
        ReadOnlyMemory<byte>.Empty, 0, 0, 0, null);

    /// <summary>拒绝求值（原因码必须可复算，例如 <c>volume-table-missing</c>）。</summary>
    /// <param name="reason">原因码（非空）。</param>
    public static SurfaceEvalTileResult Rejected(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("拒绝原因码不得为空", nameof(reason));

        return new SurfaceEvalTileResult(
            SurfaceEvalTileStatus.Rejected, SurfaceEvalPixelFormat.LinearRgbaF32,
            ReadOnlyMemory<byte>.Empty, 0, 0, 0, reason);
    }

    private static int BytesPerPixel(SurfaceEvalPixelFormat format)
        => format == SurfaceEvalPixelFormat.SrgbRgba8 ? 4 : 16;
}

/// <summary>
/// 体积合成端口（**唯一求值注入点**）：Frame 交「tile + 有序体积段 + 背景口 + 光参数」，引擎侧吐已合成像素。
/// <para>为何只能注入：数据（屏幕空间体积表）在 <c>GameEditor.VirtualMatrix</c> 的装配方，公式在其
/// <c>PenetrationKernel</c>；内核单向引用 Frame 的烘焙 dll，Frame 反向引用不成立。</para>
/// <para>实现纪律：对同一 request 幂等（不读时钟/全局态）；不得保存 request 切片；数据问题返回
/// <see cref="SurfaceEvalTileResult.Rejected"/> 而非抛异常。</para>
/// </summary>
public interface ISurfaceVolumeCompositor
{
    /// <summary>合成一个 tile（调用方负责拼装整屏；本方法不落屏）。</summary>
    /// <param name="request">求值请求（借用切片，仅在本次调用内有效）。</param>
    SurfaceEvalTileResult Compose(in SurfaceEvalTileRequest request);
}
