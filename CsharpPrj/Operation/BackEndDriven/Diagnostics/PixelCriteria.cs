#nullable enable

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;

namespace BackEndDriven.Diagnostics;

/// <summary>
/// 像素判据的三态结论（**唯一取值域**）。
/// <para>为什么必须四值而不是 bool：<see cref="Fail"/> 是「测到了、但不对」；<see cref="NotApplicable"/> 是
/// 「源结构上没有像素可判」；<see cref="Unknown"/> 是「这次测不了（缺文件/越界/判据没声明全）」。
/// 把后两者压成 false 会让「没取证」与「取证不通过」同形，正是假绿的入口。</para>
/// </summary>
public enum PixelRegionVerdict
{
    /// <summary>测到了且全部采样点都在容差内。</summary>
    Pass = 0,

    /// <summary>测到了，但最大色差超出调用方声明的容差。</summary>
    Fail = 1,

    /// <summary>源结构上没有像素可判（如 0×0 图像）：不是通过，也不是不通过。</summary>
    NotApplicable = 2,

    /// <summary>本次无法测量（缺文件/坏文件/区域越界/判据参数未声明/零采样点）。</summary>
    Unknown = 3,
}

/// <summary>图像矩形（图像像素，原点 = 左上角；右/下为开区间）。</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    /// <summary>宽或高 ≤ 0（调用方未声明有效区域）。</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>像素色（RGBA 8bit；alpha 参与距离，半透明不能被当成等值）。</summary>
public readonly record struct PixelColor(byte A, byte R, byte G, byte B)
{
    /// <summary>解析 <c>#RRGGBB</c> / <c>#AARRGGBB</c> / <c>0xRRGGBB</c>（失败 ⇒ false，不猜缺省 alpha）。</summary>
    public static bool TryParse(string? text, out PixelColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        else if (value.StartsWith('#')) value = value[1..];

        if (value.Length is not (6 or 8)) return false;
        if (!uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed)) return false;

        if (value.Length == 6)
        {
            color = new PixelColor(255, (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
            return true;
        }

        color = new PixelColor((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
        return true;
    }

    /// <summary>十六进制（不透明 ⇒ <c>#RRGGBB</c>，否则 <c>#AARRGGBB</c>；证据面与脚本声明同形）。</summary>
    public string ToHex()
        => A == 255
            ? "#" + R.ToString("X2", CultureInfo.InvariantCulture)
                + G.ToString("X2", CultureInfo.InvariantCulture)
                + B.ToString("X2", CultureInfo.InvariantCulture)
            : "#" + A.ToString("X2", CultureInfo.InvariantCulture)
                + R.ToString("X2", CultureInfo.InvariantCulture)
                + G.ToString("X2", CultureInfo.InvariantCulture)
                + B.ToString("X2", CultureInfo.InvariantCulture);
}

/// <summary>
/// 区域采样判据报告（**返回值契约**：调用方只读本对象，不再自行复算）。
/// <para>契约：<see cref="Verdict"/> 是唯一结论；<see cref="Code"/> 是机器可解析的原因码；
/// <see cref="Actual"/>/<see cref="MaxDelta"/>/<see cref="MeanDelta"/> 只在可测量时有效
/// （<see cref="PixelRegionVerdict.Pass"/>/<see cref="PixelRegionVerdict.Fail"/>），
/// <see cref="PixelRegionVerdict.NotApplicable"/>/<see cref="PixelRegionVerdict.Unknown"/> 时
/// <see cref="Reason"/> 必须非空且不得携带像素结论。</para>
/// </summary>
/// <param name="Verdict">四态结论。</param>
/// <param name="Code">原因码（<c>pixel-region.*</c>）。</param>
/// <param name="Reason">不可判定/不适用/不通过的结构化原因（通过时为空）。</param>
/// <param name="Path">被读图像绝对路径（未声明时为空）。</param>
/// <param name="Sha256">图像内容哈希前 16 位（同一图不同帧可据此对账）。</param>
/// <param name="ImageWidth">图像宽。</param>
/// <param name="ImageHeight">图像高。</param>
/// <param name="Region">采样区域（图像像素）。</param>
/// <param name="Grid">网格边长（实际生效值，已夹到 2..21）。</param>
/// <param name="Expected">调用方声明的期望色。</param>
/// <param name="Tolerance">调用方声明的容差（RGBA 欧氏距离；判据内不设缺省值）。</param>
/// <param name="Samples">实际采样点数。</param>
/// <param name="Actual">最偏离采样点的实测色（不可测量时为默认值，不得引用）。</param>
/// <param name="ActualPoint">最偏离采样点标签。</param>
/// <param name="MaxDelta">最大色差。</param>
/// <param name="MeanDelta">平均色差。</param>
public sealed record PixelRegionReport(
    PixelRegionVerdict Verdict,
    string Code,
    string Reason,
    string Path,
    string Sha256,
    int ImageWidth,
    int ImageHeight,
    PixelRect Region,
    int Grid,
    PixelColor Expected,
    double Tolerance,
    int Samples,
    PixelColor Actual,
    string ActualPoint,
    double MaxDelta,
    double MeanDelta)
{
    /// <summary>是否通过（只有 <see cref="PixelRegionVerdict.Pass"/> 算通过；不可判定不算）。</summary>
    public bool Passed => Verdict == PixelRegionVerdict.Pass;

    /// <summary>是否真的测到了像素（Pass/Fail 才有实测色可言）。</summary>
    public bool Measured => Verdict is PixelRegionVerdict.Pass or PixelRegionVerdict.Fail;

    /// <summary>单行证据（命令层唯一的返回文本来源；键序固定，机器可解析）。</summary>
    public string Describe()
    {
        var head = "pixel-region: verdict=" + Verdict
                   + " code=" + Code
                   + " path=" + (Path.Length == 0 ? "-" : Path)
                   + " sha256=" + (Sha256.Length == 0 ? "-" : Sha256)
                   + " size=" + ImageWidth.ToString(CultureInfo.InvariantCulture)
                   + "x" + ImageHeight.ToString(CultureInfo.InvariantCulture)
                   + " region=" + Region.X.ToString(CultureInfo.InvariantCulture)
                   + "," + Region.Y.ToString(CultureInfo.InvariantCulture)
                   + "," + Region.Width.ToString(CultureInfo.InvariantCulture)
                   + "," + Region.Height.ToString(CultureInfo.InvariantCulture)
                   + " grid=" + Grid.ToString(CultureInfo.InvariantCulture)
                   + " samples=" + Samples.ToString(CultureInfo.InvariantCulture)
                   + " expect=" + Expected.ToHex()
                   + " tolerance=" + Tolerance.ToString("0.0", CultureInfo.InvariantCulture);

        if (!Measured)
            return head + " reason=" + (Reason.Length == 0 ? Code : Reason);

        return head
               + " actual=" + Actual.ToHex()
               + " worst=" + ActualPoint
               + " maxDelta=" + MaxDelta.ToString("0.0", CultureInfo.InvariantCulture)
               + " meanDelta=" + MeanDelta.ToString("0.0", CultureInfo.InvariantCulture)
               + (Reason.Length == 0 ? string.Empty : " reason=" + Reason);
    }
}

/// <summary>
/// 区域采样判据原语：**给定区域矩形 + 期望色 + 容差，返回实测色与差值**。
/// <para>为什么必须由文件取证而不是控件自绘：期望色由调用方声明、实测色来自导出位图，
/// 二者不同源；判据内**不内置任何阈值常量**（<paramref name="tolerance"/> 必须由调用方给出），
/// 否则「阈值从哪来」会变成无法复核的隐含实现细节。</para>
/// <para>采样布点唯一来源 = <see cref="SurfaceProbeMath.SampleGrid"/>；色差唯一来源 =
/// <see cref="SurfaceProbeMath.RgbaDistance"/>（含 alpha；半透明材质只比 RGB 会把 alpha 错误判成通过）。</para>
/// </summary>
public static class PixelRegionCriterion
{
    /// <summary>采样网格缺省边长（布点密度，不是阈值；0/1 ⇒ 9）。</summary>
    public const int DefaultGrid = 9;

    /// <summary>哈希在证据里保留的字符数（够对账，不刷屏）。</summary>
    private const int Sha256PrefixLength = 16;

    /// <summary>
    /// 在导出位图的指定区域网格采样，并与调用方声明的期望色比较。
    /// </summary>
    /// <param name="path">导出位图路径（<c>Engine_CaptureFrame</c> 的输出；相对路径按进程当前目录解析）。</param>
    /// <param name="region">采样区域（图像像素，原点左上；**越界即不可判定**，不静默夹取）。</param>
    /// <param name="expected">期望色（调用方声明）。</param>
    /// <param name="tolerance">容差（RGBA 欧氏距离；调用方声明，判据内无缺省值）。</param>
    /// <param name="grid">网格边长（≤1 ⇒ <see cref="DefaultGrid"/>；实际值夹到 2..21）。</param>
    public static PixelRegionReport Evaluate(
        string? path, PixelRect region, PixelColor expected, double tolerance, int grid)
    {
        var effectiveGrid = grid >= 2 ? Math.Clamp(grid, 2, 21) : DefaultGrid;

        PixelRegionReport Refuse(string code, string reason, string fullPath = "", string sha = "", int width = 0, int height = 0)
            => new(PixelRegionVerdict.Unknown, code, reason, fullPath, sha, width, height,
                region, effectiveGrid, expected, tolerance, 0, default, "-", 0, 0);

        if (string.IsNullOrWhiteSpace(path))
            return Refuse("pixel-region.source-not-declared", "未声明取样位图（应先 exec Engine_CaptureFrame path=... 导出）");

        if (region.IsEmpty)
            return Refuse("pixel-region.region-not-declared", "区域矩形无效（rect=x,y,w,h 必须 w>0 且 h>0；不接受隐含全图）");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex)
        {
            return Refuse("pixel-region.source-path-invalid", ex.GetType().Name + ": " + ex.Message);
        }

        byte[] bytes;
        try
        {
            if (!File.Exists(fullPath))
                return Refuse("pixel-region.source-missing",
                    "导出位图不存在（同一次运行里先导出再断言；不得用上一次运行的旧图）", fullPath);
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex)
        {
            return Refuse("pixel-region.source-unreadable", ex.GetType().Name + ": " + ex.Message, fullPath);
        }

        if (bytes.Length == 0)
            return Refuse("pixel-region.source-empty", "导出位图是 0 字节（导出失败不得留下占位文件）", fullPath);

        var sha = Convert.ToHexString(SHA256.HashData(bytes))[..Sha256PrefixLength];

        using var stream = new MemoryStream(bytes, writable: false);
        Bitmap bitmap;
        try
        {
            bitmap = new Bitmap(stream);
        }
        catch (Exception ex)
        {
            return Refuse("pixel-region.source-undecodable", ex.GetType().Name + ": " + ex.Message, fullPath, sha);
        }

        using (bitmap)
        {
            var width = bitmap.Width;
            var height = bitmap.Height;

            // 结构上没有像素可判：不是「测了不对」，也不是「本次测不了」。
            if (width <= 0 || height <= 0)
            {
                return new PixelRegionReport(
                    PixelRegionVerdict.NotApplicable, "pixel-region.source-has-no-pixels",
                    "图像像素区为 0（该后端没有产出像素）", fullPath, sha, width, height,
                    region, effectiveGrid, expected, tolerance, 0, default, "-", 0, 0);
            }

            // 越界即不可判定：静默夹取会把「框错位置」伪装成「颜色合格」。
            if (region.X < 0 || region.Y < 0 || region.X + region.Width > width || region.Y + region.Height > height)
            {
                return Refuse(
                    "pixel-region.region-out-of-bounds",
                    "区域 " + region.X.ToString(CultureInfo.InvariantCulture) + "," + region.Y.ToString(CultureInfo.InvariantCulture)
                    + "," + region.Width.ToString(CultureInfo.InvariantCulture) + "," + region.Height.ToString(CultureInfo.InvariantCulture)
                    + " 超出图像 " + width.ToString(CultureInfo.InvariantCulture) + "x" + height.ToString(CultureInfo.InvariantCulture),
                    fullPath, sha, width, height);
            }

            var points = SurfaceProbeMath.SampleGrid(region.Width, region.Height, effectiveGrid);
            var samples = 0;
            var worstDelta = -1d;
            var sum = 0d;
            var worstPoint = "-";
            var worstColor = default(PixelColor);

            foreach (var point in points)
            {
                var x = region.X + point.X;
                var y = region.Y + point.Y;
                var pixel = bitmap.GetPixel(x, y);
                var actual = new PixelColor(pixel.A, pixel.R, pixel.G, pixel.B);
                var delta = SurfaceProbeMath.RgbaDistance(
                    actual.A, actual.R, actual.G, actual.B,
                    expected.A, expected.R, expected.G, expected.B);

                samples++;
                sum += delta;
                if (delta > worstDelta)
                {
                    worstDelta = delta;
                    worstPoint = point.Label;
                    worstColor = actual;
                }
            }

            if (samples == 0)
            {
                return Refuse("pixel-region.no-samples",
                    "区域未产出任何采样点（区域退化）", fullPath, sha, width, height);
            }

            var mean = sum / samples;
            var max = worstDelta < 0 ? 0 : worstDelta;
            var passed = max <= tolerance;
            return new PixelRegionReport(
                passed ? PixelRegionVerdict.Pass : PixelRegionVerdict.Fail,
                passed ? "pixel-region.ok" : "pixel-region.delta-exceeded",
                passed
                    ? string.Empty
                    : "最大色差 " + max.ToString("0.0", CultureInfo.InvariantCulture)
                      + " 超出声明容差 " + tolerance.ToString("0.0", CultureInfo.InvariantCulture)
                      + "（实测 " + worstColor.ToHex() + " vs 期望 " + expected.ToHex() + "）",
                fullPath,
                sha,
                width,
                height,
                region,
                effectiveGrid,
                expected,
                tolerance,
                samples,
                worstColor,
                worstPoint,
                max,
                mean);
        }
    }
}

/// <summary>
/// 像素判据能力声明（**结构事实的唯一登记点**）：哪些控件没有可经 WM_PRINT 取得的像素。
/// <para>为什么需要：交换链宿主（enginecanvas）的像素在 GPU 后缓冲里，<c>DrawToBitmap</c> 只得到未绘制的
/// 底色。此时控件级像素判据（<c>skin-pixels</c>）与宿主区域判据（<c>skin-region</c>）都没有执行体，
/// 旧行为是采到「全等于基线」的样本后**静默通过**。本登记表把这条结构事实显式化：
/// 断言侧查到登记即判红，并给出可用的替代出口（<c>Engine_CaptureFrame</c> + <c>assert pixel-region</c>）。</para>
/// <para>登记方 = 真正持有交换链的控件（唯一知道该事实的一层）；键是控件实例，弱引用，不延长控件寿命。</para>
/// </summary>
public static class PixelCriterionCapability
{
    /// <summary>无窗口像素的结构化原因（唯一文案来源）。</summary>
    public const string NoWindowPixelsReason = "channel=swapchain;wmprint=no-pixels";

    private static readonly ConditionalWeakTable<Control, Entry> Entries = new();

    private sealed record Entry(string Reason, string ExportCommand);

    /// <summary>登记「该控件的像素不可经窗口打印取得」。</summary>
    /// <param name="control">持有交换链的控件。</param>
    /// <param name="reason">结构化原因（缺省 <see cref="NoWindowPixelsReason"/>）。</param>
    /// <param name="exportCommand">可用替代出口的命令名（缺省 <c>Engine_CaptureFrame</c>）。</param>
    public static void DeclareNoWindowPixels(Control? control, string? reason = null, string? exportCommand = null)
    {
        if (control is null) return;
        Entries.AddOrUpdate(
            control,
            new Entry(
                string.IsNullOrWhiteSpace(reason) ? NoWindowPixelsReason : reason!,
                string.IsNullOrWhiteSpace(exportCommand) ? "Engine_CaptureFrame" : exportCommand!));
    }

    /// <summary>撤销登记（句柄销毁/控件重建时调用，避免判定绑在已失效实例上）。</summary>
    public static void Revoke(Control? control)
    {
        if (control is null) return;
        Entries.Remove(control);
    }

    /// <summary>查询登记（未登记 ⇒ false，断言侧照旧走原判据）。</summary>
    public static bool TryDescribe(Control? control, out string reason, out string exportCommand)
    {
        reason = string.Empty;
        exportCommand = string.Empty;
        if (control is null || !Entries.TryGetValue(control, out var entry)) return false;
        reason = entry.Reason;
        exportCommand = entry.ExportCommand;
        return true;
    }
}
