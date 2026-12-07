#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ContractFramework.Runtime;
using FrameworkAbstractions.Skinning;
using FrameworkAbstractions.WinFormsAbstractions;
using MathematicalAlgorithms.Surface;
using Modules.Common.Drawing;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Diagnostics;

namespace FrontEndDriven.WinForms.Paint.Carrier.Diagnostics;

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

    /// <summary>
    /// capture 尝试的失败记录（键 = 捕获 id）。与 <see cref="Captures"/> 互补：
    /// 前者只收成功快照，本表记录「同 id 的 capture 确实执行过但失败」，使 <c>against</c> 能区分
    /// 「使用者漏写 capture」与「capture 已执行但没采到样」——后者才是真实原因，不能再报成前者。
    /// </summary>
    private static readonly ConcurrentDictionary<string, string> CaptureFailures =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>两张进程级诊断表的共同容量上限（超出按记录顺序淘汰最旧，避免唯一 id 无限增长）。</summary>
    internal const int CaptureTableCapacity = 256;

    private static readonly object CaptureTrimGate = new();
    private static readonly Queue<string> CaptureOrder = new();
    private static readonly Queue<string> CaptureFailureOrder = new();

    /// <summary>
    /// 下界/相对判据的能力缺口（**唯一文案来源**）：<c>MinDelta</c> 只证「偏离未换肤基线」，
    /// 相对快照只证「两帧不同」；二者都不含期望色，因此**不能**推出「渲染正确」。
    /// </summary>
    private const string RenderCorrectnessGap =
        " criterion=material-landed(下界偏离基线) render-correctness=undecidable"
        + " requires=pixel-export|region-sampling|expected-color(golden)";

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
    public SkinChannelVerdict TryInspectChannel(string controlName, out string evidence)
    {
        if (_controlFinder is null)
        {
            evidence = "IControlFinder 未注册（控件寻址不可用）";
            return SkinChannelVerdict.Fail;
        }

        var control = _controlFinder.FindByName<Control>(controlName);
        if (control is null)
        {
            evidence = $"未找到控件 '{controlName}'";
            return SkinChannelVerdict.Fail;
        }

        // 判据单源：通道 + 达成条件由 SkinDecorator.Judge 给出（禁在断言侧再组合白名单 + 材质）。
        var channel = SkinDecorator.ResolveChannel(control);
        var judgment = SkinDecorator.Judge(control);
        evidence = $"channel={channel} " + judgment.Describe();

        // 结构轴与像素轴分离：属性通道的 NotApplicable = 已接管但不产出像素证据，不是失败。
        if (judgment.Applicability == JudgmentApplicability.NotApplicable)
        {
            if (channel == SurfaceChannelKind.Property && SkinDecorator.IsPropertyChannelOwned(control))
            {
                evidence += " verdict-scope=structural-only（属性通道已接管，像素判据不适用；"
                            + "渲染正确性需像素导出 / 区域采样 / 期望色）";
                return SkinChannelVerdict.StructuralOnly;
            }

            evidence += " 结构判据无事实支撑（NotApplicable 且属性通道未接管）";
            return SkinChannelVerdict.Fail;
        }

        return judgment.Released ? SkinChannelVerdict.Pass : SkinChannelVerdict.Fail;
    }

    /// <inheritdoc />
    public bool TryInspectPixels(string controlName, SkinPixelCriteria criteria, out string evidence)
    {
        // 通道门禁单源（inspect/capture/against 共用）：像素判据只对 owner-draw 成立。
        // 属性通道（GroupBox/Label/Button…）没有 owner-draw 像素，也没有「材质落像素」这回事；
        // 旧实现此处直接 return true（以通道判据冒充像素判据），使 skin-pixels 对内容控件恒假通过；
        // 结构判据请改用 assert skin-channel。
        if (!TryResolveProbeTarget(controlName, out var control, out evidence)) return false;

        // 只读实测：运行时只判「材质是否真的落像素」，不与实现自绘的期望比对（同源自证）
        var report = SkinPixelProbe.Probe(control!, Math.Max(0, criteria.Grid));
        evidence = report.Describe() + DescribeLightProbe();
        var unresolved = SkinDiagnostics.DescribeUnresolved();

        if (report.Samples.Count == 0)
        {
            evidence += DescribeNoSamples(report);
            return false;
        }

        var max = report.MaxDelta;

        // 判据单源：三分支由 SurfacePixelVerdictKernel 唯一判定，本处只按分支选文案。
        var verdict = JudgePixels(criteria, max);
        if (!verdict.Passed)
        {
            evidence += verdict.Branch switch
            {
                SurfacePixelVerdictBranch.BaselineExceeded =>
                    $" 未回到基线（maxDelta={max:0.0} > ε={criteria.BaselineEpsilon:0.0}；maxPoint={report.MaxPoint}） "
                    + report.Detail(),
                SurfacePixelVerdictBranch.BelowMinimum =>
                    $" 材质未落像素（maxDelta={max:0.0} < {criteria.MinDelta:0.0}；疑似 token 未换值或开关关闭）"
                    + (unresolved.Length > 0 ? " " + unresolved : string.Empty)
                    + " " + report.Detail(),
                // 不可判定不得借用「超上界」的文案：maxDelta 不是有限数时，说它「大于上界」是假话。
                SurfacePixelVerdictBranch.Undeterminable =>
                    $" 像素判据不可判定（maxDelta={max} 非有限数；样本或探针产出坏值） " + report.Detail(),
                _ => $" 偏移超上界（maxDelta={max:0.0} > {criteria.MaxDelta:0.0}；maxPoint={report.MaxPoint}） "
                     + report.Detail(),
            };
            return false;
        }

        // 下界通过只证明「偏离未换肤基线」，不证明「渲染正确」：结论必须显式标为不可判定。
        evidence += RenderCorrectnessGap;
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

        if (!TryResolveProbeTarget(controlName, out var control, out var reason))
        {
            RecordCaptureFailure(captureId, reason);
            evidence = reason;
            return false;
        }

        var report = SkinPixelProbe.Probe(control!, Math.Max(0, grid));
        if (report.Samples.Count == 0)
        {
            var noSamples = DescribeNoSamples(report);
            evidence = report.Describe() + noSamples;
            RecordCaptureFailure(captureId, noSamples.Trim());
            return false;
        }

        var pixels = report.Samples.ToDictionary(
            sample => sample.Point,
            sample => sample.Actual,
            StringComparer.Ordinal);
        RecordCapture(captureId, new PixelCapture(report.Samples.Count, pixels));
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

        // 先解析控件与通道：控件不可寻址 / 判据不适用才是第一原因，快照缺失只是它的下游后果。
        // 旧实现先查快照，于是 capture 明明执行过（只是失败）也被报成「需先 capture」，把根因降级成脚本顺序问题。
        if (!TryResolveProbeTarget(controlName, out var control, out evidence)) return false;

        if (!Captures.TryGetValue(captureId, out var capture))
        {
            evidence = DescribeMissingCapture(captureId, "skin-pixels");
            return false;
        }

        var report = SkinPixelProbe.Probe(control!, Math.Max(0, grid));
        if (report.Samples.Count == 0)
        {
            evidence = report.Describe() + DescribeNoSamples(report);
            return false;
        }

        return CompareWithCapture(report, capture, captureId, criteria, CompareScope.Control, grid, out evidence);
    }

    /// <inheritdoc />
    public bool TryInspectRegion(string hostName, SkinRegionSpec region, SkinPixelCriteria criteria, out string evidence)
    {
        if (!TryResolveRegion(hostName, region, out var host, out var excluded, out evidence)) return false;
        if (!TryProbeRegion(host!, excluded, region, criteria, out var report, out evidence))
        {
            // 采样失败同样要带光上下文：区域采样为空/全被排除时，「光有没有打到宿主」是首要区分事实。
            evidence += DescribeLightProbe();
            return false;
        }
        evidence += DescribeLightProbe();

        var max = report!.MaxDelta;

        // 判据单源：与控件入口同一判据核（区域/单点「实测」同义），本处只按分支选文案。
        var verdict = JudgePixels(criteria, max);
        if (!verdict.Passed)
        {
            evidence = report.Describe() + (verdict.Branch switch
            {
                SurfacePixelVerdictBranch.BaselineExceeded =>
                    $" 未回到基线（maxDelta={max:0.0} > ε={criteria.BaselineEpsilon:0.0}；maxPoint={report.MaxPoint}） "
                    + report.Detail(),
                SurfacePixelVerdictBranch.BelowMinimum =>
                    $" 区域像素变化不足（maxDelta={max:0.0} < {criteria.MinDelta:0.0}；页面级光照未落像素或被排除区吃光） "
                    + report.Detail(),
                // 同上：坏输入必须有自己的文案，不得落进「超上界」。
                SurfacePixelVerdictBranch.Undeterminable =>
                    $" 像素判据不可判定（maxDelta={max} 非有限数；样本或探针产出坏值） " + report.Detail(),
                _ => $" 区域像素变化超上界（maxDelta={max:0.0} > {criteria.MaxDelta:0.0}；maxPoint={report.MaxPoint}） "
                     + report.Detail(),
            })
            // 失败证据必须带光探针：maxDelta=0 时「无光帧 / 锚点未落在宿主」与「材质没落像素」是两类不同红因，
            // 只留采样数字会让读者把它误判成装饰链缺陷。
            + DescribeLightProbe();
            return false;
        }

        // 区域下界同样只证「变了」，不证「对」：渲染正确性仍不可判定（需金样/期望色）。
        evidence += RenderCorrectnessGap;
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

        if (!TryResolveRegion(hostName, region, out var host, out var excluded, out evidence)
            || !TryProbeRegion(host!, excluded, region, criteria, out var report, out evidence))
        {
            RecordCaptureFailure(captureId, evidence);
            return false;
        }

        var pixels = report!.Samples.ToDictionary(sample => sample.Point, sample => sample.Actual, StringComparer.Ordinal);
        RecordCapture(captureId, new PixelCapture(report.Samples.Count, pixels));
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

        // 先解析宿主：控件不可寻址才是第一原因，快照缺失只是它的下游后果（与 TryComparePixels 同一口径）。
        if (!TryResolveRegion(hostName, region, out var host, out var excluded, out evidence)) return false;

        if (!Captures.TryGetValue(captureId, out var capture))
        {
            evidence = DescribeMissingCapture(captureId, "skin-region");
            return false;
        }

        if (!TryProbeRegion(host!, excluded, region, criteria, out var report, out evidence)) return false;
        return CompareWithCapture(report!, capture, captureId, criteria, CompareScope.Region, criteria.Grid, out evidence);
    }

    /// <summary>
    /// 渲染正确性判据（**当前唯一能给出 pass/fail 的像素判据**）：实测 vs 独立金样 PNG。
    /// <para>为什么只有它能判"对"：下界判据（<see cref="SkinPixelCriteria.MinDelta"/>）只证"偏离了未换肤基线"，
    /// 相对快照比差只证"两帧不同"；两者都不含"期望色"。金样的期望只来自文件（非绘制实现自绘），
    /// 因此不存在同源自证。命令层接线（<c>assert skin-golden</c>）不在本类范围内。</para>
    /// </summary>
    /// <param name="controlName">目标控件名（与 skin-pixels 同一寻址口径）。</param>
    /// <param name="goldenPath">金样 PNG；同名 <c>.golden.json</c> 必须存在且来源在白名单内。</param>
    /// <param name="evidence">单行证据（金样哈希/差异占比/边界带差异）。</param>
    /// <returns>仅当金样判定为 <c>Match</c> 时为 true；Unknown/Mismatch 均为 false。</returns>
    public bool TryInspectGolden(string controlName, string goldenPath, out string evidence)
    {
        if (string.IsNullOrWhiteSpace(goldenPath))
        {
            evidence = "golden 判据缺少金样路径（空路径恒不可判定）";
            return false;
        }

        // 与像素探针共用同一门禁：金样也只对 owner-draw 成立（属性通道没有本控件像素）。
        if (!TryResolveProbeTarget(controlName, out var control, out evidence)) return false;

        var report = SkinPixelProbe.InspectAgainstGolden(control!, material: null, goldenPath);
        evidence = report.Describe() + DescribeLightProbe();
        return report.Passed;
    }

    /// <summary>区域探针的解析段（唯一解析点）：宿主 → 排除矩形（控件换算到宿主客户区）。失败写结构化证据。</summary>
    private bool TryResolveRegion(
        string hostName, SkinRegionSpec region, out Control? host, out List<SkinRect> excluded, out string evidence)
    {
        host = null;
        excluded = new List<SkinRect>();
        if (_controlFinder is null)
        {
            evidence = "IControlFinder 未注册（控件寻址不可用）";
            return false;
        }

        host = _controlFinder.FindByName<Control>(hostName);
        if (host is null)
        {
            evidence = $"未找到区域宿主 '{hostName}'";
            return false;
        }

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

        evidence = string.Empty;
        return true;
    }

    /// <summary>区域探针的执行段：已解析宿主 → 实测。失败写结构化证据（不静默通过）。</summary>
    private static bool TryProbeRegion(
        Control host, List<SkinRect> excluded, SkinRegionSpec region, SkinPixelCriteria criteria,
        out SkinActualReport? report, out string evidence)
    {
        var probed = SkinPixelProbe.ProbeRegion(
            host, new SkinRect(region.X, region.Y, region.Width, region.Height), excluded, criteria.Grid);

        if (probed.Samples.Count == 0)
        {
            report = null;
            evidence = probed.Describe() + DescribeNoSamples(probed);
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

    /// <summary>比差作用域：只影响 evidence 文案（<c>grid=</c> 字段与「区域/」前缀），不影响算法。</summary>
    private enum CompareScope
    {
        /// <summary>整控件（<c>against</c>）：evidence 带 <c>grid=</c>。</summary>
        Control,

        /// <summary>宿主区域（<c>skin-region against</c>）：evidence 不带 <c>grid=</c>，差异文案带「区域/」前缀。</summary>
        Region,
    }

    /// <summary>
    /// 比差唯一实现：当前实测报告 vs 快照逐点比差（失败输出最偏离点）。
    /// <para>为什么只有一份：控件 against 与区域 against 的比差口径必须一致，唯一差别只是 evidence 呈现，
    /// 该差别由 <paramref name="scope"/> 表达；拆成两套实现会让容差/比较口径改一处漏一处。</para>
    /// <para>判定不在此处：上下界比较由 <see cref="SurfacePixelVerdictKernel"/> 唯一裁决，本方法只算逐点距离。</para>
    /// </summary>
    private static bool CompareWithCapture(
        SkinActualReport report, PixelCapture capture, string captureId, SkinPixelCriteria criteria,
        CompareScope scope, int grid, out string evidence)
    {
        var scopePrefix = scope == CompareScope.Region ? "区域/" : string.Empty;
        if (report.Samples.Count != capture.Count)
        {
            evidence = $"采样点数与快照不一致（当前 {report.Samples.Count}，快照 {capture.Count}；{scopePrefix}grid 必须与捕获时一致）";
            return false;
        }

        var deltas = new List<(string Point, double Delta, Color Actual, Color Reference)>(report.Samples.Count);
        foreach (var sample in report.Samples)
        {
            if (!capture.Pixels.TryGetValue(sample.Point, out var reference))
            {
                evidence = $"快照缺少采样点 '{sample.Point}'（{scopePrefix}grid 与捕获时不一致）";
                return false;
            }

            deltas.Add((sample.Point, RgbaDistance(sample.Actual, reference), sample.Actual, reference));
        }

        var maxPoint = deltas.OrderByDescending(entry => entry.Delta).First();
        var max = maxPoint.Delta;
        var mean = deltas.Average(entry => entry.Delta);
        var threshold = Math.Max(criteria.BaselineEpsilon, criteria.ExpectBaseline ? 0 : criteria.MinDelta);

        // 失败时把最偏离的点（最多 6 个）连同参考/实际色一起写出，避免只报一句不匹配。
        var offending = string.Join(" ", deltas
            .Where(entry => entry.Delta > threshold)
            .OrderByDescending(entry => entry.Delta)
            .Take(6)
            .Select(entry => $"{entry.Point}={entry.Actual.ToHex()}/{entry.Reference.ToHex()}({entry.Delta:0.0})"));

        evidence = $"against={captureId}"
                   + (scope == CompareScope.Control ? $" grid={grid}" : string.Empty)
                   + $" samples={deltas.Count} maxDelta={max:0.0} meanDelta={mean:0.0} maxPoint={maxPoint.Point}"
                   + (offending.Length > 0 ? " diff=" + offending : string.Empty);

        // 判据单源：与 inspect/region 共用同一判据核（旧实现此处把三分支压成 lower/upper，判据等价但形态不同）。
        var verdict = JudgePixels(criteria, max);
        if (!verdict.Passed)
        {
            evidence += verdict.Branch == SurfacePixelVerdictBranch.Undeterminable
                ? $" 像素判据不可判定（maxDelta={max} 非有限数；样本或探针产出坏值）"
                : verdict.Branch == SurfacePixelVerdictBranch.BaselineExceeded
                    ? $" 相对快照变化超上界（maxDelta={max:0.0} > {verdict.UpperBound:0.0}）"
                    : verdict.Branch == SurfacePixelVerdictBranch.BelowMinimum
                        ? $" 相对快照变化不足（maxDelta={max:0.0} < {verdict.LowerBound:0.0}）"
                        : $" 相对快照变化超上界（maxDelta={max:0.0} > {verdict.UpperBound:0.0}）";
            return false;
        }

        // 与快照比差只证「两帧不同」，方向不明：渲染正确性不可判定（需独立金样/期望色）。
        evidence += RenderCorrectnessGap;
        return true;
    }

    /// <summary>
    /// 像素判据适配（criteria → 判据核入参）：三条入口（inspect / region / against）唯一的判据调用点。
    /// <para>阈值、模式、比较顺序都只在 <see cref="SurfacePixelVerdictKernel"/> 内决定；本方法只做入参搬运。</para>
    /// </summary>
    private static SurfacePixelVerdict JudgePixels(SkinPixelCriteria criteria, double observedMaxDelta)
        => SurfacePixelVerdictKernel.Judge(
            criteria.ExpectBaseline, criteria.BaselineEpsilon, criteria.MinDelta, criteria.MaxDelta, observedMaxDelta);

    /// <summary>
    /// 像素探针的唯一入口门禁：解析控件 → 通道必须是 owner-draw → 通道判据达成。
    /// <para>为什么单源：属性通道在装配期已被 <see cref="SkinDecorator"/> 卸掉绘制会话（<c>MaterialOf</c> 恒 null），
    /// 像素探针结构上不可用；inspect / capture / against 三条路径必须共用本判定，
    /// 否则同一控件会给出两种互相矛盾的结论（一处 pixels-not-applicable，一处「绘制中止」）。</para>
    /// </summary>
    private bool TryResolveProbeTarget(string controlName, out Control? control, out string evidence)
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

        // 通道门禁先于材质判据：属性通道先明确「这条判据不适用」，而不是让探针采到 0 样本后再说。
        var channel = SkinDecorator.ResolveChannel(control);
        if (channel != SurfaceChannelKind.OwnerDraw)
        {
            evidence = $"skin.pixels-not-applicable channel={channel}（像素判据只适用于 owner-draw；结构判据用 assert skin-channel）"
                       + " " + SkinDecorator.Judge(control).Describe();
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

    /// <summary>
    /// 光探针来源（与像素判据同行输出）：显式区分「探针只看环境光锚点」与「指针成员也在样本里」，
    /// 避免把「探针没看到光标光」读成「光源没亮」。
    /// </summary>
    private static string DescribeLightProbe()
        => SkinDiagnostics.DescribeLightProbe();

    /// <summary>零样本证据的唯一文案来源：按结构化原因码给出真实原因（禁「尺寸为 0 或绘制中止」式猜测）。</summary>
    private static string DescribeNoSamples(SkinActualReport report)
    {
        var detail = string.IsNullOrEmpty(report.Failure) ? string.Empty : $"（{report.Failure}）";
        return report.FailureCode switch
        {
            SkinProbeFailure.MaterialUnattached =>
                " 无绘制材质（控件没有 owner-draw 绘制会话，像素不可采样；结构判据用 assert skin-channel）",
            SkinProbeFailure.ControlEmpty => " 控件客户区尺寸为 0（无采样区域）" + detail,
            SkinProbeFailure.PaintNotRun => " 绘制未执行（已接线但一帧都没画）" + detail,
            SkinProbeFailure.PaintThrew => " 绘制中止" + detail,
            SkinProbeFailure.LayersFailed => " 绘制层失败" + detail,
            SkinProbeFailure.HostEmpty => " 宿主尺寸为 0（无采样区域）" + detail,
            SkinProbeFailure.RegionEmpty => " 区域为空或全部被排除" + detail,
            _ => string.IsNullOrEmpty(report.Failure) ? " 无可用采样点" : " 无法采样" + detail,
        };
    }

    /// <summary>快照缺失证据：区分「从未 capture」与「capture 已执行但失败」（后者才是真实原因）。</summary>
    private static string DescribeMissingCapture(string captureId, string captureCommand)
        => CaptureFailures.TryGetValue(captureId, out var prior)
            ? $"快照 '{captureId}' 未建立：同 id 的 capture 已执行但失败（{prior}）；against 无可比基线"
            : $"未找到像素快照 '{captureId}'（需先 assert {captureCommand} capture={captureId}）";

    /// <summary>记录一次成功快照并限制进程级容量；同 id 覆盖不重复占队列。</summary>
    private static void RecordCapture(string captureId, PixelCapture capture)
    {
        lock (CaptureTrimGate)
        {
            var isNew = !Captures.ContainsKey(captureId);
            Captures[captureId] = capture;
            CaptureFailures.TryRemove(captureId, out _);
            if (isNew) CaptureOrder.Enqueue(captureId);
            TrimCaptureTables();
        }
    }

    /// <summary>记录一次 capture 失败（供 against 分辨「漏写」与「执行过但失败」）。</summary>
    private static void RecordCaptureFailure(string captureId, string reason)
    {
        lock (CaptureTrimGate)
        {
            var isNew = !CaptureFailures.ContainsKey(captureId);
            CaptureFailures[captureId] = string.IsNullOrWhiteSpace(reason) ? "-" : reason;
            if (isNew) CaptureFailureOrder.Enqueue(captureId);
            TrimCaptureTables();
        }
    }

    /// <summary>按 FIFO 淘汰超出上限的 id；队列与字典不一致时以字典当前键为准修复。</summary>
    internal static void TrimCaptureTables()
    {
        lock (CaptureTrimGate)
        {
            while (CaptureOrder.Count > CaptureTableCapacity)
            {
                var id = CaptureOrder.Dequeue();
                Captures.TryRemove(id, out _);
            }

            while (CaptureFailureOrder.Count > CaptureTableCapacity)
            {
                var id = CaptureFailureOrder.Dequeue();
                CaptureFailures.TryRemove(id, out _);
            }

            // 反射/测试或历史写入可能绕过队列：按字典快照补足有界性，不依赖时间戳。
            TrimOverflow(Captures, CaptureOrder, CaptureTableCapacity);
            TrimOverflow(CaptureFailures, CaptureFailureOrder, CaptureTableCapacity);
        }
    }

    private static void TrimOverflow<TValue>(
        ConcurrentDictionary<string, TValue> table, Queue<string> order, int capacity)
    {
        while (table.Count > capacity)
        {
            if (order.Count == 0)
            {
                foreach (var key in table.Keys) order.Enqueue(key);
            }

            if (order.Count == 0) break;
            var id = order.Dequeue();
            table.TryRemove(id, out _);
        }
    }

    /// <summary>诊断会话清理（不删除 public 实验 API；供宿主显式开始新会话/测试隔离）。</summary>
    internal static void ClearCaptures()
    {
        lock (CaptureTrimGate)
        {
            Captures.Clear();
            CaptureFailures.Clear();
            CaptureOrder.Clear();
            CaptureFailureOrder.Clear();
        }
    }

    private static double RgbaDistance(Color left, Color right)
        => SurfaceProbeMath.RgbaDistance(left.A, left.R, left.G, left.B, right.A, right.R, right.G, right.B);

    /// <summary>像素快照（只存实际色；标签 → 色）。</summary>
    private sealed record PixelCapture(int Count, IReadOnlyDictionary<string, Color> Pixels);
}
