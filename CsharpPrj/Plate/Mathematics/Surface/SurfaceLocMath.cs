#nullable enable

using System;

namespace MathematicalAlgorithms.Surface;

/// <summary>载体在屏幕上的物理矩形（DIP）：由宿主客户区原点与尺寸换算而来。</summary>
public readonly record struct SurfaceCarrierLoc(
    float ScreenXDip, float ScreenYDip, float WidthDip, float HeightDip, int Dpi);

/// <summary>宿主视口定位量（DIP/像素混排，字段口径与载体视口快照一致）。</summary>
public readonly record struct SurfaceViewportLoc(
    int Width, int Height, int Dpi,
    int HostWidth, int HostHeight, int HostDpi,
    int OffsetX, int OffsetY,
    double HostOriginXDip, double HostOriginYDip,
    double OriginXDip, double OriginYDip);

/// <summary>屏幕覆盖区（DIP）。</summary>
public readonly record struct SurfaceCoverageLoc(float X, float Y, float Width, float Height);

/// <summary>取整后的屏幕矩形（像素）。</summary>
public readonly record struct SurfaceScreenRectLoc(int X, int Y, int Width, int Height);

/// <summary>
/// 位置/坐标换算（**纯数值、零载体类型**）：把「控件客户区 + 屏幕原点 + DPI」换算成
/// 视口/载体帧/覆盖区，并给出 DPI 比例与整数像素取整的**唯一执行点**。
/// <para>DPI 归一、比例（<c>dpi/96</c> 与 <c>96/dpi</c>）与取整口径只在本类定义：
/// 调用方只取 Control 实测值，禁再自写 <c>dpi / 96f</c>、<c>96f / dpi</c> 或 <c>(int)Math.Round(...)</c>。</para>
/// <para>分工：栅格/描边侧（矩形对齐、描边宽）仍走 <c>BorderUnits</c> → <c>SurfaceRasterSpace</c>；
/// 本类只承载载体坐标换算。两者不互相引用（本工程是 Plate.Mathematics，反向依赖载体工程即越界）。</para>
/// <para>比例方向是两个语义，不是一个的倒数：<see cref="PixelsPerDip"/> = 像素/DIP（DIP → 像素），
/// <see cref="DipsPerPixel"/> = DIP/像素（像素 → DIP）；各自与迁移前的浮点算式逐位一致。</para>
/// </summary>
public static class SurfaceLocMath
{
    /// <summary>DPI 基准（96 DIP = 1 逻辑英寸；与 <see cref="UiScale.ContractDpi"/> 同值）。</summary>
    public const int BaseDpi = UiScale.ContractDpi;

    /// <summary>设备 DPI 归一：比例与归一值唯一实现 = <see cref="UiScale"/>（本方法只作门面）。</summary>
    /// <param name="dpi">设备 DPI（控件/窗体报告值，可能为 0）。</param>
    public static int NormalizeDpi(int dpi) => UiScale.FromDpi(dpi).Dpi;

    /// <summary>像素 / DIP（DIP → 像素；唯一比例见 <see cref="UiScale.Scale"/>）。</summary>
    /// <param name="dpi">设备 DPI（≤0 时按 96 ⇒ 比例 1）。</param>
    public static float PixelsPerDip(int dpi) => UiScale.FromDpi(dpi).Scale;

    /// <summary>DIP / 像素（像素 → DIP；唯一比例见 <see cref="UiScale.InverseScale"/>）。</summary>
    /// <param name="dpi">设备 DPI（≤0 时按 96 ⇒ 比例 1）。</param>
    public static float DipsPerPixel(int dpi) => UiScale.FromDpi(dpi).InverseScale;

    /// <summary>像素 → DIP（浮点，**不取整**；按 <c>px × 96 / dpi</c> 先乘后除，与逐点写法逐位一致）。</summary>
    /// <param name="px">设备像素。</param>
    /// <param name="dpi">设备 DPI（≤0 时按 96）。</param>
    public static float DipsOf(float px, int dpi)
    {
        // 保留「先乘后除」的逐位语义：常量与归一 DPI 仍取自 UiScale，不在本处写 96。
        var ui = UiScale.FromDpi(dpi);
        return px * UiScale.ContractDpi / ui.Dpi;
    }

    /// <summary>像素取整（**唯一取整口径**）：最近像素，中点用 .NET 默认 ToEven，与既有 <c>(int)Math.Round(x)</c> 逐位一致。</summary>
    /// <param name="px">像素值（可含小数）。</param>
    public static int PixelRound(float px) => (int)Math.Round(px);

    /// <summary>像素取整（指定中点口径；只为既有 AwayFromZero 调用点保留同一执行点，不新增第二套判据）。</summary>
    /// <param name="px">像素值（可含小数）。</param>
    /// <param name="mode">中点取整口径。</param>
    public static int PixelRound(float px, MidpointRounding mode) => (int)Math.Round(px, mode);

    /// <summary>DIP 长度 → 整数像素（乘比例 + 取整的**唯一组合**）。</summary>
    /// <param name="dips">逻辑像素（DIP）。</param>
    /// <param name="dpi">设备 DPI（≤0 时按 96）。</param>
    public static int DipsToPixelsRound(float dips, int dpi) => PixelRound(dips * PixelsPerDip(dpi));

    /// <summary>像素长度 → 整数 DIP（除比例 + 取整的**唯一组合**）。</summary>
    /// <param name="px">设备像素。</param>
    /// <param name="dpi">设备 DPI（≤0 时按 96）。</param>
    public static int PixelsToDipsRound(float px, int dpi) => PixelRound(px / PixelsPerDip(dpi));

    /// <summary>控件客户区 → 屏幕 DIP 载体帧。</summary>
    /// <param name="originX">客户区左上角屏幕 X（px）。</param>
    /// <param name="originY">客户区左上角屏幕 Y（px）。</param>
    /// <param name="clientWidth">客户区宽（px）。</param>
    /// <param name="clientHeight">客户区高（px）。</param>
    /// <param name="scale">DIP 比例（96/dpi）。</param>
    /// <param name="dpi">设备 DPI（已归一）。</param>
    public static SurfaceCarrierLoc CarrierOf(
        int originX, int originY, int clientWidth, int clientHeight, float scale, int dpi)
        => new(originX * scale, originY * scale, clientWidth * scale, clientHeight * scale, dpi);

    /// <summary>宿主客户区（原点已是 DIP、尺寸为 px）→ 载体帧（尺寸按 scale 换算为 DIP）。</summary>
    public static SurfaceCarrierLoc CarrierFromHost(
        double screenXDip, double screenYDip, int widthPx, int heightPx, float scale, int dpi)
        => new((float)screenXDip, (float)screenYDip, widthPx * scale, heightPx * scale, dpi);

    /// <summary>控件/窗体实测值 → 视口定位量（偏移为像素差，原点换算为 DIP）。</summary>
    /// <param name="width">控件客户区宽（px）。</param>
    /// <param name="height">控件客户区高（px）。</param>
    /// <param name="dpi">控件 DPI（已归一）。</param>
    /// <param name="hostWidth">宿主客户区宽（px）。</param>
    /// <param name="hostHeight">宿主客户区高（px）。</param>
    /// <param name="hostDpi">宿主 DPI（已归一）。</param>
    /// <param name="offsetX">控件在宿主客户区内的 X 偏移（px）。</param>
    /// <param name="offsetY">控件在宿主客户区内的 Y 偏移（px）。</param>
    /// <param name="hostOriginX">宿主客户区左上角屏幕 X（px）。</param>
    /// <param name="hostOriginY">宿主客户区左上角屏幕 Y（px）。</param>
    /// <param name="originX">控件客户区左上角屏幕 X（px）。</param>
    /// <param name="originY">控件客户区左上角屏幕 Y（px）。</param>
    /// <param name="controlScale">控件 DIP 比例（96/dpi）。</param>
    /// <param name="hostScale">宿主 DIP 比例（96/宿主 DPI）。</param>
    public static SurfaceViewportLoc ViewportOf(
        int width, int height, int dpi,
        int hostWidth, int hostHeight, int hostDpi,
        int offsetX, int offsetY,
        int hostOriginX, int hostOriginY, int originX, int originY,
        float controlScale, float hostScale)
        => new(
            width, height, dpi,
            hostWidth, hostHeight, hostDpi,
            offsetX, offsetY,
            hostOriginX * hostScale, hostOriginY * hostScale,
            originX * controlScale, originY * controlScale);

    /// <summary>虚拟屏像素矩形 → 覆盖区（DIP；宽高至少 1）。</summary>
    public static SurfaceCoverageLoc ScreenCoverageOf(int x, int y, int width, int height, float scale)
        => new(x * scale, y * scale, Math.Max(1f, width * scale), Math.Max(1f, height * scale));

    /// <summary>虚拟屏像素矩形 → 取整 DIP 矩形（宽高至少 1）。</summary>
    public static SurfaceScreenRectLoc RoundedScreenRectOf(int x, int y, int width, int height, float scale)
        => new(
            (int)Math.Round(x * scale),
            (int)Math.Round(y * scale),
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));

    /// <summary>宿主客户区（DIP）→ 光场覆盖区（宽高至少 1）。</summary>
    public static SurfaceCoverageLoc HostCoverageOf(
        double hostOriginXDip, double hostOriginYDip, double hostWidthDip, double hostHeightDip)
        => new(
            (float)hostOriginXDip,
            (float)hostOriginYDip,
            (float)Math.Max(1.0, hostWidthDip),
            (float)Math.Max(1.0, hostHeightDip));
}
