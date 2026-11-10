#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FrameworkAbstractions.Skinning;
using FrameworkAbstractions.WinFormsAbstractions;
using MathematicalAlgorithms.Surface;
using Modules.Common.Drawing;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// <see cref="ISkinInspector"/> 的唯一实现：把绑定快照与像素探针暴露给命令层（不泄漏绘制细节）。
/// </summary>
public sealed class SkinInspector : ISkinInspector
{
    private readonly IControlFinder? _controlFinder;

    /// <summary>
    /// 进程内像素快照（capture/against）。键 = 捕获 id。
    /// <para>生命周期 = 进程；脚本内用唯一 id，跨脚本复用同 id 会互相覆盖（这是有意的：避免隐式全局金样）。</para>
    /// </summary>
    private static readonly ConcurrentDictionary<string, PixelCapture> Captures =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>按控件查找器构造（null ⇒ 像素判定恒失败并给出原因，禁静默通过）。</summary>
    /// <param name="controlFinder">控件查找器（与 validate/get 同一寻址口径）。</param>
    public SkinInspector(IControlFinder? controlFinder) => _controlFinder = controlFinder;

    /// <inheritdoc />
    public string DescribeBinding() => SkinDiagnostics.Describe();

    /// <inheritdoc />
    public bool TryGetBinding(string key, out string value)
    {
        var snapshot = SkinDiagnostics.Current;
        value = key switch
        {
            "enabled" => snapshot.Enabled ? "true" : "false",
            "profile" => snapshot.Profile,
            "carrier" => snapshot.Carrier,
            "catalog" or "catalogcount" => snapshot.CatalogCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "layers" or "globallayers" => snapshot.GlobalLayerCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "unresolvedtokens" or "unresolved" => snapshot.UnresolvedTokenCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "attached" => snapshot.AttachedControls.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "painted" => snapshot.PaintCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "global" or "material" => snapshot.GlobalMaterial,
            "fingerprint" => snapshot.Fingerprint,
            _ => null,
        };

        value ??= string.Empty;
        return value.Length > 0 || key is "profile" or "carrier" or "global" or "material" or "fingerprint";
    }

    /// <inheritdoc />
    public string DescribeUnresolved() => SkinDiagnostics.DescribeUnresolved();

    /// <inheritdoc />
    public bool TryInspectChannel(string controlName, out string evidence)
    {
        if (_controlFinder is null)
        {
            evidence = "IControlFinder 未注册（控件寻址不可用）";
            return false;
        }

        var control = _controlFinder.FindByName<Control>(controlName);
        if (control is null)
        {
            evidence = $"未找到控件 '{controlName}'";
            return false;
        }

        // 判据单源：通道 + 达成条件由 SkinDecorator.Judge 给出（禁在断言侧再组合白名单 + 材质）。
        var channel = SkinDecorator.ResolveChannel(control);
        var judgment = SkinDecorator.Judge(control);
        evidence = $"channel={channel} " + judgment.Describe();
        return judgment.Released;
    }

    /// <inheritdoc />
    public bool TryInspectPixels(string controlName, SkinPixelCriteria criteria, out string evidence)
    {
        if (!TryResolve(controlName, out var control, out evidence)) return false;

        // 像素判据只对 owner-draw 成立：属性通道没有 owner-draw 像素，也没有「材质落像素」这回事。
        // 旧实现此处直接 return true（以通道判据冒充像素判据），使 skin-pixels 对内容控件恒假通过；
        // 结构判据请改用 assert skin-channel。
        var channel = SkinDecorator.ResolveChannel(control);
        if (channel != SkinChannel.OwnerDraw)
        {
            evidence = $"skin.pixels-not-applicable channel={channel}（像素判据只适用于 owner-draw；结构判据用 assert skin-channel）"
                       + " " + SkinDecorator.Judge(control!).Describe();
            return false;
        }

        // 只读实测：运行时只判「材质是否真的落像素」，不与实现自绘的期望比对（同源自证）
        var report = SkinPixelProbe.Probe(control!, Math.Max(0, criteria.Grid));
        evidence = report.Describe();
        var unresolved = SkinDiagnostics.DescribeUnresolved();

        if (report.Samples.Count == 0)
        {
            evidence += string.IsNullOrEmpty(report.Failure)
                ? " 无法采样（尺寸为 0）"
                : $" 绘制中止/未执行（{report.Failure}）";
            return false;
        }

        var max = report.MaxDelta;

        if (criteria.ExpectBaseline)
        {
            if (max > criteria.BaselineEpsilon)
            {
                evidence += $" 未回到基线（maxDelta={max:0.0} > ε={criteria.BaselineEpsilon:0.0}；maxPoint={report.MaxPoint}） "
                            + report.Detail();
                return false;
            }

            return true;
        }

        if (max < criteria.MinDelta)
        {
            evidence += $" 材质未落像素（maxDelta={max:0.0} < {criteria.MinDelta:0.0}；疑似 token 未换值或开关关闭）"
                        + (unresolved.Length > 0 ? " " + unresolved : string.Empty)
                        + " " + report.Detail();
            return false;
        }

        if (max > criteria.MaxDelta)
        {
            evidence += $" 偏移超上界（maxDelta={max:0.0} > {criteria.MaxDelta:0.0}；maxPoint={report.MaxPoint}） "
                        + report.Detail();
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public bool TryCapturePixels(string controlName, int grid, string captureId, out string evidence)
    {
        if (string.IsNullOrWhiteSpace(captureId))
        {
            evidence = "capture 缺少 id";
            return false;
        }

        if (!TryResolve(controlName, out var control, out evidence)) return false;

        var report = SkinPixelProbe.Probe(control!, Math.Max(0, grid));
        if (report.Samples.Count == 0)
        {
            evidence = report.Describe() + " 无法采样（尺寸为 0 或绘制中止）";
            return false;
        }

        var pixels = report.Samples.ToDictionary(
            sample => sample.Point,
            sample => sample.Actual,
            StringComparer.Ordinal);
        Captures[captureId] = new PixelCapture(report.Samples.Count, pixels);
        evidence = $"capture={captureId} grid={grid} samples={report.Samples.Count} maxDelta={report.MaxDelta:0.0} maxPoint={report.MaxPoint}";
        return true;
    }

    /// <inheritdoc />
    public bool TryComparePixels(string controlName, int grid, string captureId, SkinPixelCriteria criteria, out string evidence)
    {
        if (string.IsNullOrWhiteSpace(captureId))
        {
            evidence = "against 缺少 id";
            return false;
        }

        if (!Captures.TryGetValue(captureId, out var capture))
        {
            evidence = $"未找到像素快照 '{captureId}'（需先 assert skin-pixels capture={captureId}）";
            return false;
        }

        if (!TryResolve(controlName, out var control, out evidence)) return false;

        var report = SkinPixelProbe.Probe(control!, Math.Max(0, grid));
        if (report.Samples.Count == 0)
        {
            evidence = report.Describe() + " 无法采样（尺寸为 0 或绘制中止）";
            return false;
        }

        if (report.Samples.Count != capture.Count)
        {
            evidence = $"采样点数与快照不一致（当前 {report.Samples.Count}，快照 {capture.Count}；grid 必须与捕获时一致）";
            return false;
        }

        var deltas = new List<(string Point, double Delta, Color Actual, Color Reference)>(report.Samples.Count);
        foreach (var sample in report.Samples)
        {
            if (!capture.Pixels.TryGetValue(sample.Point, out var reference))
            {
                evidence = $"快照缺少采样点 '{sample.Point}'（grid 与捕获时不一致）";
                return false;
            }

            deltas.Add((sample.Point, RgbaDistance(sample.Actual, reference), sample.Actual, reference));
        }

        var maxPoint = deltas.OrderByDescending(entry => entry.Delta).First();
        var max = maxPoint.Delta;
        var mean = deltas.Average(entry => entry.Delta);

        // 失败时把最偏离的点（最多 6 个）连同参考/实际色一起写出，避免只报一句不匹配。
        var offending = string.Join(" ", deltas
            .Where(entry => entry.Delta > Math.Max(criteria.BaselineEpsilon, criteria.ExpectBaseline ? 0 : criteria.MinDelta))
            .OrderByDescending(entry => entry.Delta)
            .Take(6)
            .Select(entry => $"{entry.Point}={entry.Actual.ToHex()}/{entry.Reference.ToHex()}({entry.Delta:0.0})"));

        evidence = $"against={captureId} grid={grid} samples={deltas.Count} maxDelta={max:0.0} meanDelta={mean:0.0} maxPoint={maxPoint.Point}"
                   + (offending.Length > 0 ? " diff=" + offending : string.Empty);

        var lower = criteria.ExpectBaseline ? 0 : criteria.MinDelta;
        var upper = criteria.ExpectBaseline ? criteria.BaselineEpsilon : criteria.MaxDelta;

        if (max < lower)
        {
            evidence += $" 相对快照变化不足（maxDelta={max:0.0} < {lower:0.0}）";
            return false;
        }

        if (max > upper)
        {
            evidence += $" 相对快照变化超上界（maxDelta={max:0.0} > {upper:0.0}）";
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public bool TryInspectRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, out string evidence)
    {
        if (!TryProbeRegion(hostName, region, criteria, out var report, out evidence)) return false;

        var max = report!.MaxDelta;

        if (criteria.ExpectBaseline)
        {
            if (max > criteria.BaselineEpsilon)
            {
                evidence = report.Describe()
                           + $" 未回到基线（maxDelta={max:0.0} > ε={criteria.BaselineEpsilon:0.0}；maxPoint={report.MaxPoint}） "
                           + report.Detail();
                return false;
            }

            return true;
        }

        if (max < criteria.MinDelta)
        {
            evidence = report.Describe()
                       + $" 区域像素变化不足（maxDelta={max:0.0} < {criteria.MinDelta:0.0}；页面级光照未落像素或被排除区吃光） "
                       + report.Detail();
            return false;
        }

        if (max > criteria.MaxDelta)
        {
            evidence = report.Describe()
                       + $" 区域像素变化超上界（maxDelta={max:0.0} > {criteria.MaxDelta:0.0}；maxPoint={report.MaxPoint}） "
                       + report.Detail();
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public bool TryCaptureRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, string captureId, out string evidence)
    {
        if (string.IsNullOrWhiteSpace(captureId))
        {
            evidence = "capture 缺少 id";
            return false;
        }

        if (!TryProbeRegion(hostName, region, criteria, out var report, out evidence)) return false;

        var pixels = report!.Samples.ToDictionary(sample => sample.Point, sample => sample.Actual, StringComparer.Ordinal);
        Captures[captureId] = new PixelCapture(report.Samples.Count, pixels);
        evidence = $"region-capture={captureId} grid={criteria.Grid} " + report.Describe();
        return true;
    }

    /// <inheritdoc />
    public bool TryCompareRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, string captureId, out string evidence)
    {
        if (string.IsNullOrWhiteSpace(captureId))
        {
            evidence = "against 缺少 id";
            return false;
        }

        if (!Captures.TryGetValue(captureId, out var capture))
        {
            evidence = $"未找到像素快照 '{captureId}'（需先 assert skin-region capture={captureId}）";
            return false;
        }

        if (!TryProbeRegion(hostName, region, criteria, out var report, out evidence)) return false;
        return CompareWithCapture(report!, capture, captureId, criteria, out evidence);
    }

    /// <summary>区域探针：解析宿主 → 解析排除矩形 → 实测。失败写结构化证据（不静默通过）。</summary>
    private bool TryProbeRegion(
        string hostName, SkinRegionSpec region, SkinPixelCriteria criteria,
        out SkinActualReport? report, out string evidence)
    {
        report = null;
        if (_controlFinder is null)
        {
            evidence = "IControlFinder 未注册（控件寻址不可用）";
            return false;
        }

        var host = _controlFinder.FindByName<Control>(hostName);
        if (host is null)
        {
            evidence = $"未找到区域宿主 '{hostName}'";
            return false;
        }

        var excluded = new List<SkinRect>();
        foreach (var name in region.ExcludeControls ?? Array.Empty<string>())
        {
            var control = _controlFinder.FindByName<Control>(name);
            if (control is null)
            {
                evidence = $"排除控件 '{name}' 未找到（不能静默把卡片像素计入页面光统计）";
                return false;
            }

            excluded.Add(Inflate(ToHostClient(host, control), region.ExcludeMargin));
        }

        foreach (var rect in region.ExcludeRects ?? Array.Empty<SkinRect>())
            excluded.Add(Inflate(rect, region.ExcludeMargin));

        var probed = SkinPixelProbe.ProbeRegion(
            host, new SkinRect(region.X, region.Y, region.Width, region.Height), excluded, criteria.Grid);

        if (probed.Samples.Count == 0)
        {
            evidence = probed.Describe() + " 区域无可用采样点（区域为空/全部被排除/绘制中止）";
            return false;
        }

        report = probed;
        evidence = probed.Describe();
        return true;
    }

    /// <summary>把控件客户区矩形换算到宿主客户区坐标（屏幕坐标中转，跨父级/非直接子级都成立）。</summary>
    private static SkinRect ToHostClient(Control host, Control control)
    {
        var screen = control.RectangleToScreen(control.ClientRectangle);
        var local = host.RectangleToClient(screen);
        return new SkinRect(local.X, local.Y, local.Width, local.Height);
    }

    /// <summary>排除矩形外扩（阴影带/描边/装饰）。</summary>
    private static SkinRect Inflate(SkinRect rect, int margin)
    {
        if (margin <= 0) return rect;
        return new SkinRect(rect.X - margin, rect.Y - margin, rect.Width + margin * 2, rect.Height + margin * 2);
    }

    /// <summary>当前实测报告 vs 快照逐点比差（上下界同时判；失败输出最偏离点）。</summary>
    private static bool CompareWithCapture(
        SkinActualReport report, PixelCapture capture, string captureId, SkinPixelCriteria criteria, out string evidence)
    {
        if (report.Samples.Count != capture.Count)
        {
            evidence = $"采样点数与快照不一致（当前 {report.Samples.Count}，快照 {capture.Count}；区域/grid 必须与捕获时一致）";
            return false;
        }

        var deltas = new List<(string Point, double Delta, Color Actual, Color Reference)>(report.Samples.Count);
        foreach (var sample in report.Samples)
        {
            if (!capture.Pixels.TryGetValue(sample.Point, out var reference))
            {
                evidence = $"快照缺少采样点 '{sample.Point}'（区域/grid 与捕获时不一致）";
                return false;
            }

            deltas.Add((sample.Point, RgbaDistance(sample.Actual, reference), sample.Actual, reference));
        }

        var maxPoint = deltas.OrderByDescending(entry => entry.Delta).First();
        var max = maxPoint.Delta;
        var mean = deltas.Average(entry => entry.Delta);
        var threshold = Math.Max(criteria.BaselineEpsilon, criteria.ExpectBaseline ? 0 : criteria.MinDelta);
        var offending = string.Join(" ", deltas
            .Where(entry => entry.Delta > threshold)
            .OrderByDescending(entry => entry.Delta)
            .Take(6)
            .Select(entry => $"{entry.Point}={entry.Actual.ToHex()}/{entry.Reference.ToHex()}({entry.Delta:0.0})"));

        evidence = $"against={captureId} samples={deltas.Count} maxDelta={max:0.0} meanDelta={mean:0.0} maxPoint={maxPoint.Point}"
                   + (offending.Length > 0 ? " diff=" + offending : string.Empty);

        var lower = criteria.ExpectBaseline ? 0 : criteria.MinDelta;
        var upper = criteria.ExpectBaseline ? criteria.BaselineEpsilon : criteria.MaxDelta;

        if (max < lower)
        {
            evidence += $" 相对快照变化不足（maxDelta={max:0.0} < {lower:0.0}）";
            return false;
        }

        if (max > upper)
        {
            evidence += $" 相对快照变化超上界（maxDelta={max:0.0} > {upper:0.0}）";
            return false;
        }

        return true;
    }

    private bool TryResolve(string controlName, out Control? control, out string evidence)
    {
        control = null;
        if (_controlFinder is null)
        {
            evidence = "IControlFinder 未注册（控件寻址不可用）";
            return false;
        }

        control = _controlFinder.FindByName<Control>(controlName);
        if (control is null)
        {
            evidence = $"未找到控件 '{controlName}'";
            return false;
        }

        // 判据单源：通道 + 达成条件由 SkinDecorator.Judge 给出（禁在断言侧再组合白名单 + 材质）。
        var judgment = SkinDecorator.Judge(control);
        if (!judgment.Released)
        {
            evidence = $"控件 '{controlName}' 判据未通过（{judgment.Code}）— {judgment.Detail}"
                       + $"（{SkinDiagnostics.Describe()}）";
            return false;
        }

        evidence = string.Empty;
        return true;
    }

    private static double RgbaDistance(Color left, Color right)
        => SurfaceProbeMath.RgbaDistance(left.A, left.R, left.G, left.B, right.A, right.R, right.G, right.B);

    /// <summary>像素快照（只存实际色；标签 → 色）。</summary>
    private sealed record PixelCapture(int Count, IReadOnlyDictionary<string, Color> Pixels);
}
