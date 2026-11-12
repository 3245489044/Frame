using System;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 帧泵：一帧相位的唯一推进者。UI 线程只投递输入与窗口消息，不自行拼装帧内顺序。
/// <para>相位顺序固定为 Input → Simulate → Derive → PlanVisibility → Materialize → Encode →
/// Upload → Submit → Present；每个相位按 <see cref="FramePhaseQuota"/> 的额度执行并记账。</para>
/// <para>宿主可把一帧拆成多次推进（例如「更新入口推进到 Materialize、渲染入口推进到 Present」），
/// 但顺序与额度仍只由本接口保证；两次推进之间账本是同一份，不允许第二套循环。</para>
/// </summary>
public interface IFramePump : IDisposable
{
    /// <summary>启动（声明额度表）。重复启动以最后一次为准，且会先结掉未完成的帧。</summary>
    void Start(in FramePumpOptions options);

    /// <summary>登记某相位的执行体；未登记的相位在报告中显式为「未接线」。</summary>
    void SetPhase(FramePhase phase, FramePhaseHandler handler);

    /// <summary>
    /// 开启新的一帧：若上一帧未推进到 Present（渲染入口被跳过），按事实结账为未完成帧，不补跑。
    /// </summary>
    void BeginFrame();

    /// <summary>请求补帧（原因位标志由宿主空闲判定消费；帧泵不解释语义）。</summary>
    void RequestRedraw(RedrawReason reason);

    /// <summary>待消费的补帧原因。</summary>
    RedrawReason PendingRedraw { get; }

    /// <summary>推进到指定相位（含）；返回非 null 表示本帧已结账。</summary>
    FrameReport? PumpThrough(FramePhase through);

    /// <summary>推进整帧（= <c>PumpThrough(Present)</c>）；无工作时不推进并返回 null。</summary>
    FrameReport? TryPump();

    /// <summary>结掉当前帧（用于本拍不渲染的路径）；无未结账帧时返回 null。</summary>
    FrameReport? SealFrame();

    /// <summary>是否有未结账的帧。</summary>
    bool FrameOpen { get; }

    /// <summary>最近一次结账的报告。</summary>
    FrameReport? LastReport { get; }

    /// <summary>每帧结账后触发（含未推进到 Present 的帧）。</summary>
    event Action<FrameReport>? Completed;
}
