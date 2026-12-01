#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;
using FrameworkAbstractions.Skinning;
using MathematicalAlgorithms.Surface;
using Modules.Common.Drawing;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Diagnostics;

/// <summary>
/// 探针零样本的结构化原因码（**唯一失败分类**）。
/// <para>为什么需要：无材质 / 零尺寸 / 绘制中止是三种不同的结构事实；旧实现只留空 <c>Failure</c>，
/// 上层只能用「尺寸为 0 或绘制中止」这种猜测文案，把排障引向错误方向。
/// 上层文案必须按本码生成，禁再自行推测。</para>
/// </summary>
public enum SkinProbeFailure
{
    /// <summary>无失败（正常产样，或绘制层失败但仍有像素可判）。</summary>
    None = 0,

    /// <summary>控件没有绘制材质（属性通道 / 未装配 owner-draw 会话），像素探针结构上不可用。</summary>
    MaterialUnattached = 1,

    /// <summary>控件客户区尺寸为 0（无采样区域）。</summary>
    ControlEmpty = 2,

    /// <summary>已接线但一帧绘制都没执行。</summary>
    PaintNotRun = 3,

    /// <summary>绘制抛异常（<see cref="SkinActualReport.Failure"/> 带异常类型/消息）。</summary>
    PaintThrew = 4,

    /// <summary>绘制执行但有层级失败（<see cref="SkinActualReport.Failure"/> 带层级报告）。</summary>
    LayersFailed = 5,

    /// <summary>区域宿主尺寸为 0（无采样区域）。</summary>
    HostEmpty = 6,

    /// <summary>采样区域为空 / 全部被排除。</summary>
    RegionEmpty = 7,
}

/// <summary>单点像素样本（实际 / 未换肤基线 / 按材质拟合的期望）。</summary>
/// <param name="Point">采样点标签（center/tl/tr/bl/br）。</param>
/// <param name="Actual">控件真实绘制结果（<see cref="Control.DrawToBitmap"/>）。</param>
/// <param name="Baseline">未换肤基线（控件 BackColor；owner-draw 未生效时的像素）。</param>
/// <param name="Expected">按已解析材质拟合的期望色（同一 <see cref="ResolvedMaterial"/>，单源）。</param>
/// <param name="Delta">实际 vs 基线的 RGBA 欧氏距离（材质是否真正落像素）。</param>
/// <param name="ExpectedDelta">实际 vs 期望的 RGBA 欧氏距离（色值/alpha 是否正确）。</param>
public sealed record SkinPixelSample(
    string Point, Color Actual, Color Baseline, Color Expected, double Delta, double ExpectedDelta);

/// <summary>像素回归报告（**回归模式专用**；不含 pass/fail，判定请用 <see cref="GoldenPixelReport"/>）。</summary>
/// <param name="Material">被验证材质 id。</param>
/// <param name="Tolerance">期望拟合容差（RGBA 距离）。</param>
/// <param name="Samples">采样点集合。</param>
/// <param name="Painted">真实绘制是否真的执行过（<see cref="SkinDecorator"/> 的绘制计数是否推进，结构性事实）。</param>
/// <param name="Failure">绘制中止/抛异常时的结构化原因（非空 ⇒ 判定必红，不靠像素猜）。</param>
public sealed record SkinPixelReport(
    string Material, int Tolerance, IReadOnlyList<SkinPixelSample> Samples,
    bool Painted = false, string Failure = "")
{
    /// <summary>实际像素相对未换肤基线的最大偏移（0 ⇒ 材质完全没落像素）。</summary>
    public double MaxDelta => Samples.Count == 0 ? 0 : Samples.Max(sample => sample.Delta);

    /// <summary>与期望色吻合的采样点数。**回归诊断用**：期望由被测实现自绘，禁止据此判门禁。</summary>
    public int Matched => Samples.Count(sample => sample.ExpectedDelta <= Tolerance);

    /// <summary>是否可见（绘制确实发生且至少一个点偏离基线；中止绘制不算可见）。</summary>
    public bool Visible => Painted && MaxDelta > 0.5;

    /// <summary>单行证据（日志/失败文案）。</summary>
    public string Describe()
        => string.Format("material={0} samples={1} maxDelta={2:0.0} matched={3}/{4} actual={5} baseline={6} expected={7} painted={8}{9}",
            string.IsNullOrEmpty(Material) ? "-" : Material,
            Samples.Count,
            MaxDelta,
            Matched,
            Samples.Count,
            Samples.Count > 0 ? Samples[0].Actual.ToHex() : "-",
            Samples.Count > 0 ? Samples[0].Baseline.ToHex() : "-",
            Samples.Count > 0 ? Samples[0].Expected.ToHex() : "-",
            Painted,
            string.IsNullOrEmpty(Failure) ? string.Empty : " error=" + Failure);
}

/// <summary>单点实测样本（只读实测；**没有期望**，因而不可能自证）。</summary>
/// <param name="Point">采样点标签。</param>
/// <param name="Actual">控件真实绘制结果。</param>
/// <param name="Baseline">未换肤基线。</param>
/// <param name="Delta">实际 vs 基线的 RGBA 欧氏距离（材质是否真正落像素）。</param>
/// <param name="X">采样点 X（客户区像素）。</param>
/// <param name="Y">采样点 Y（客户区像素）。</param>
public sealed record SkinActualSample(string Point, Color Actual, Color Baseline, double Delta, int X, int Y);

/// <summary>实测报告（运行时"材质是否落像素"用；不含任何期望图，判据只看结构事实）。</summary>
/// <param name="Material">实际生效材质 id（空 ⇒ 未挂载）。</param>
/// <param name="Samples">采样点集合。</param>
/// <param name="Painted">真实绘制是否执行过（绘制计数推进）。</param>
/// <param name="Failure">绘制中止/未执行的结构化原因。</param>
public sealed record SkinActualReport(
    string Material, IReadOnlyList<SkinActualSample> Samples, bool Painted = false, string Failure = "",
    int ExcludedPoints = 0)
{
    /// <summary>零样本 / 绘制异常的结构化原因（<see cref="SkinProbeFailure.None"/> ⇒ 有可用样本且无异常）。</summary>
    public SkinProbeFailure FailureCode { get; init; } = SkinProbeFailure.None;

    /// <summary>实际像素相对未换肤基线的最大偏移。</summary>
    public double MaxDelta => Samples.Count == 0 ? 0 : Samples.Max(sample => sample.Delta);

    /// <summary>实际像素相对未换肤基线的最小偏移（区域统计的下界）。</summary>
    public double MinDelta => Samples.Count == 0 ? 0 : Samples.Min(sample => sample.Delta);

    /// <summary>实际像素相对未换肤基线的平均偏移（区域统计，抑制单点偶然）。</summary>
    public double MeanDelta => Samples.Count == 0 ? 0 : Samples.Average(sample => sample.Delta);

    /// <summary>最大偏移所在采样点标签（「极值位置」；判断光斑是否落在注入点）。</summary>
    public string MaxPoint
        => Samples.Count == 0 ? "-" : Samples.OrderByDescending(sample => sample.Delta).First().Point;

    /// <summary>是否可见（绘制发生且至少一个点偏离基线）。</summary>
    public bool Visible => Painted && MaxDelta > 0.5;

    /// <summary>单行证据（含区域统计；失败文案的最小信息量）。</summary>
    public string Describe()
        => string.Format("material={0} samples={1} excluded={2} maxDelta={3:0.0} minDelta={4:0.0} meanDelta={5:0.0} maxPoint={6} actual={7} baseline={8} painted={9}{10}",
            string.IsNullOrEmpty(Material) ? "-" : Material,
            Samples.Count,
            ExcludedPoints,
            MaxDelta,
            MinDelta,
            MeanDelta,
            MaxPoint,
            Samples.Count > 0 ? Samples[0].Actual.ToHex() : "-",
            Samples.Count > 0 ? Samples[0].Baseline.ToHex() : "-",
            Painted,
            string.IsNullOrEmpty(Failure) ? string.Empty : " error=" + Failure);

    /// <summary>逐点明细（失败时输出实际采到的点与值，避免只报一句不匹配）。</summary>
    public string Detail()
        => string.Join(" ", Samples.Select(sample =>
            string.Format("{0}@{1},{2}={3}/{4}",
                sample.Point,
                sample.X,
                sample.Y,
                sample.Actual.ToHex(),
                sample.Delta.ToString("0.0"))));
}

/// <summary>金样判据报告（**唯一可产出 pass/fail 的像素判定**；期望来自独立金样文件）。</summary>
/// <param name="Material">实际生效材质 id。</param>
/// <param name="Case">金样用例 id（清单声明）。</param>
/// <param name="GoldenPath">金样 PNG 路径。</param>
/// <param name="GoldenSha256">金样文件实际哈希。</param>
/// <param name="Verdict">判定（Unknown 不算通过）。</param>
/// <param name="ComparedPixels">整图比较像素数。</param>
/// <param name="DifferingPixels">超容差像素数。</param>
/// <param name="DifferingRatio">整图差异占比。</param>
/// <param name="Coverage">关键区域覆盖率（1 - 差异占比）。</param>
/// <param name="BoundaryDifferingPixels">边界带超容差像素数。</param>
/// <param name="BoundaryDifferingRatio">边界带差异占比。</param>
/// <param name="Reason">Unknown/Mismatch 的结构化原因。</param>
public sealed record GoldenPixelReport(
    string Material, string Case, string GoldenPath, string GoldenSha256, GoldenVerdict Verdict,
    int ComparedPixels, int DifferingPixels, double DifferingRatio, double Coverage,
    int BoundaryDifferingPixels, double BoundaryDifferingRatio, string Reason)
{
    /// <summary>是否通过（只有 <see cref="GoldenVerdict.Match"/> 算通过）。</summary>
    public bool Passed => Verdict == GoldenVerdict.Match;

    /// <summary>单行证据。</summary>
    public string Describe()
        => string.Format("material={0} case={1} verdict={2} diff={3}/{4}({5:0.0000}) boundaryDiff={6}({7:0.0000}) golden={8}{9}",
            string.IsNullOrEmpty(Material) ? "-" : Material,
            string.IsNullOrEmpty(Case) ? "-" : Case,
            Verdict,
            DifferingPixels,
            ComparedPixels,
            DifferingRatio,
            BoundaryDifferingPixels,
            BoundaryDifferingRatio,
            string.IsNullOrEmpty(GoldenSha256) ? "-" : GoldenSha256.Substring(0, Math.Min(12, GoldenSha256.Length)),
            string.IsNullOrEmpty(Reason) ? string.Empty : " reason=" + Reason);
}

/// <summary>
/// 像素探针：把控件真实绘制结果与「未换肤基线」或「独立金样」比对。
/// <para>判据载体 = 像素值（结构事实），不是 Enabled/Count 等代理指标：Enabled=true 但层值不是色值时，这里必红。</para>
/// <para>同源约束：<see cref="Inspect"/> 的期望位图由 <see cref="SurfacePaintEngine"/> 自绘（回归诊断，不产出 pass/fail）；
/// 判定入口是 <see cref="InspectAgainstGolden"/>，期望只来自金样文件，**代码路径上无法取得实现自绘的期望**。
/// 运行时"材质是否落像素"用 <see cref="Probe"/>（只读实测，无期望）。</para>
/// </summary>
public static class SkinPixelProbe
{
    /// <summary>探针帧的载体键（必须与生产帧的事实寻址同键，否则读到另一套快照）。</summary>
    private const string ProbeCarrier = "winforms";

    private static int _probeDepth;

    /// <summary>是否处于探针绘制（探针只读：生产侧据此不改写窗口帧/诊断账）。</summary>
    internal static bool IsProbing => System.Threading.Volatile.Read(ref _probeDepth) > 0;

    /// <summary>
    /// 回归模式：采样并与「同一实现自绘的期望」比对。
    /// <para>**不产出 pass/fail**：期望与实测同源，只用于观察差异；门禁判据必须用 <see cref="InspectAgainstGolden"/>。</para>
    /// </summary>
    /// <param name="control">目标控件（须已创建/可见）。</param>
    /// <param name="material">该控件实际生效材质（<see cref="SkinDecorator.MaterialOf"/>）。</param>
    /// <param name="tolerance">期望拟合容差（RGB 欧氏距离，默认 40；仅诊断输出）。</param>
    [Obsolete("回归模式：期望由被测实现自绘（同源），只输出差异、不产出 pass/fail；判据请用 InspectAgainstGolden。")]
    public static SkinPixelReport Inspect(Control control, ResolvedMaterial? material, int tolerance = 40)
    {
        ArgumentNullException.ThrowIfNull(control);
        using var raster = Rasterize(control, material);
        if (raster.Material is null || raster.Bitmap is null)
            return new SkinPixelReport(raster.MaterialId, tolerance, Array.Empty<SkinPixelSample>(), raster.Painted, raster.Failure);

        var width = raster.Bitmap.Width;
        var height = raster.Bitmap.Height;
        // 期望位图 = 预填基线上跑同一绘制实现（禁手工覆盖率，否则与实际算法不一致 ⇒ 假红）。
        using var expectedBitmap = ExpectedBitmap(material!, raster.Baseline, width, height, raster.Inputs!);

        var samples = new List<SkinPixelSample>();
        foreach (var (label, point) in Points(width, height, 0))
        {
            var actual = raster.Bitmap.GetPixel(point.X, point.Y);
            var expected = expectedBitmap.GetPixel(point.X, point.Y);
            samples.Add(new SkinPixelSample(
                label, actual, raster.Baseline, expected, Distance(actual, raster.Baseline), Distance(actual, expected)));
        }

        return new SkinPixelReport(raster.MaterialId, tolerance, samples, raster.Painted);
    }

    /// <summary>
    /// 运行时实测：只读控件像素与未换肤基线，**不含任何期望图**（结构性排除自证）。
    /// </summary>
    /// <param name="control">目标控件（须已创建/可见）。</param>
    /// <param name="grid">
    /// 网格边长（0/1 ⇒ 历史 9 点：中心 + 四角内缩 + 四边中点）。网格用于区域统计与「极值位置」断言，
    /// 单点只够做存在性验证。
    /// </param>
    public static SkinActualReport Probe(Control control, int grid = 0)
    {
        ArgumentNullException.ThrowIfNull(control);
        using var raster = Rasterize(control, SkinDecorator.MaterialOf(control));
        if (raster.Bitmap is null)
            return new SkinActualReport(raster.MaterialId, Array.Empty<SkinActualSample>(), raster.Painted, raster.Failure)
            {
                FailureCode = raster.FailureCode,
            };

        var samples = new List<SkinActualSample>();
        foreach (var (label, point) in Points(raster.Bitmap.Width, raster.Bitmap.Height, grid))
        {
            var actual = raster.Bitmap.GetPixel(point.X, point.Y);
            samples.Add(new SkinActualSample(
                label, actual, raster.Baseline, Distance(actual, raster.Baseline), point.X, point.Y));
        }

        // 有像素可判 ≠ 无异常：层级失败等仍要带进证据（否则局部 GDI 失败会被像素断言掩盖）。
        return new SkinActualReport(raster.MaterialId, samples, raster.Painted, raster.Failure)
        {
            FailureCode = raster.FailureCode,
        };
    }

    /// <summary>
    /// 区域实测：在宿主客户区的指定矩形内网格采样，跳过排除区域，读**真实绘制位图**像素。
    /// <para>为什么需要：页面级光照落在页面承载面（PageField）上，可单点探针的不透明卡片 face 看不到它。</para>
    /// <para>采样点落在排除矩形内一律跳过（阴影带/卡片 face/装饰），避免把卡片自身像素计入页面光统计。</para>
    /// <para><c>Painted</c> 与单点探针同义 = **实测**而非断言：宿主在采样期间确实处理了绘制消息
    /// （<see cref="Control.Paint"/> 触发）或任一已接线子控件的绘制会话帧号推进，二者皆无 ⇒
    /// <c>DrawToBitmap</c> 静默未绘 ⇒ <see cref="SkinProbeFailure.PaintNotRun"/>，且不产出样本
    /// （预填基线会被当成「像素没变」的证据，属伪证据）。</para>
    /// </summary>
    /// <param name="host">宿主控件（窗体/页面容器；须已创建）。</param>
    /// <param name="region">采样矩形（宿主客户区物理像素；宽/高 ≤ 0 ⇒ 整个客户区）。</param>
    /// <param name="excluded">已换算到宿主客户区、并已外扩的排除矩形（可为 null）。</param>
    /// <param name="grid">网格边长（0/1 ⇒ 9 × 9；夹 2..21）。</param>
    public static SkinActualReport ProbeRegion(
        Control host, SkinRect region, IReadOnlyList<SkinRect>? excluded, int grid)
    {
        ArgumentNullException.ThrowIfNull(host);
        var label = "region:" + (string.IsNullOrEmpty(host.Name) ? host.GetType().Name : host.Name);

        var width = host.ClientSize.Width > 0 ? host.ClientSize.Width : host.Width;
        var height = host.ClientSize.Height > 0 ? host.ClientSize.Height : host.Height;
        if (width <= 0 || height <= 0)
            return new SkinActualReport(label, Array.Empty<SkinActualSample>(), false, "host-empty")
            {
                FailureCode = SkinProbeFailure.HostEmpty,
            };

        // 区域夹到宿主客户区（右/下为开区间）。
        var rx0 = Math.Clamp(region.X, 0, width);
        var ry0 = Math.Clamp(region.Y, 0, height);
        var rw = region.Width > 0 ? region.Width : width;
        var rh = region.Height > 0 ? region.Height : height;
        var rx1 = Math.Clamp(rx0 + rw, 0, width);
        var ry1 = Math.Clamp(ry0 + rh, 0, height);
        if (rx1 - rx0 < 2 || ry1 - ry0 < 2)
            return new SkinActualReport(label, Array.Empty<SkinActualSample>(), false,
                $"region-empty:{region.X},{region.Y},{region.Width},{region.Height}")
            {
                FailureCode = SkinProbeFailure.RegionEmpty,
            };

        var baseline = BaselineOf(host);
        Bitmap? bitmap = null;
        var painted = false;

        // composed 模式下窗体像素由整窗合成图承载，控件自身 DrawToBitmap 只会得到回退底色。
        // 区域探针必须读**生产像素**（合成图切片），否则 maxDelta 恒为「实际 vs 回退色」的自证 0。
        var form = host.FindForm();
        if (form is not null
            && SurfaceRefreshHost.ComposedWindow(form)
            && SurfacePresentHost.TryGetComposite(form, out var composite, out var compositeGeneration)
            && composite is not null
            && (SurfaceRefreshHost.LookupSnapshot(form).Snapshot is not { } snapshotGeneration
                || snapshotGeneration.Generation == compositeGeneration))
        {
            try
            {
                var origin = form.PointToClient(host.PointToScreen(Point.Empty));
                var src = Rectangle.Intersect(
                    new Rectangle(origin, new Size(width, height)),
                    new Rectangle(Point.Empty, composite.Size));
                bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var fill = Graphics.FromImage(bitmap)) fill.Clear(baseline);
                if (src.Width > 0 && src.Height > 0)
                {
                    using var graphics = Graphics.FromImage(bitmap);
                    graphics.DrawImage(composite, new Rectangle(0, 0, width, height), src, GraphicsUnit.Pixel);
                    painted = true;
                }
            }
            catch (Exception ex)
            {
                bitmap?.Dispose();
                bitmap = null;
                painted = false;
                _ = ex; // 合成读失败 ⇒ 回落 DrawToBitmap（失败本身由下方 painted 判据给出）
            }
        }

        if (bitmap is null)
        {
            // legacy / 无合成图：沿用既有 DrawToBitmap 路径（探针只读，不改生产状态）。
            bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var framesBefore = SubtreeFrames(host);
            var hostPainted = false;
            PaintEventHandler onPaint = (_, _) => hostPainted = true;
            host.Paint += onPaint;
            try
            {
                using (var prefill = Graphics.FromImage(bitmap)) prefill.Clear(baseline);
                Interlocked.Increment(ref _probeDepth);
                try
                {
                    host.DrawToBitmap(bitmap, new Rectangle(0, 0, width, height));
                }
                finally
                {
                    Interlocked.Decrement(ref _probeDepth);
                }
            }
            catch (Exception ex)
            {
                bitmap.Dispose();
                return new SkinActualReport(label, Array.Empty<SkinActualSample>(), false,
                    ex.GetType().Name + ": " + ex.Message)
                {
                    FailureCode = SkinProbeFailure.PaintThrew,
                };
            }
            finally
            {
                host.Paint -= onPaint;
            }

            painted = hostPainted || SubtreeFrames(host) > framesBefore;
            if (!painted)
            {
                bitmap.Dispose();
                return new SkinActualReport(label, Array.Empty<SkinActualSample>(), false, "paint-not-run")
                {
                    FailureCode = SkinProbeFailure.PaintNotRun,
                };
            }
        }

        try
        {
            var count = grid >= 2 ? grid : 9;
            var points = SurfaceProbeMath.SampleGrid(rx1 - rx0, ry1 - ry0, count);
            var samples = new List<SkinActualSample>(points.Length);
            var skipped = 0;
            foreach (var point in points)
            {
                var x = point.X + rx0;
                var y = point.Y + ry0;
                if (IsExcluded(excluded, x, y))
                {
                    skipped++;
                    continue;
                }

                var actual = bitmap.GetPixel(x, y);
                samples.Add(new SkinActualSample(
                    "r" + point.Label, actual, baseline, Distance(actual, baseline), x, y));
            }

            return new SkinActualReport(label, samples, painted, string.Empty, skipped);
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    /// <summary>宿主子树里「已接线绘制会话」的帧序号总和（区域绘制是否真的发生过的实测依据之一）。</summary>
    private static long SubtreeFrames(Control root)
    {
        var total = SkinDecorator.LastFrameOf(root).Frame;
        foreach (Control child in root.Controls) total += SubtreeFrames(child);
        return total;
    }

    /// <summary>采样点是否落在任一排除矩形内（右/下开区间）。</summary>
    private static bool IsExcluded(IReadOnlyList<SkinRect>? excluded, int x, int y)
    {
        if (excluded is null || excluded.Count == 0) return false;
        foreach (var rect in excluded)
        {
            if (x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 金样判定（**唯一 pass/fail 像素判据**）：实测 vs 独立金样 PNG（同名清单声明来源/哈希/门限）。
    /// <para>期望只来自金样文件；本方法不调用任何绘制实现产出期望，因而不可能"预期图与实测同源"。</para>
    /// </summary>
    /// <param name="control">目标控件（须已创建/可见）。</param>
    /// <param name="material">该控件实际生效材质；null ⇒ 取 <see cref="SkinDecorator.MaterialOf"/>。</param>
    /// <param name="goldenPath">金样 PNG；同名 <c>.golden.json</c> 必须存在且来源在白名单内。</param>
    public static GoldenPixelReport InspectAgainstGolden(Control control, ResolvedMaterial? material, string goldenPath)
    {
        ArgumentNullException.ThrowIfNull(control);
        material ??= SkinDecorator.MaterialOf(control);
        using var raster = Rasterize(control, material);
        if (raster.Bitmap is null)
            return new GoldenPixelReport(raster.MaterialId, string.Empty, goldenPath, string.Empty,
                GoldenVerdict.Unknown, 0, 0, 0, 0, 0, 0,
                string.IsNullOrEmpty(raster.Failure) ? "no-frame" : raster.Failure);

        var image = GoldenImage.Compare(raster.Bitmap, goldenPath);
        return new GoldenPixelReport(raster.MaterialId, image.Case, image.GoldenPath, image.GoldenSha256,
            image.Verdict, image.ComparedPixels, image.DifferingPixels, image.DifferingRatio, image.Coverage,
            image.BoundaryDifferingPixels, image.BoundaryDifferingRatio, image.Reason);
    }

    /// <summary>采样点：中心 + 四角内缩 + 四边中点（描边不再被结构性避开）。坐标单源 = <see cref="SurfaceProbeMath"/>。</summary>
    /// <param name="grid">≥2 ⇒ 用 N×N 均匀网格（区域统计/极值位置）；否则历史 9 点。</param>
    private static IReadOnlyList<(string Label, Point Point)> Points(int width, int height, int grid)
        => (grid >= 2 ? SurfaceProbeMath.SampleGrid(width, height, grid) : SurfaceProbeMath.SamplePoints(width, height))
            .Select(sample => (sample.Label, new Point(sample.X, sample.Y)))
            .ToArray();

    /// <summary>未换肤基线：控件 BackColor（透明 ⇒ 取父级 BackColor；无父 ⇒ 系统窗体色）。</summary>
    private static Color BaselineOf(Control control)
    {
        // 属性通道已接管（材质写过 BackColor）⇒ 该值不再代表未换肤基线；用系统面代替，
        // 否则 实际≈基线 ⇒ MaxDelta≈0，把「已生效」误判成「材质未落像素」。
        if (SkinDecorator.IsPropertyChannelOwned(control)) return SystemColors.Control;

        var color = control.BackColor;
        if (color.A != 0) return color;
        return control.Parent is { } parent && parent.BackColor.A != 0 ? parent.BackColor : SystemColors.Control;
    }

    /// <summary>
    /// 捕获一帧真实绘制（冻结同一份动态输入：时间/光标/背后快照只解析一次）。
    /// 失败 ⇒ Bitmap=null + 结构化 Failure（由调用方判红，不靠像素猜）。
    /// </summary>
    private static Raster Rasterize(Control control, ResolvedMaterial? material)
    {
        var raster = new Raster
        {
            Material = material,
            MaterialId = material?.MaterialId ?? string.Empty,
            Baseline = BaselineOf(control),
        };
        if (material is null)
        {
            // 无绘制材质 ⇒ 结构上没有可采样的绘制会话（属性通道在装配期已被 Detach）。
            raster.Failure = "material-unattached";
            raster.FailureCode = SkinProbeFailure.MaterialUnattached;
            return raster;
        }

        var width = control.ClientSize.Width > 0 ? control.ClientSize.Width : control.Width;
        var height = control.ClientSize.Height > 0 ? control.ClientSize.Height : control.Height;
        if (width <= 0 || height <= 0)
        {
            raster.Failure = $"control-empty:{width}x{height}";
            raster.FailureCode = SkinProbeFailure.ControlEmpty;
            return raster;
        }

        raster.Inputs = SkinDecorator.BuildRenderInputs(control, material);
        var frameBefore = SkinDecorator.LastFrameOf(control);
        var attached = SkinDecorator.MaterialOf(control) is not null;

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        // 预填基线：绘制中止时像素保持基线（MaxDelta=0），不再把未初始化的白/红当成「材质颜色」。
        using (var prefill = Graphics.FromImage(bitmap)) prefill.Clear(raster.Baseline);

        Exception? failure = null;
        SurfaceFrameSnapshot? probeFrame = null;
        IDisposable? probeScope = null;
        try
        {
            if (attached)
            {
                // 探针不能等窗口帧泵（依赖消息泵/声明装配）：同步产一张探针帧，
                // 仍由唯一组合器 → SurfacePaintSession 落像素，不另造绘制路径。
                probeFrame = BuildProbeFrame(control, material, raster.Inputs, width, height);
                if (probeFrame is not null) probeScope = SurfaceRefreshHost.BeginProbeFrame(probeFrame);
            }

            using var pin = SkinDecorator.PinInputs(control, raster.Inputs);
            System.Threading.Interlocked.Increment(ref _probeDepth);
            try
            {
                control.DrawToBitmap(bitmap, new Rectangle(0, 0, width, height));
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _probeDepth);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            probeScope?.Dispose();
            probeFrame?.ReleaseFrames();
        }

        // K6：帧序号推进 + 该帧报告至少一层 Ok 才算「画了」（处理器被调用 ≠ 画了）。
        var frameAfter = SkinDecorator.LastFrameOf(control);
        raster.Painted = frameAfter.Frame > frameBefore.Frame && frameAfter.Report.Painted;
        if (failure is not null || (!raster.Painted && attached))
        {
            // 已接线却一次绘制都没跑 ⇒ 绘制中止/未执行，判红；未接线则继续采样，用「等于基线」证明没有换肤。
            raster.Failure = failure is null ? "paint-not-run" : failure.GetType().Name + ": " + failure.Message;
            raster.FailureCode = failure is null ? SkinProbeFailure.PaintNotRun : SkinProbeFailure.PaintThrew;
            bitmap.Dispose();
            return raster;
        }

        if (frameAfter.Report.Failed > 0 && raster.Failure.Length == 0)
        {
            // 单层异常不抛出，但必须在证据面可见（否则 GDI 局部失败会被像素断言掩盖）。
            raster.Failure = "layers-failed:" + frameAfter.Report.Describe();
            raster.FailureCode = SkinProbeFailure.LayersFailed;
        }

        raster.Bitmap = bitmap;
        return raster;
    }

    /// <summary>
    /// 同步合成一张探针帧（CPU 离屏；不依赖消息泵/声明装配）。
    /// <para>材质直接作为 plan 的唯一来源进入生产组合器，再由 <see cref="SurfacePaintSession"/> 贴图：
    /// 与窗口帧同一绘制链，不新增第二套绘制语义。</para>
    /// </summary>
    private static SurfaceFrameSnapshot? BuildProbeFrame(
        Control control, ResolvedMaterial material, SurfaceRenderInputs inputs, int width, int height)
    {
        var viewport = SurfaceAmbient.ViewportOf(control);
        if (!viewport.IsValid) return null;

        var slot = string.IsNullOrEmpty(material.Slot) ? "panel_surface" : material.Slot;
        var scale = SurfaceLocMath.DipsPerPixel(control.DeviceDpi);
        var card = new SurfaceCardGeometry(
            SurfaceAmbient.IdOf(control),
            new Rectangle(
                0,
                0,
                Math.Max(1, SurfaceLocMath.PixelRound(width * scale)),
                Math.Max(1, SurfaceLocMath.PixelRound(height * scale))),
            "control",
            string.IsNullOrWhiteSpace(control.Name) ? null : control.Name,
            DepthHint: 0,
            MaterialSlot: slot);

        var container = new ResolvedContainer(
            "probe:card",
            "probe",
            "card",
            slot,
            "material",
            Parent: null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, ResolvedMaterial>(StringComparer.Ordinal) { [slot] = material },
            Array.Empty<SurfaceIssue>());
        var view = new ResolvedSurface(
            "probe", "probe", ProbeCarrier, "probe",
            new[] { container }, Array.Empty<SurfaceIssue>());

        // 槽材质单源 = Plan.FaceResolutions（PlanBundle.FindMaterial 明确「表未建 ⇒ null，不退回 Views 枚举」）。
        // 探针只构造合成计划、没有完整声明，因此必须在此按同一唯一构建点补出本槽结论；
        // 缺这一步时 Resolve 收到 null 材质并抛 surface-slot-material-missing，探针恒零样本。
        var faceResolutions = SurfaceFaceResolutionTable.Build(
            new[] { new SurfaceSlotSource("probe", slot, material) },
            SurfaceMaterialTable.Empty,
            ProbeCarrier,
            "draw");

        var plan = SurfacePlanBundle.Empty with
        {
            Views = new Dictionary<string, ResolvedSurface>(StringComparer.Ordinal) { ["probe"] = view },
            FaceResolutions = faceResolutions,
        };

        // 与生产帧同键：必须读**合并快照**（基础层 ⊕ 本窗口覆盖层）。
        // 直读 SurfaceHostFacts.Current 是默认键的基础层：窗口一旦写覆盖，探针与生产帧立刻分叉（假红/假绿）。
        var factSource = SurfaceRefreshHost.StateOfControl(control);
        var hostFacts = factSource is null
            ? SurfaceHostFacts.CurrentFor(ProbeCarrier, SurfaceHostFacts.DefaultView)
            : factSource.CurrentFor(ProbeCarrier, SurfaceHostFacts.DefaultView);
        // 宿主已登记的背景源优先（探针不自造纹理帧；输入里的 Backdrop 位图只用于期望位图的直接绘制）。
        var facts = SurfaceRenderFactsReader.Read(null, hostFacts);
        var gather = new SurfaceGatherFrame(
            plan,
            SurfaceDecorBundle.Empty,
            inputs.Light,
            SurfacePointerState.Unavailable,
            SurfaceFrameBudget.Default,
            facts,
            hostFacts.Composition,
            viewport);
        var input = new SurfaceFrameInput(
            SurfaceAmbient.IdOf(control.FindForm() ?? control),
            viewport,
            inputs.Light,
            new[] { card },
            Array.Empty<string>());

        return new SurfaceFrameComposer(engine: null, log: null).Compose(input, gather);
    }

    /// <summary>期望位图：预填未换肤基线后**复刻实际的两段绘制**（静态层 → 动态 sheen），并吃冻结的同一份 light/backdrop。</summary>
    private static Bitmap ExpectedBitmap(
        ResolvedMaterial material, Color baseline, int width, int height, SurfaceRenderInputs inputs)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(baseline);
        var bounds = new Rectangle(0, 0, width, height);
        // 与实际 owner-draw 同序：静态段不含 specular，动态段只画 sheen（单趟拟合会漏掉两段时点差异 ⇒ 假绿）。
        // 引擎入口唯一 = SurfacePaintEngine（不再经 Compat 门面，避免同语义第二条绘制入口）。
        SurfacePaintEngine.Paint(
            graphics, bounds, material, inputs.Backdrop, inputs.Light, SurfacePaintScope.Static);
        SurfacePaintEngine.Paint(
            graphics, bounds, material, null, inputs.Light, SurfacePaintScope.Dynamic);
        return bitmap;
    }

    /// <summary>RGBA 欧氏距离（含 alpha）；公式单源 = <see cref="SurfaceProbeMath"/>。</summary>
    private static double Distance(Color left, Color right)
        => SurfaceProbeMath.RgbaDistance(
            left.A, left.R, left.G, left.B,
            right.A, right.R, right.G, right.B);

    /// <summary>一帧捕获结果（Bitmap/Inputs 由 using 释放；Material 为 null ⇒ 未接线）。</summary>
    private sealed class Raster : IDisposable
    {
        public ResolvedMaterial? Material;
        public string MaterialId = string.Empty;
        public Bitmap? Bitmap;
        public SurfaceRenderInputs? Inputs;
        public bool Painted;
        public string Failure = string.Empty;
        public SkinProbeFailure FailureCode = SkinProbeFailure.None;
        public Color Baseline;

        public void Dispose()
        {
            Bitmap?.Dispose();
            Bitmap = null;
            Inputs?.Dispose();
            Inputs = null;
        }
    }
}
