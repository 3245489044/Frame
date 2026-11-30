#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Diagnostics;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 事务级观测账（观测所有权的唯一载体）：布局/主题由各自生产者在同一帧内记账，
/// 由**唯一消费者**（事实出口事务）一次性取走并复位。
/// <para>为什么需要：观测原先放在 <c>UiKernelEntry</c> 的静态字段里、被两个入口读后清零，
/// 谁先跑谁吃掉观测（E2）。账本把「记账」与「消费」拆开：写者只写，消费者只取一次。</para>
/// <para>并发契约：与生产侧同一 UI 线程；<see cref="Consume"/> 之后账本清零，跨帧不残留。</para>
/// </summary>
internal sealed class UiObservationLedger
{
    private LayoutProjectionStats _projection = LayoutProjectionStats.Empty;
    private LayoutVerdictFacts _layoutVerdict = LayoutVerdictFacts.None;
    private double _layoutMs;
    private long _leafCalibrations;
    private int _themeBindBytes;
    private int _themePushBytes;
    private int _themeViewers;
    private string _themeGlass = "-";

    /// <summary>最近一次布局投影度量（目标数/变更数/投影稳定位）。</summary>
    internal void RecordProjection(LayoutProjectionStats stats) => _projection = stats;

    /// <summary>布局结算裁决（收敛结论的唯一载体；投影稳定位不参与本字段）。</summary>
    internal void RecordLayoutVerdict(string scope, int passes, int remaining, bool converged)
        => _layoutVerdict = new LayoutVerdictFacts(
            true, string.IsNullOrEmpty(scope) ? "(all)" : scope, passes, remaining, converged);

    /// <summary>布局结算耗时（每块一个 Stopwatch；≤0 不计入，保持「空样本不占窗口」）。</summary>
    internal void RecordCompute(double elapsedMs)
    {
        if (elapsedMs <= 0) return;
        _layoutMs += elapsedMs;
    }

    /// <summary>叶控件原生高度回流累计数。</summary>
    internal void RecordLeafCalibrations(long count) => _leafCalibrations = count;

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

        var observed = new FrameObservations(
            _projection,
            _layoutVerdict,
            Math.Round(_layoutMs, 1),
            unchecked((int)_leafCalibrations),
            theme,
            UiKernelEntry.CurrentAnchorFacts(),
            (material ?? NullMaterialSource.Instance).LightDegradedByReason());

        Reset();
        return observed;
    }

    /// <summary>清零（消费后 / 测试复位共用；单一实现）。</summary>
    internal void Reset()
    {
        _projection = LayoutProjectionStats.Empty;
        _layoutVerdict = LayoutVerdictFacts.None;
        _layoutMs = 0;
        _leafCalibrations = 0;
        _themeBindBytes = 0;
        _themePushBytes = 0;
        _themeViewers = 0;
        _themeGlass = "-";
    }
}
