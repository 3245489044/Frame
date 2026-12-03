#nullable enable

using System;
using System.Threading;
using Share.SurfacePaint.Hosting;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 呈现模型运行时（层 3）：像素所有权状态机（legacy ⇄ composed）与就绪/停滞判据的唯一推进点。
/// <para>载体能力（接管/归还绘制、标脏、裁决发布、判重键清理）经 <see cref="IPort"/> 注入；
/// 本类只维护状态与计数，不引用任何 <c>Form/Control/Timer</c>。</para>
/// </summary>
public sealed class SurfacePresentModelRuntime
{
    /// <summary>载体呈现端口（唯一实现留在 WinForms 适配层）。</summary>
    public interface IPort
    {
        /// <summary>本拍「上屏尝试」标识：有快照用代次，无快照用上屏请求序号。</summary>
        void ReadMissKey(out long generation, out long attempt);

        void InvalidateFingerprint();

        void EnterComposed();

        void ExitComposed();

        void ReportModel(SurfacePresentModel from, SurfacePresentModelDecision decision);

        bool HasFallbacks { get; }

        void ReportFallback(bool deliveryMissStalled);

        void ReportReadyTimeout();

        void MarkDirty(string reason);
    }

    /// <summary>呈现尝试相位（**三态**：「未尝试」与「尝试未成功」不是同一事实，不压成 bool）。</summary>
    public enum PresentAttemptPhase
    {
        /// <summary>挂载未到上界、尚无首次尝试（管线还没等到机会）。</summary>
        NotAttempted = 0,

        /// <summary>已有首次尝试（就绪计时已起，由 ready-timeout 判据接管）。</summary>
        Attempting = 1,

        /// <summary>超过上界仍无首次尝试：UI 线程从未给过管线机会（与「尝试后无产出」分列）。</summary>
        AttemptExpired = 2,
    }

    /// <summary>「从未计入过」的哨兵：代次与拍标识各自独立，不再用 -1 同时冒充「无快照」与「无上次帧」。</summary>
    private const long PresentMissNoGeneration = long.MinValue;

    /// <summary>交付停滞阈值（拍）：连续这么多拍无一次成功上屏 ⇒ 归还自绘，不等 16.7s 的合成停滞时限。</summary>
    public const int DeliveryMissLimit = 3;

    private readonly IPort _port;

    private int _model;
    private int _missStreak;
    private long _missGeneration = PresentMissNoGeneration;
    private long _missAttempt = PresentMissNoGeneration;
    private long _epochMs;
    private long _lastComposeMs;
    private int _successStreak;
    private int _readyTimeoutReported;

    public SurfacePresentModelRuntime(IPort port) => _port = port;

    /// <summary>当前呈现模型（整型值；写点只在本类）。</summary>
    public int Model => Volatile.Read(ref _model);

    /// <summary>首次合成尝试时刻（0 = 尚未尝试；就绪计时起点）。</summary>
    public long EpochMs => Interlocked.Read(ref _epochMs);

    /// <summary>就绪超时裁决是否已发出（唯一判决点 = <see cref="Observe"/>）。</summary>
    public bool ReadyTimeoutReported => Volatile.Read(ref _readyTimeoutReported) != 0;

    /// <summary>记录「首次合成尝试」时刻（只有第一次生效）。</summary>
    public void MarkAttempt()
    {
        Interlocked.CompareExchange(ref _epochMs, Environment.TickCount64, 0);
    }

    /// <summary>
    /// 记录「帧内容首次可用」并重置就绪钟（每窗口一次；撤销已发布的就绪超时）。
    /// <para>首次 ready 早于首次尝试时 <c>epoch == 0</c>，此处不写入；就绪钟仍由首次尝试建立。</para>
    /// </summary>
    public void MarkFrameReady(long now)
    {
        var epoch = Interlocked.Read(ref _epochMs);
        if (epoch != 0) Interlocked.Exchange(ref _epochMs, now);
        Volatile.Write(ref _readyTimeoutReported, 0);
    }

    /// <summary>就绪窗口已流逝毫秒（0 = 尚未发生首次合成尝试）。</summary>
    public long PresentAttemptElapsedMs()
    {
        var epoch = Interlocked.Read(ref _epochMs);
        return epoch == 0 ? 0 : Environment.TickCount64 - epoch;
    }

    /// <summary>
    /// 推进呈现模型（UI 线程的唯一写点）。
    /// </summary>
    /// <param name="composed">本拍是否成功上屏。</param>
    public void Observe(bool composed)
    {
        var now = Environment.TickCount64;
        var current = (SurfacePresentModel)Volatile.Read(ref _model);
        if (composed)
        {
            Volatile.Write(ref _lastComposeMs, now);
            _successStreak++;
            _missStreak = 0;
            _missGeneration = PresentMissNoGeneration;
            _missAttempt = PresentMissNoGeneration;
        }
        else
        {
            _successStreak = 0;
            // 已接管像素所有权后连续多拍没有一次成功上屏：这是「所有权在、产能没了」的真空前兆。
            // 单帧缺失属正常节奏（引擎瞬态），连续 3 **帧**才按键；与 StallTimeoutMs 的 16.7s 分轴——
            // 后者防「合法 UI 阻塞误退」，本键防「每拍都失败却因 compose 成功时间被刷新而永不退」。
            // **按帧去重**：同一快照代次内多个 PaintFree 控件各失败一次不得叠加（计量单位=帧，不是控件落笔次数）。
            // 无快照时没有代次可用：改用本窗口「上屏尝试序号」当拍标识（同拍多控件共享，下一拍前进）。
            _port.ReadMissKey(out var missGeneration, out var missAttempt);

            if (_missGeneration != missGeneration || _missAttempt != missAttempt)
            {
                _missStreak++;
                _missGeneration = missGeneration;
                _missAttempt = missAttempt;
            }
        }

        // 重入迟滞：回退过 legacy 之后，单帧成功不足以重新交出绘制权（连续成功帧数达标才接管）。
        var reentryPending = composed
            && current == SurfacePresentModel.Legacy
            && _port.HasFallbacks
            && _successStreak < SurfacePresentModelMachine.ReentrySuccessStreak;

        var deliveryMissStalled = !composed
            && current == SurfacePresentModel.Composed
            && _missStreak >= DeliveryMissLimit;

        var evt = deliveryMissStalled
            ? SurfacePresentModelEvent.DeliveryMissed
            : composed
            ? (reentryPending
                ? SurfacePresentModelEvent.ComposeSucceededPendingReentry
                : SurfacePresentModelEvent.ComposeSucceeded)
            : current == SurfacePresentModel.Composed
                ? (now - Interlocked.Read(ref _lastComposeMs) >= SurfacePresentModelMachine.StallTimeoutMs
                    ? SurfacePresentModelEvent.Stalled
                    : SurfacePresentModelEvent.ComposeMissing)
                // 未尝试过 ⇒ 只有「缺一帧」，没有「就绪超时」：判据只在被给过机会后成立。
                : (Interlocked.Read(ref _epochMs) != 0
                   && now - Interlocked.Read(ref _epochMs) >= SurfacePresentModelMachine.ReadyTimeoutMs
                    ? SurfacePresentModelEvent.ReadyExpired
                    : SurfacePresentModelEvent.ComposeMissing);

        var decision = SurfacePresentModelMachine.Decide(current, evt);

        switch (decision.Transition)
        {
            case SurfacePresentModelTransition.EnterComposed:
                Volatile.Write(ref _model, (int)decision.Model);
                _missStreak = 0;
                // 像素所有权换了人：清空判重键，允许同一指纹在 composed 下重新上屏一次（迁移首帧不被去重挡住）。
                _port.InvalidateFingerprint();
                // 像素所有权迁移：已挂控件置为「不擦底 + 不自绘」（绘制回调空转），新挂控件经 ComposedWindow 直接进入命中区。
                _port.EnterComposed();
                _port.ReportModel(current, decision);
                _port.MarkDirty("present-model");
                break;

            case SurfacePresentModelTransition.FallBackLegacy:
                Volatile.Write(ref _model, (int)decision.Model);
                _port.InvalidateFingerprint();
                // 归还自绘：不归还就是「不擦底 + 不自绘 + 无人贴图」的三重真空（纯黑）。
                _port.ExitComposed();
                _port.ReportModel(current, decision);
                _port.ReportFallback(deliveryMissStalled);
                _port.MarkDirty("present-model");
                break;

            case SurfacePresentModelTransition.None
                when decision.Code == SurfacePresentModelMachine.CodeReadyTimeout
                     && Interlocked.Exchange(ref _readyTimeoutReported, 1) == 0:
                // 从未产出过：申请作废（不接管自绘），但把事实留成可检索证据。
                _port.ReportReadyTimeout();
                break;
        }
    }
}
