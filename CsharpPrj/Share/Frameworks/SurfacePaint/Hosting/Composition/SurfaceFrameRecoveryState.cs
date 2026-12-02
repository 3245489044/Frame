#nullable enable

using System;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 分层开关的滞回（**唯一状态机**）：关闭后按墙钟冷却，冷却期满试探一拍；试探再失败则冷却翻倍。
/// <para>为什么不用「整帧零回退」证明恢复：关着分层时引擎本就零回退，而失败可能恰由分层载荷引起，
/// 于是会「关→零回退→开→全回退→关」逐帧交替，比一直关更糟。冷却按墙钟计，与帧率无关。</para>
/// </summary>
internal sealed class SurfaceLayeredBackoff
{
    /// <summary>关分层后的初始冷却（毫秒）：跨过引擎瞬态，又不让恢复延迟成为可感卡顿。</summary>
    public const int InitialCooldownMs = 2000;

    /// <summary>冷却翻倍上限（毫秒）：持续失败时探测频率收敛到此。</summary>
    public const int MaxCooldownMs = 32000;

    private static long _disableTriggers;
    private static long _fallbackRetries;

    private bool _disabled;
    private long _cooldownUntil;
    private int _cooldownMs = InitialCooldownMs;
    private bool _retryInFlight;

    /// <summary>本进程进入关闭期的次数（进程级累计，跨窗口共享）。</summary>
    public static long DisableTriggers => Interlocked.Read(ref _disableTriggers);

    /// <summary>关闭期冷却满后重新试探分层的次数（进程级累计）。</summary>
    public static long FallbackRetries => Interlocked.Read(ref _fallbackRetries);

    /// <summary>本拍是否允许创建累加器。</summary>
    public bool Admitted => !_disabled;

    /// <summary>当前冷却时长（毫秒，实例级）：初始 2s，逐次翻倍，封顶 32s；试探成功一次回落。</summary>
    public int CooldownMs => _cooldownMs;

    /// <summary>
    /// 每帧一次观测（**唯一写点**）：失败 ⇒ 关闭并按当前冷却定时；无失败且关闭中 ⇒ 到期放行一次试探；
    /// 试探帧无失败 ⇒ 退避归零。
    /// </summary>
    /// <param name="layered">本拍是否真的建了累加器（未建时的失败不归因于分层）。</param>
    /// <param name="glassSlotDisabled">本拍被逐槽禁用的玻璃卡数。</param>
    /// <param name="layeredGlassHoles">本拍玻璃槽的分层缺口数。</param>
    /// <param name="now">当前时刻（<see cref="Environment.TickCount64"/> 口径）。</param>
    public void Observe(bool layered, int glassSlotDisabled, int layeredGlassHoles, long now)
    {
        if (glassSlotDisabled > 0 || layeredGlassHoles > 0)
        {
            if (layered)
            {
                _disabled = true;
                if (_retryInFlight) _cooldownMs = Math.Min(_cooldownMs * 2, MaxCooldownMs);
                _cooldownUntil = now + _cooldownMs;
                _retryInFlight = false;
                Interlocked.Increment(ref _disableTriggers);
            }

            return;
        }

        if (_disabled)
        {
            if (now >= _cooldownUntil)
            {
                _disabled = false;
                _retryInFlight = true;
                Interlocked.Increment(ref _fallbackRetries);
            }

            return;
        }

        if (_retryInFlight)
        {
            // 试探帧没有作废 ⇒ 分层载荷可用：退避归零。
            _retryInFlight = false;
            _cooldownMs = InitialCooldownMs;
        }
    }
}

/// <summary>
/// 帧恢复状态（**唯一所有者**）：跳过闸依据、缺面覆盖度、分层退避。
/// <para>旧实现把这三件事拆成 Composer 上五个互不读取的字段：可能出现「上一拍有槽禁用、但分层仍开着」
/// 或「分层已关、但跳过闸允许跳过」。此处所有输入都来自同一帧观测，结论只保留一份。</para>
/// </summary>
internal sealed class SurfaceFrameRecoveryState
{
    /// <summary>本实例的分层滞回（可读冷却用于既有公共 API）。</summary>
    public SurfaceLayeredBackoff Layered { get; } = new();

    /// <summary>上一拍是否有玻璃槽被逐槽禁用。</summary>
    public bool LastGlassSlotDisabled { get; private set; }

    /// <summary>上一拍帧级降级是否含「页场不可用 / 玻璃槽不支持」（交付侧补踢依据）。</summary>
    public bool LastFrameNeedsGlassRecovery { get; private set; }

    /// <summary>上一拍缺面卡数（覆盖度事实；与光学兑现等级分轴）。</summary>
    public int LastMissingFaces { get; private set; }

    /// <summary>上一拍缺面集合签名（卡键 + 环节；用于诊断与恢复进度判据）。</summary>
    public long LastMissingFaceSignature { get; private set; }

    /// <summary>
    /// 前置闸：本拍是否允许「输入等价 ⇒ 跳过」。
    /// <para>上一拍玻璃未兑现且存在待恢复事实 ⇒ 不得跳过。
    /// **上一拍有缺面 ⇒ 一律不得跳过**：缺面帧的输入等价不等于像素等价；
    /// 「凭空造出一拍」由 <c>SurfaceFrameAdvanceProtocol</c> 负责，且它有自己的有界预算与停止条件。</para>
    /// </summary>
    /// <param name="lastFidelity">最近一次完整合成的兑现等级。</param>
    public bool AdmitSkip(string lastFidelity)
    {
        var glassRealized =
            !string.Equals(lastFidelity, SurfaceGlassFidelityText.None, StringComparison.Ordinal)
            && !string.Equals(lastFidelity, SurfaceGlassFidelityText.Unknown, StringComparison.Ordinal);

        if (LastFrameNeedsGlassRecovery && !glassRealized) return false;
        if (LastGlassSlotDisabled && !glassRealized) return false;
        if (LastMissingFaces > 0) return false;

        return true;
    }

    /// <summary>
    /// 每帧一次观测（**唯一写点**）：槽禁用/缺面/分层失败/恢复信号全部在同一处推进。
    /// <para>只在成品帧出口调用；<c>Aborted</c> 帧不推进恢复状态（失败帧没有可归因的交付事实）。</para>
    /// </summary>
    public void ObserveFrame(in SurfaceFrameRecoveryObservation observation)
    {
        LastGlassSlotDisabled = observation.GlassSlotDisabled > 0;
        LastFrameNeedsGlassRecovery = observation.NeedsGlassRecovery;
        LastMissingFaces = observation.MissingFaces;
        LastMissingFaceSignature = observation.MissingFaceSignature;

        Layered.Observe(
            observation.Layered, observation.GlassSlotDisabled, observation.LayeredGlassHoles, observation.Now);
    }
}

/// <summary>一帧的恢复观测输入（一次性结构事实；避免多处分别读同一帧计数）。</summary>
/// <param name="Layered">本拍是否建了累加器。</param>
/// <param name="GlassSlotDisabled">本拍被逐槽禁用的玻璃卡数。</param>
/// <param name="LayeredGlassHoles">本拍玻璃槽的分层缺口数。</param>
/// <param name="MissingFaces">本拍缺面卡数。</param>
/// <param name="NeedsGlassRecovery">帧级降级是否含页场/玻璃恢复信号。</param>
/// <param name="MissingFaceSignature">本拍缺面集合签名（卡键 + 环节）。</param>
/// <param name="Now">观测时刻（<see cref="Environment.TickCount64"/> 口径）。</param>
internal readonly record struct SurfaceFrameRecoveryObservation(
    bool Layered,
    int GlassSlotDisabled,
    int LayeredGlassHoles,
    int MissingFaces,
    bool NeedsGlassRecovery,
    long MissingFaceSignature,
    long Now);
