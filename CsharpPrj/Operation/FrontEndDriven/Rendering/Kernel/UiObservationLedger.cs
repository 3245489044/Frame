#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Diagnostics;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 事务级观测账（观测所有权的唯一载体）：布局/主题由各自生产者在同一帧内记账，
/// 由**唯一消费者**（事实出口事务）一次性取走并复位。
/// <para>为什么需要：观测原先放在 <c>UiKernelEntry</c> 的静态字段里、被两个入口读后清零，
/// 谁先跑谁吃掉观测（E2）。账本把「记账」与「消费」拆开：写者只写，消费者只取一次。</para>
/// <para>多 scope：裁决按 scope 保留最近终裁；原字段给出本批聚合值，列表供逐 scope 消费。
/// projection/compute 的现有写点没有 scope 参数，因此只能按「本批观测」聚合，不能伪造 scope 归属。</para>
/// <para>并发契约：与生产侧同一 UI 线程；<see cref="Consume"/> 之后账本清零，跨帧不残留。</para>
/// </summary>
internal sealed class UiObservationLedger
{
    private readonly Dictionary<string, LayoutVerdictFacts> _layoutVerdicts =
        new(StringComparer.Ordinal);
    private readonly List<string> _layoutScopeOrder = new();

    private LayoutProjectionStats _projection = LayoutProjectionStats.Empty;
    private bool _hasProjection;
    private double _layoutMs;
    private long _leafCalibrations;
    private int _themeBindBytes;
    private int _themePushBytes;
    private int _themeViewers;
    private string _themeGlass = "-";

    /// <summary>消费次数代次：供 Capture 判断异常发生在 Consume 之前还是之后，避免误清消费后新记账。</summary>
    internal long ConsumeVersion { get; private set; }

    /// <summary>
    /// 追加一次布局投影度量。同一批可能有多个投影回执：计数求和、趟数取最大、收敛取合取，
    /// 不再让最后一个 scope 替整帧下结论。
    /// </summary>
    internal void RecordProjection(LayoutProjectionStats stats)
    {
        if (!_hasProjection)
        {
            _projection = stats;
            _hasProjection = true;
            return;
        }

        _projection = new LayoutProjectionStats(
            Passes: Math.Max(_projection.Passes, stats.Passes),
            Targets: _projection.Targets + stats.Targets,
            Splitters: _projection.Splitters + stats.Splitters,
            TotalChanged: _projection.TotalChanged + stats.TotalChanged,
            ChangedLastPass: _projection.ChangedLastPass + stats.ChangedLastPass,
            Converged: _projection.Converged && stats.Converged);
    }

    /// <summary>
    /// 布局结算裁决（收敛结论的唯一载体；投影稳定位不参与本字段）。
    /// 同一 scope 的后续终裁替换前值；不同 scope 分别保留，避免互相覆盖。
    /// </summary>
    internal void RecordLayoutVerdict(string scope, int passes, int remaining, bool converged)
    {
        var scopeKey = string.IsNullOrEmpty(scope) ? "(all)" : scope;
        if (!_layoutVerdicts.ContainsKey(scopeKey)) _layoutScopeOrder.Add(scopeKey);
        _layoutVerdicts[scopeKey] = new LayoutVerdictFacts(
            true, scopeKey, passes, remaining, converged);
    }

    /// <summary>布局结算耗时（每块一个 Stopwatch；≤0 不计入，保持「空样本不占窗口」）。</summary>
    internal void RecordCompute(double elapsedMs)
    {
        if (elapsedMs <= 0) return;
        _layoutMs += elapsedMs;
    }

    /// <summary>
    /// 叶控件原生高度回流累计数。来源是投影器的进程内累计值，因此同批多次回执取最大值，
    /// 不能按 scope 相加，也不能让后一个 scope 的较小值覆盖较大值。
    /// </summary>
    internal void RecordLeafCalibrations(long count)
    {
        if (count > _leafCalibrations) _leafCalibrations = count;
    }

    /// <summary>主题绑定载荷字节（绑定事实；不等于推送量）。</summary>
    internal void RecordThemeBind(int payloadBytes) => _themeBindBytes = payloadBytes < 0 ? 0 : payloadBytes;

    /// <summary>主题推送批量回执：viewers=0 ⇒ 未推（内容未变），pushBytes 必须为 0。</summary>
    internal void RecordThemePush(int payloadBytes, int viewers)
    {
        _themeViewers = viewers < 0 ? 0 : viewers;
        _themePushBytes = _themeViewers > 0 && payloadBytes > 0 ? payloadBytes : 0;
    }

    /// <summary>玻璃兑现终态（profile|effectiveTier|blur；无玻璃记 skipped 原因）。</summary>
    internal void RecordThemeGlass(string glass)
    {
        if (!string.IsNullOrEmpty(glass)) _themeGlass = glass;
    }

    /// <summary>
    /// 唯一消费点：把本帧观测合成不可变快照并清零。
    /// <para>两次调用之间没有第二种语义——第二次取到的是「清零后的新账」，不会被上一帧事实重复使用。</para>
    /// </summary>
    /// <param name="material">材质/光样来源（由事务注入；null ⇒ 空来源）。</param>
    internal FrameObservations Consume(IUiMaterialSource? material = null)
    {
        var theme = new ThemeFacts(
            Changed: _themeViewers > 0,
            Bytes: _themePushBytes,
            Viewers: _themeViewers,
            Glass: _themeGlass,
            BindBytes: _themeBindBytes);

        var scopeVerdicts = new List<LayoutVerdictFacts>(_layoutVerdicts.Count);
        var passes = 0;
        var remaining = 0;
        var converged = true;
        foreach (var scopeKey in _layoutScopeOrder)
        {
            var verdict = _layoutVerdicts[scopeKey];
            scopeVerdicts.Add(verdict);
            passes += verdict.Passes;
            remaining += verdict.Remaining;
            converged &= verdict.Converged;
        }

        LayoutVerdictFacts aggregateVerdict;
        if (scopeVerdicts.Count == 0)
        {
            aggregateVerdict = LayoutVerdictFacts.None;
        }
        else if (scopeVerdicts.Count == 1)
        {
            aggregateVerdict = scopeVerdicts[0];
        }
        else
        {
            aggregateVerdict = new LayoutVerdictFacts(
                true,
                $"(aggregate:{scopeVerdicts.Count})",
                passes,
                remaining,
                converged);
        }

        var observed = new FrameObservations(
            _projection,
            aggregateVerdict,
            Math.Round(_layoutMs, 1),
            unchecked((int)_leafCalibrations),
            theme,
            UiKernelEntry.CurrentAnchorFacts(),
            (material ?? NullMaterialSource.Instance).LightDegradedByReason(),
            scopeVerdicts);

        Reset();
        ConsumeVersion++;
        return observed;
    }

    /// <summary>清零（消费后 / 测试复位共用；单一实现）。</summary>
    internal void Reset()
    {
        _layoutVerdicts.Clear();
        _layoutScopeOrder.Clear();
        _projection = LayoutProjectionStats.Empty;
        _hasProjection = false;
        _layoutMs = 0;
        _leafCalibrations = 0;
        _themeBindBytes = 0;
        _themePushBytes = 0;
        _themeViewers = 0;
        _themeGlass = "-";
    }
}
