#nullable enable

using System;
using System.Globalization;
using System.Threading;

namespace UiBackend;

/// <summary>
/// 全局光源方向（**指向光**的单位向量；屏幕空间约定：x 向右、y 向下、z 指向观察者）。
/// <para>全帧唯一的太阳方向是 <see cref="SurfaceLightFrame.Sun"/>；组件采样出的方向是同一光场在该位置的插值结果。</para>
/// </summary>
public readonly record struct SurfaceLightDirection(float X, float Y, float Z)
{
    /// <summary>零向量（<see cref="SurfaceLightSample.HasValue"/> 为 false 时使用）。</summary>
    public static readonly SurfaceLightDirection Empty = new(0f, 0f, 0f);

    /// <summary>长度（用于判空与归一化）。</summary>
    public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);

    /// <summary>单位化；零向量返回 <see cref="Empty"/>（调用方必须处理空方向）。</summary>
    public SurfaceLightDirection Normalized()
    {
        var length = Length;
        return length <= 1e-6f ? Empty : new SurfaceLightDirection(X / length, Y / length, Z / length);
    }
}

/// <summary>帧覆盖的 UI 空间（屏幕 DIP；x 向右、y 向下）。</summary>
public readonly record struct SurfaceLightCoverage(float X, float Y, float Width, float Height)
{
    /// <summary>
    /// 宿主窗口覆盖区（屏幕 DIP）：HTML/GDI/引擎唯一取值入口，禁止各载体自行拼坐标。
    /// </summary>
    public static SurfaceLightCoverage FromHost(double x, double y, double width, double height)
        => new((float)x, (float)y, (float)Math.Max(0d, width), (float)Math.Max(0d, height));

    /// <summary>单点覆盖退化保护（宽/高 ≤0 时按中心点求值）。</summary>
    public float UnitX(float x) => Width <= 1e-6f ? 0.5f : Math.Clamp((x - X) / Width, 0f, 1f);

    /// <inheritdoc cref="UnitX"/>
    public float UnitY(float y) => Height <= 1e-6f ? 0.5f : Math.Clamp((y - Y) / Height, 0f, 1f);
}

/// <summary>
/// 全帧唯一的**世界固定**光源锚点（屏幕 DIP）：所有组件的高光中心都从它出发，
/// 与组件自身矩形无关。锚点可变（随世界/配置签名变化），但**不参与 UI 相位求解**。
/// </summary>
public readonly record struct SurfaceLightAnchor(
    float X,
    float Y,
    float SpotRadiusDips,
    float LitRadiusDips)
{
    /// <summary>缺省锚点：覆盖区 30% × 18%，判定半径取覆盖短边的 22% / 75%。</summary>
    public static SurfaceLightAnchor FromCoverage(SurfaceLightCoverage coverage)
    {
        var shortSide = Math.Min(coverage.Width, coverage.Height);
        return new SurfaceLightAnchor(
            coverage.X + coverage.Width * 0.30f,
            coverage.Y + coverage.Height * 0.18f,
            Math.Max(24f, shortSide * 0.22f),
            Math.Max(24f, shortSide * 0.75f));
    }
}

/// <summary>组件探针：只描述「在界面上的哪一块」，不含任何光参数。</summary>
public readonly record struct SurfaceLightProbe(
    float X,
    float Y,
    float Width,
    float Height,
    int ZOrder = 0,
    float Dpi = 96f)
{
    /// <summary>矩形中心 X（DIP）。</summary>
    public float CenterX => X + Width * 0.5f;

    /// <summary>矩形中心 Y（DIP）。</summary>
    public float CenterY => Y + Height * 0.5f;
}

/// <summary>光场单元（Engine 侧由虚拟矩阵求值填入；UI 侧只读）。</summary>
public readonly record struct SurfaceLightCell(
    float DirX,
    float DirY,
    float DirZ,
    float Specular,
    float Transmission,
    int TintArgb);

/// <summary>
/// 一帧全局光场（不可变快照）。全帧只有一份 <see cref="Sun"/>/<see cref="SunIntensity"/>/<see cref="Ambient"/>/
/// <see cref="Warmth"/>/<see cref="TintArgb"/>；<see cref="Cells"/> 是矩阵在 UI 切片上的局部调制。
/// <para>发布语义：整帧替换（见 <see cref="SurfaceLightRegistry"/>），读侧不加锁。</para>
/// </summary>
public sealed class SurfaceLightFrame
{
    /// <summary>构造一帧光场。</summary>
    /// <param name="signature">合成签名（世界 ⊕ 配置 ⊕ 时间桶）；用于一切缓存键。</param>
    /// <param name="worldSignature">虚拟矩阵声明/生成器 ⊕ 采样区版本。</param>
    /// <param name="configSignature">映射/网格/太阳参数哈希。</param>
    /// <param name="epoch">连续时间桶（秒级，**不是** 15 分钟量化）。</param>
    /// <param name="coverage">本帧覆盖的 UI 空间（屏幕 DIP）。</param>
    /// <param name="columns">光场列数（≥1）。</param>
    /// <param name="rows">光场行数（≥1）。</param>
    /// <param name="sun">全帧唯一太阳方向（指向光）。</param>
    /// <param name="sunIntensity">全局日照强度（0..1.25）。</param>
    /// <param name="ambient">全局环境强度（0..1）。</param>
    /// <param name="warmth">全局色温（0..1）。</param>
    /// <param name="tintArgb">全局环境底色（0xAARRGGBB）。</param>
    /// <param name="cells">行主序光场单元；数量必须等于 <paramref name="columns"/>×<paramref name="rows"/>。</param>
    public SurfaceLightFrame(
        long signature,
        long worldSignature,
        long configSignature,
        long epoch,
        SurfaceLightCoverage coverage,
        int columns,
        int rows,
        SurfaceLightDirection sun,
        float sunIntensity,
        float ambient,
        float warmth,
        int tintArgb,
        SurfaceLightCell[] cells)
    {
        if (columns <= 0 || rows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), "光场网格必须 ≥1×1。");
        }

        if (cells is null || cells.Length != checked(columns * rows))
        {
            throw new ArgumentException("光场单元数量必须等于列数×行数。", nameof(cells));
        }

        Signature = signature;
        WorldSignature = worldSignature;
        ConfigSignature = configSignature;
        Epoch = epoch;
        Coverage = coverage;
        Columns = columns;
        Rows = rows;
        Sun = sun.Normalized();
        SunIntensity = sunIntensity;
        Ambient = ambient;
        Warmth = warmth;
        TintArgb = tintArgb;
        Cells = cells;
        Anchor = SurfaceLightAnchor.FromCoverage(coverage);
    }

    /// <summary>
    /// 世界固定光源锚点（屏幕 DIP）。缺省由 <see cref="SurfaceLightCoverage"/> 推导；
    /// 生产者可在对象初始化器中覆盖（如读取配置/世界坐标），**不得**由面板位置推导。
    /// </summary>
    public SurfaceLightAnchor Anchor { get; init; }

    /// <summary>锚点 X（屏幕 DIP）。</summary>
    public float AnchorX => Anchor.X;

    /// <summary>锚点 Y（屏幕 DIP）。</summary>
    public float AnchorY => Anchor.Y;

    /// <summary>光斑半径（DIP）。</summary>
    public float SpotRadiusDips => Anchor.SpotRadiusDips;

    /// <summary>判定半径（DIP）：超出该半径的组件不再受光。</summary>
    public float LitRadiusDips => Anchor.LitRadiusDips;

    /// <summary>合成签名（世界 ⊕ 配置 ⊕ 时间桶）。</summary>
    public long Signature { get; }

    /// <summary>
    /// 稳定签名（世界 ⊕ 配置，**不含时间桶**）：比较「光是否真的变了」只用本值。
    /// <para><see cref="Signature"/> 每 epoch 必变；用它做去抖会导致静止时每秒重算全窗。</para>
    /// </summary>
    public long StableSignature => WorldSignature ^ ConfigSignature;

    /// <summary>虚拟矩阵签名（声明/生成器 ⊕ 采样区版本）。</summary>
    public long WorldSignature { get; }

    /// <summary>光场配置签名（映射/网格/太阳参数）。</summary>
    public long ConfigSignature { get; }

    /// <summary>连续时间桶（秒级）。</summary>
    public long Epoch { get; }

    /// <summary>帧覆盖的 UI 空间（屏幕 DIP）。</summary>
    public SurfaceLightCoverage Coverage { get; }

    /// <summary>列数。</summary>
    public int Columns { get; }

    /// <summary>行数。</summary>
    public int Rows { get; }

    /// <summary>全帧唯一太阳方向（指向光）。</summary>
    public SurfaceLightDirection Sun { get; }

    /// <summary>全局日照强度。</summary>
    public float SunIntensity { get; }

    /// <summary>全局环境强度。</summary>
    public float Ambient { get; }

    /// <summary>全局色温（0..1）。</summary>
    public float Warmth { get; }

    /// <summary>全局环境底色（0xAARRGGBB）。</summary>
    public int TintArgb { get; }

    /// <summary>行主序光场单元（只读视图；实现内部不再改写）。</summary>
    public SurfaceLightCell[] Cells { get; }

    /// <summary>按网格坐标取单元（越界 clamp）。</summary>
    public SurfaceLightCell CellAt(int column, int row)
    {
        var cx = Math.Clamp(column, 0, Columns - 1);
        var cy = Math.Clamp(row, 0, Rows - 1);
        return Cells[cy * Columns + cx];
    }
}

/// <summary>
/// 组件光态（端口输出）：只描述「这一处」的光，不携带任何求解过程。
/// <para>字段与现有载体参数一一对应：<see cref="Angle"/> → specular 角度；<see cref="EdgeTop"/> 等 → 边缘光；<see cref="ShadowX"/> 等 → 阴影方向。</para>
/// </summary>
public readonly record struct SurfaceLightSample(
    bool HasValue,
    SurfaceLightDirection Direction,
    float Angle,
    float Intensity,
    float Warmth,
    float SpotX,
    float SpotY,
    float EdgeTop,
    float EdgeLeft,
    float EdgeRight,
    float EdgeBottom,
    float ShadowX,
    float ShadowY,
    int TintArgb,
    long Signature,
    string CacheToken)
{
    /// <summary>该处环境强度（0..1；与太阳项分离，载体不再各自硬编码）。</summary>
    /// <remarks>默认值与 <c>SurfaceShadingMath.AmbientBase</c> 同值；本工程 BCL-only 不引用数学库，采样时总由帧显式覆盖。</remarks>
    public float Ambient { get; init; } = 0.18f;

    /// <summary>该处矩阵镜面权重（0..1）：载体按它调制高光/边缘光强度，不再另定人工 strength。</summary>
    public float Specular { get; init; } = 1f;

    /// <summary>世界固定锚点（屏幕 DIP）；载体据此把光斑/条带画在**屏幕位置**而非组件中心。</summary>
    public SurfaceLightAnchor Anchor { get; init; } = new(0f, 0f, 0f, 0f);

    /// <summary>锚点相对组件左上角的 X（DIP）：= Anchor.X − probe.X，**不是**百分比。</summary>
    public float SpotLocalX { get; init; }

    /// <summary>锚点相对组件左上角的 Y（DIP）。</summary>
    public float SpotLocalY { get; init; }

    /// <summary>锚点是否落在组件客户区内（越界不夹取，只记账）。</summary>
    public bool SpotInsideBounds { get; init; } = true;

    /// <summary>越界结构化事实（world/origin/local/rect）；未越界为 null。</summary>
    public string? SpotBoundsDetail { get; init; }

    /// <summary>光斑半径（DIP）。</summary>
    public float SpotRadiusDips { get; init; }

    /// <summary>
    /// 到锚点距离的照度权重（0..1，平方衰减）：超出 <see cref="SurfaceLightAnchor.LitRadiusDips"/>
    /// 即 0 ⇒ 不受光组件不得再叠边缘光/条带。仅用于静态可见的强度调制，**不入缓存键**。
    /// </summary>
    public float Shade { get; init; } = 1f;

    /// <summary>
    /// 虹彩相位（0..1）：由 <see cref="IridescenceRamp.Bearing01"/> 从**光斑相对面板中心的偏移方向**求得。
    /// <para>光斑在世界/屏幕上是固定的，面板从它下面穿过；相位取「锚点 − 面板中心」的方位角，
    /// 因此面板相对光斑移动时色相随之转动，而光斑本身的屏幕位置不动。</para>
    /// </summary>
    public float IridescencePhase { get; init; }

    /// <summary>无光场可用时的空值：载体保持声明值并记账，**不得**回落到时间表近似。</summary>
    public static readonly SurfaceLightSample Unavailable = new(
        HasValue: false,
        Direction: SurfaceLightDirection.Empty,
        Angle: 135f,
        Intensity: 0f,
        Warmth: 0f,
        SpotX: 0.5f,
        SpotY: 0.5f,
        EdgeTop: 0f,
        EdgeLeft: 0f,
        EdgeRight: 0f,
        EdgeBottom: 0f,
        ShadowX: 0f,
        ShadowY: 0f,
        TintArgb: unchecked((int)0xFFDCEBFF),
        Signature: 0,
        CacheToken: "light-unavailable")
    {
        Specular = 0f,
    };
}

/// <summary>
/// 唯一采样器（**全仓唯一的光场插值实现**）：帧 + 组件矩形 → 组件光态。
/// <para>不做太阳/环境求值，不做时间近似，不按控件解算；两个载体必须共用本类。</para>
/// </summary>
public static class SurfaceLightPort
{
    /// <summary>按组件矩形采样一帧光场。</summary>
    /// <param name="frame">全局光场快照；null ⇒ <see cref="SurfaceLightSample.Unavailable"/>。</param>
    /// <param name="probe">组件在界面上的矩形（屏幕 DIP）。</param>
    public static SurfaceLightSample Sample(SurfaceLightFrame? frame, in SurfaceLightProbe probe)
    {
        if (frame is null) return SurfaceLightSample.Unavailable;

        var u = frame.Coverage.UnitX(probe.CenterX);
        var v = frame.Coverage.UnitY(probe.CenterY);

        var fx = u * (frame.Columns - 1);
        var fy = v * (frame.Rows - 1);
        var x0 = Math.Clamp((int)MathF.Floor(fx), 0, frame.Columns - 1);
        var y0 = Math.Clamp((int)MathF.Floor(fy), 0, frame.Rows - 1);
        var x1 = Math.Min(x0 + 1, frame.Columns - 1);
        var y1 = Math.Min(y0 + 1, frame.Rows - 1);
        var tx = fx - x0;
        var ty = fy - y0;

        var c00 = frame.CellAt(x0, y0);
        var c10 = frame.CellAt(x1, y0);
        var c01 = frame.CellAt(x0, y1);
        var c11 = frame.CellAt(x1, y1);

        var dirX = Bilinear(c00.DirX, c10.DirX, c01.DirX, c11.DirX, tx, ty);
        var dirY = Bilinear(c00.DirY, c10.DirY, c01.DirY, c11.DirY, tx, ty);
        var dirZ = Bilinear(c00.DirZ, c10.DirZ, c01.DirZ, c11.DirZ, tx, ty);
        var specular = Math.Clamp(Bilinear(c00.Specular, c10.Specular, c01.Specular, c11.Specular, tx, ty), 0f, 1f);
        var transmission = Math.Clamp(Bilinear(c00.Transmission, c10.Transmission, c01.Transmission, c11.Transmission, tx, ty), 0f, 1f);

        var direction = new SurfaceLightDirection(dirX, dirY, dirZ).Normalized();
        if (direction == SurfaceLightDirection.Empty) direction = frame.Sun;

        // 环境光只在本帧的 Ambient 字段出现一次（载体按同一份值合成）；强度只保留太阳项。
        var intensity = Math.Clamp(
            frame.SunIntensity * (0.35f + 0.65f * specular),
            0.15f, 1.25f);
        var warmth = Math.Clamp(frame.Warmth + (1f - transmission) * 0.15f, 0f, 1f);

        // 高光中心 = **世界固定锚点**，与组件矩形无关：组件移动时光斑在屏幕上的位置不动。
        var anchor = frame.Anchor;
        // 唯一换算入口（HTML 推送与 WinForms 采样共用）：输入必须是物理屏幕 DIP，输出载体局部坐标。
        var carrierPoint = SurfaceLightCarrierProjection.Project(
            anchor,
            new SurfaceCarrierFrame(probe.X, probe.Y, probe.Width, probe.Height, (int)probe.Dpi));
        var spotLocalX = carrierPoint.X;
        var spotLocalY = carrierPoint.Y;
        // 归一化只用于诊断/旧令牌口径，**不做** [0.05,0.95] 夹取：光斑允许落在面板之外，
        // 面板不受光由 Shade 判定，而不是把光斑拽回面板角落。
        var spotX = probe.Width <= 1e-6f ? 0.5f : spotLocalX / probe.Width;
        var spotY = probe.Height <= 1e-6f ? 0.5f : spotLocalY / probe.Height;

        // 照度权重：锚点外平方衰减；超出判定半径即 0（不受光组件不得再叠边缘光/条带）。
        var shadeX = anchor.X - probe.CenterX;
        var shadeY = anchor.Y - probe.CenterY;
        var distance = MathF.Sqrt(shadeX * shadeX + shadeY * shadeY);
        var litRadius = anchor.LitRadiusDips;
        var shade = litRadius <= 1e-6f
            ? 1f
            : Math.Clamp(1f - (distance / litRadius) * (distance / litRadius), 0f, 1f);

        // 虹彩相位：取「世界固定锚点 − 面板中心」的方位角。光斑不随面板移动，
        // 面板从光斑下方穿过时方位角变化 ⇒ 色相转动；这与「光不跟 UI 走」是同一模型的两面。
        var phase = IridescenceRamp.Bearing01(anchor.X - probe.CenterX, anchor.Y - probe.CenterY);

        var edgeTop = Math.Max(0f, -direction.Y);
        var edgeBottom = Math.Max(0f, direction.Y);
        var edgeLeft = Math.Max(0f, -direction.X);
        var edgeRight = Math.Max(0f, direction.X);
        var edgePeak = Math.Max(Math.Max(edgeTop, edgeBottom), Math.Max(edgeLeft, edgeRight));
        if (edgePeak > 1e-6f)
        {
            edgeTop /= edgePeak;
            edgeBottom /= edgePeak;
            edgeLeft /= edgePeak;
            edgeRight /= edgePeak;
        }

        var planar = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        var shadowX = planar > 1e-6f ? -direction.X / planar : 0f;
        var shadowY = planar > 1e-6f ? -direction.Y / planar : 0f;

        var tint = BlendArgb(
            AverageArgb(c00.TintArgb, frame.TintArgb),
            AverageArgb(c10.TintArgb, frame.TintArgb),
            AverageArgb(c01.TintArgb, frame.TintArgb),
            AverageArgb(c11.TintArgb, frame.TintArgb),
            tx, ty);

        var angle = AngleOf(direction);
        // 缓存键用**稳定签名**（世界 ⊕ 配置，不含秒桶）并量化到肉眼可辨粒度：
        // 太阳秒级移动不应驱动整窗静态底图重绘。
        var stableSignature = frame.WorldSignature ^ frame.ConfigSignature;
        var token = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"S{stableSignature}:{angle:F0}:{intensity:F2}:{warmth:F2}:{spotX:F2}:{spotY:F2}:{specular:F2}:{probe.ZOrder}");

        return new SurfaceLightSample(
            HasValue: true,
            Direction: direction,
            Angle: angle,
            Intensity: intensity,
            Warmth: warmth,
            SpotX: spotX,
            SpotY: spotY,
            EdgeTop: edgeTop,
            EdgeLeft: edgeLeft,
            EdgeRight: edgeRight,
            EdgeBottom: edgeBottom,
            ShadowX: shadowX,
            ShadowY: shadowY,
            TintArgb: tint,
            Signature: stableSignature,
            CacheToken: token)
        {
            Ambient = frame.Ambient,
            Specular = specular,
            Anchor = anchor,
            SpotLocalX = spotLocalX,
            SpotLocalY = spotLocalY,
            SpotInsideBounds = carrierPoint.Inside,
            SpotBoundsDetail = carrierPoint.OutOfBoundsDetail,
            SpotRadiusDips = anchor.SpotRadiusDips,
            Shade = shade,
            IridescencePhase = phase,
        };
    }

    /// <summary>方向 → 角度（度；0°=右、90°=上，与现有 <c>SpotCenter</c> 口径一致）。</summary>
    public static float AngleOf(SurfaceLightDirection direction)
        => AzimuthDegrees(direction.X, direction.Y);

    /// <summary>平面偏移 → 方位角（度，0..360；0°=右、90°=上）。唯一方位角公式。</summary>
    internal static float AzimuthDegrees(float x, float y)
    {
        var degrees = MathF.Atan2(-y, x) * (180f / MathF.PI);
        return SurfaceColor.WrapDegrees(degrees);
    }

    private static float Bilinear(float v00, float v10, float v01, float v11, float tx, float ty)
    {
        var top = v00 + (v10 - v00) * tx;
        var bottom = v01 + (v11 - v01) * tx;
        return top + (bottom - top) * ty;
    }

    private static int BlendArgb(int c00, int c10, int c01, int c11, float tx, float ty)
    {
        var (a, r, g, b) = (Average(c00, c10, c01, c11, tx, ty, 24), Average(c00, c10, c01, c11, tx, ty, 16),
            Average(c00, c10, c01, c11, tx, ty, 8), Average(c00, c10, c01, c11, tx, ty, 0));
        return unchecked((a << 24) | (r << 16) | (g << 8) | b);
    }

    private static int AverageArgb(int left, int right)
    {
        var a = (((left >> 24) & 0xFF) + ((right >> 24) & 0xFF)) / 2;
        var r = (((left >> 16) & 0xFF) + ((right >> 16) & 0xFF)) / 2;
        var g = (((left >> 8) & 0xFF) + ((right >> 8) & 0xFF)) / 2;
        var b = ((left & 0xFF) + (right & 0xFF)) / 2;
        return unchecked((a << 24) | (r << 16) | (g << 8) | b);
    }

    private static int Average(int c00, int c10, int c01, int c11, float tx, float ty, int shift)
    {
        var v00 = (c00 >> shift) & 0xFF;
        var v10 = (c10 >> shift) & 0xFF;
        var v01 = (c01 >> shift) & 0xFF;
        var v11 = (c11 >> shift) & 0xFF;
        return (int)Math.Clamp(Bilinear((float)v00, (float)v10, (float)v01, (float)v11, tx, ty), 0f, 255f);
    }
}

/// <summary>
/// 虹彩色相环（**全仓唯一**的虹彩相位/色相实现）：相位是「世界固定光斑相对面板中心」的方位角。
/// <para>光斑的屏幕位置不随面板移动；面板从光斑下方穿过时，方位角变化驱动色相转动。
/// 因此「光不跟 UI 走」与「虹彩随位置/光向变化」来自同一模型，不再退回面板局部归一化坐标。</para>
/// </summary>
public static class IridescenceRamp
{
    /// <summary>
    /// 偏移向量 → 方位相位（0..1）：0=光斑在面板右侧、0.25=上方、0.5=左侧、0.75=下方（屏幕系 y 向下）。
    /// <para><paramref name="offsetX"/>/<paramref name="offsetY"/> = 锚点 − 面板中心（屏幕 DIP）。</para>
    /// </summary>
    public static float Bearing01(float offsetX, float offsetY)
    {
        if (MathF.Abs(offsetX) <= 1e-6f && MathF.Abs(offsetY) <= 1e-6f) return 0.5f;
        return SurfaceLightPort.AzimuthDegrees(offsetX, offsetY) / 360f;
    }

    /// <summary>相位 + 沿轮廓/折面的参数 t（0..1）→ 色相（度）。</summary>
    public static float HueAt(float phase, float t, float spanDegrees)
    {
        var span = Math.Abs(spanDegrees) <= 1e-6f ? 140f : spanDegrees;
        var hue = 190f + phase * 360f + Math.Clamp(t, 0f, 1f) * span;
        return SurfaceColor.WrapDegrees(hue);
    }

    /// <summary>
    /// 环专用：色相窗口关于令牌基色对称（t-0.5）——与 HTML conic 的「基色 ± span/2」同一公式。
    /// <para>SurfaceAmbient 的丝带/细边仍走 <see cref="HueAt"/>（整层族窗口，禁止被环公式改写）。</para>
    /// </summary>
    public static float CenteredHueAt(float phase, float t, float spanDegrees, float baseHue)
    {
        var span = Math.Abs(spanDegrees) <= 1e-6f ? 140f : spanDegrees;
        var hue = baseHue + phase * 360f + (Math.Clamp(t, 0f, 1f) - 0.5f) * span;
        return SurfaceColor.WrapDegrees(hue);
    }

    /// <summary>相位 + t → 不透明 ARGB（供 GDI+ <c>ColorBlend</c> 直接使用）。</summary>
    public static int ArgbAt(float phase, float t, float spanDegrees)
        => SurfaceColor.FromHsl(HueAt(phase, t, spanDegrees), 0.85f, 0.78f);

    /// <summary>环专用：令牌基色 + 对称窗口 → 不透明 ARGB。</summary>
    public static int CenteredArgbAt(float phase, float t, float spanDegrees, float baseHue)
        => SurfaceColor.FromHsl(CenteredHueAt(phase, t, spanDegrees, baseHue), 0.85f, 0.78f);

    /// <summary>深档零差异基线：近白令牌色仍走旧公式（190 + phase*360 + t*span）。</summary>
    public static int LegacyArgbAt(float phase, float t, float spanDegrees)
        => ArgbAt(phase, t, spanDegrees);

    /// <summary>沿 t∈[0,1] 等分取样（默认 5 个停靠点），保证色相沿轮廓连续。</summary>
    public static int[] Stops(float phase, float spanDegrees, int count = 5)
    {
        var n = Math.Max(2, count);
        var stops = new int[n];
        for (var i = 0; i < n; i++)
        {
            stops[i] = ArgbAt(phase, i / (float)(n - 1), spanDegrees);
        }

        return stops;
    }
}

/// <summary>
/// 光源发射体种类：光源模型由「单个锚点」扩展为「发射体集合」后，环境光与指针光都是正式成员。
/// </summary>
public enum SurfaceLightEmitterKind
{
    /// <summary>环境光（世界固定锚点，低频 1Hz 发布）。</summary>
    Environment = 0,

    /// <summary>指针光（事件驱动，随鼠标位置独立失效）。</summary>
    Pointer = 1,
}

/// <summary>
/// 光源发射体（屏幕 DIP）：环境光与指针光共用同一种数据形状，投影/绘制不再区分来源。
/// <para><see cref="LocalX"/>/<see cref="LocalY"/> 由卡片级重投影（<c>ForCard</c>）填入，屏幕坐标保持不变。</para>
/// </summary>
public readonly record struct SurfaceLightEmitter(
    SurfaceLightEmitterKind Kind,
    float ScreenX,
    float ScreenY,
    float RadiusDips,
    float Weight,
    int TintArgb)
{
    /// <summary>卡片局部 X（DIP；未投影时 0）。</summary>
    public float LocalX { get; init; }

    /// <summary>卡片局部 Y（DIP；未投影时 0）。</summary>
    public float LocalY { get; init; }

    /// <summary>成员失效令牌（InvariantCulture；位置 0.1 DIP、半径 0.1、权重 0.001）。</summary>
    public string Token => string.Create(
        CultureInfo.InvariantCulture,
        $"{Kind}:{ScreenX:F1}:{ScreenY:F1}:{RadiusDips:F1}:{Weight:F3}:{TintArgb:X8}");
}

/// <summary>
/// 进程级光场发布点（整帧替换、读侧无锁）。只允许**一个生产者**（通道泵）发布；
/// 两个载体读同一份 <see cref="Current"/>，不得各自生成帧。
/// <para>指针光是光源集合里的正式成员：走 <see cref="PublishPointer"/> 独立发布/失效，不顶高 <see cref="StableRevision"/>。</para>
/// </summary>
public static class SurfaceLightRegistry
{
    private static volatile SurfaceLightFrame? _current;
    private static volatile PointerHolder _pointer = new();
    private static long _revision;
    private static long _stableRevision;
    private static long _publishedTick;
    private static long _pointerRevision;

    /// <summary>指针成员的可变引用包装（<see cref="Nullable{T}"/> 不能是 volatile 字段）。</summary>
    private sealed class PointerHolder
    {
        public SurfaceLightEmitter? Value;
    }

    /// <summary>当前帧（null ⇒ 光源不可用）。</summary>
    public static SurfaceLightFrame? Current => _current;

    /// <summary>发布代数（只增不减；用于触发重绘/缓存失效）。</summary>
    public static long Revision => Interlocked.Read(ref _revision);

    /// <summary>
    /// 稳定代数：只在「世界/配置/覆盖区/网格」变化时递增（epoch 不参与）。
    /// <para>消费方用它决定是否重投影；仅时间桶变化时只推锚点，不重算整窗外观。</para>
    /// </summary>
    public static long StableRevision => Interlocked.Read(ref _stableRevision);

    /// <summary>最近一次实际发布的单调时钟（ms）；E-17 陈旧判定用。</summary>
    public static long PublishedTick => Interlocked.Read(ref _publishedTick);

    /// <summary>帧是否已陈旧（超过 <paramref name="ttlMs"/> 未发布）。</summary>
    /// <param name="ttlMs">存活时间（ms）。</param>
    public static bool IsStale(int ttlMs)
        => _current is not null
           && Environment.TickCount64 - Interlocked.Read(ref _publishedTick) > ttlMs;

    /// <summary>
    /// 帧变更通知（低频生产者线程同步触发；消费方异常不得阻断发布）。
    /// <para>HTML 侧据此刷新 <c>:root --sl-*</c>，与 WinForms 侧同源同频。</para>
    /// </summary>
    public static event Action? Changed;

    /// <summary>当前指针发射体（屏幕 DIP；null ⇒ 指针不在窗口内或指针光关闭）。</summary>
    public static SurfaceLightEmitter? Pointer => _pointer.Value;

    /// <summary>指针成员代数（只增不减；用于分成员失效，与整帧 <see cref="Revision"/> 无关）。</summary>
    public static long PointerRevision => Interlocked.Read(ref _pointerRevision);

    /// <summary>
    /// 指针成员变更通知（事件驱动；不触发整帧 <see cref="Changed"/>，不顶高 <see cref="StableRevision"/>）。
    /// </summary>
    public static event Action? PointerChanged;

    /// <summary>
    /// 发布指针发射体（**分成员发布**）：位置差 &lt;0.5 DIP 且半径/权重/颜色相同 ⇒ 视为同一成员，不通知。
    /// <para>这是光源集合的第二成员，不是第二条管道：采样/投影/失效仍复用同一套模型。</para>
    /// </summary>
    public static void PublishPointer(SurfaceLightEmitter? emitter)
    {
        var previous = _pointer.Value;
        if (emitter is null)
        {
            if (previous is null) return;
        }
        else
        {
            var next = emitter.Value;
            if (previous is { } current
                && current.Kind == next.Kind
                && MathF.Abs(current.ScreenX - next.ScreenX) < 0.5f
                && MathF.Abs(current.ScreenY - next.ScreenY) < 0.5f
                && MathF.Abs(current.RadiusDips - next.RadiusDips) < 0.1f
                && MathF.Abs(current.Weight - next.Weight) < 0.001f
                && current.TintArgb == next.TintArgb)
            {
                return;
            }
        }

        _pointer = new PointerHolder { Value = emitter };
        Interlocked.Increment(ref _pointerRevision);
        try
        {
            PointerChanged?.Invoke();
        }
        catch (Exception)
        {
            // 消费方（重绘/调度）抛错不得让指针发布失效。
        }
    }

    /// <summary>整帧替换（同一稳定签名仍会刷新时钟并触发 Changed，供锚点/时效消费方使用）。</summary>
    public static void Publish(SurfaceLightFrame? frame)
    {
        var previous = _current;
        if (frame is null && previous is null) return;

        var stable = frame is null
                     || previous is null
                     || frame.StableSignature != previous.StableSignature
                     || !frame.Coverage.Equals(previous.Coverage)
                     || frame.Columns != previous.Columns
                     || frame.Rows != previous.Rows;
        if (stable) Interlocked.Increment(ref _stableRevision);

        _current = frame;
        Interlocked.Exchange(ref _publishedTick, Environment.TickCount64);
        Interlocked.Increment(ref _revision);
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
            // 消费方（样式刷新/重绘）抛错不得让生产者失去发布能力。
        }
    }

    /// <summary>清空（宿主切换/引擎退出）；同时清空指针成员。</summary>
    public static void Clear()
    {
        Publish(null);
        PublishPointer(null);
    }
}
