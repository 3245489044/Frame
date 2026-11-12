namespace Modules.Hardware.Scheduling;

/// <summary>
/// 「本拍是否需要渲染」的四类输入。**未知用 <c>null</c> 表达**：未知一律不跳过——
/// 宁可多画一帧，也不允许因为拿不到事实而把活动场景冻住。
/// </summary>
/// <param name="Minimized">视口顶层窗体已最小化（整拍无可显示目标）。</param>
/// <param name="Occluded">上一次 Present 返回 DXGI_STATUS_OCCLUDED（整窗被遮挡）。</param>
/// <param name="HasDirtyWork">还有未消费的脏块/未上传的网格版本（<c>false</c> = 无脏）。</param>
/// <param name="SceneStatic">相机与场景内容都与上一拍相同（<c>true</c> = 静止）。</param>
public readonly record struct FrameIdleInputs(
    bool? Minimized = null,
    bool? Occluded = null,
    bool? HasDirtyWork = null,
    bool? SceneStatic = null)
{
    /// <summary>四类输入全部未知：判定只会返回「照常渲染」。</summary>
    public static FrameIdleInputs Unknown => default;
}

/// <summary>本拍跳过渲染的原因。每一类都有独立取值，**不得合并成单一的 skipped**。</summary>
public enum FrameIdleReason
{
    /// <summary>不跳过。</summary>
    None = 0,

    /// <summary>窗口最小化：无可显示目标，整拍跳过。</summary>
    Minimized,

    /// <summary>窗口被遮挡：整拍跳过。</summary>
    Occluded,

    /// <summary>没有脏工作：只跳渲染，update 照常推进。</summary>
    NoDirtyWork,

    /// <summary>场景静止：只跳渲染，update 照常推进。</summary>
    StaticScene,

    /// <summary>补帧：连续跳过后主动放行的一拍，用于刷新遮挡状态 / 恢复出帧。</summary>
    ResumeProbe,

    /// <summary>相机位姿已变：必须出帧（不属于「空闲」，不计入任何跳过账）。</summary>
    CameraMoved,
}

/// <summary>判定结果的动作级别。</summary>
public enum FrameIdleAction
{
    /// <summary>整拍照常执行。</summary>
    Render = 0,

    /// <summary>整拍跳过（update 也不跑）：没有任何可显示目标时的口径。</summary>
    SkipTick = 1,

    /// <summary>只跳渲染（update / 物理 / 流式继续）：内容没变但必须继续推进时的口径。</summary>
    SkipRender = 2,
}

/// <summary>一拍的空闲判定结果（值类型，判定本身零分配）。</summary>
public readonly record struct FrameIdleDecision(FrameIdleAction Action, FrameIdleReason Reason, int Streak)
{
    /// <summary>本拍是否被跳过（整拍或仅渲染）。</summary>
    public bool Skips => Action != FrameIdleAction.Render;

    /// <summary>照常渲染（无跳过原因）。</summary>
    public static readonly FrameIdleDecision RenderNow =
        new(FrameIdleAction.Render, FrameIdleReason.None, 0);
}

/// <summary>按原因分类的命中计数（观测口径：每一类跳过都要能单独读到）。</summary>
/// <param name="StaticApplicable">
/// <see cref="FrameIdleReason.StaticScene"/> 这一路输入本拍是否可用。
/// <c>false</c> 表示「该原因不适用」而不是「该原因坏了」：缺的信号是
/// 「相机 pose 与场景内容都与上一拍完全相同」的帧级判据（宿主尚无权威来源），
/// 所以 <c>StaticSkips=0</c> 是必然结果，不能当成回归信号。
/// </param>
public readonly record struct FrameIdleStats(
    long MinimizedSkips,
    long OccludedSkips,
    long NoDirtySkips,
    long StaticSkips,
    long ResumeProbes,
    bool StaticApplicable,
    long CameraMoves = 0)
{
    /// <summary>全部跳过拍数（不含补帧探测）。</summary>
    public long TotalSkips => MinimizedSkips + OccludedSkips + NoDirtySkips + StaticSkips;
}

/// <summary>
/// 「本拍是否需要渲染」的判定器（帧循环入口共用）。
/// <para>输入四类（最小化 / 被遮挡 / 无脏 / 场景静止），输出「跳过 + 原因 + 动作级别」。
/// 判定本身只读输入与内部计数，零分配。</para>
/// <para><b>恢复语义（跳过不等于永久不画）：</b>只跳渲染的两类（无脏 / 静止）不诱导补帧；
/// 整拍跳过（最小化 / 遮挡）连续超过 <see cref="MaxSkipStreak"/> 才放行一拍
/// <see cref="FrameIdleReason.ResumeProbe"/>——遮挡状态只有真正 Present 才刷新，
/// 不补探测帧会让「遮挡中」永久成立。外部也可经 <see cref="ForceRender"/> 立即要回一帧。</para>
/// </summary>
public sealed class FrameIdlePredicate
{
    /// <summary>连续跳过的上限（拍）。16 拍 ≈ 256 ms（按 16 ms 拍计）：恢复延迟上界，不是帧率策略。</summary>
    public const int DefaultMaxSkipStreak = 16;

    private int _streak;
    private long _minimizedSkips;
    private long _occludedSkips;
    private long _noDirtySkips;
    private long _staticSkips;
    private long _resumeProbes;
    private long _cameraMoves;
    private bool _staticApplicable;

    /// <summary>连续跳过多少拍后强制补一帧（&lt;=0 视为 <see cref="DefaultMaxSkipStreak"/>）。</summary>
    public int MaxSkipStreak { get; init; } = DefaultMaxSkipStreak;

    /// <summary>判定一拍。返回 <see cref="FrameIdleAction.Render"/> 表示照常渲染。</summary>
    public FrameIdleDecision Evaluate(in FrameIdleInputs inputs)
    {
        // 「静止」这一路是否可用：输入带值 = 可用；null = 不适用（缺 pose+内容逐拍相同的判据）。
        _staticApplicable = inputs.SceneStatic.HasValue;

        var reason = Classify(in inputs);
        if (reason == FrameIdleReason.None)
        {
            _streak = 0;
            return FrameIdleDecision.RenderNow;
        }

        // 只跳渲染（无脏 / 场景静止）：窗口可见、没有值得上屏的变化，**不做补帧探测**。
        // 周期性 Present 只会把「相机没动」记成假出帧，让 idle 读数与真实重算脱节。
        if (ActionOf(reason) == FrameIdleAction.SkipRender)
        {
            _streak = 0;
            if (reason == FrameIdleReason.NoDirtyWork) _noDirtySkips++;
            else _staticSkips++;
            return new FrameIdleDecision(FrameIdleAction.SkipRender, reason, 0);
        }

        // 整拍跳过（最小化 / 遮挡）：遮挡状态只有真正 Present 才刷新，所以连跳达上限必须放行一拍探针。
        var limit = MaxSkipStreak > 0 ? MaxSkipStreak : DefaultMaxSkipStreak;
        if (_streak >= limit)
        {
            _resumeProbes++;
            _streak = 0;
            return new FrameIdleDecision(FrameIdleAction.Render, FrameIdleReason.ResumeProbe, limit);
        }

        _streak++;
        if (reason == FrameIdleReason.Minimized) _minimizedSkips++;
        else _occludedSkips++;

        return new FrameIdleDecision(ActionOf(reason), reason, _streak);
    }

    /// <summary>
    /// 外部要求立即补一帧（可见性恢复 / 句柄重建 / 相机位姿变化）：清掉连跳计数并记一次补帧。
    /// <para><see cref="FrameIdleReason.CameraMoved"/> 单独计数：相机变化不是「空闲恢复」，不许混进
    /// <c>probes</c> 这把尺子。</para>
    /// </summary>
    public FrameIdleDecision ForceRender(FrameIdleReason reason = FrameIdleReason.ResumeProbe)
    {
        _streak = 0;
        if (reason == FrameIdleReason.CameraMoved) _cameraMoves++;
        else _resumeProbes++;
        return new FrameIdleDecision(FrameIdleAction.Render, reason, 0);
    }

    /// <summary>按原因分类的命中计数快照。</summary>
    public FrameIdleStats Snapshot()
        => new(_minimizedSkips, _occludedSkips, _noDirtySkips, _staticSkips, _resumeProbes, _staticApplicable, _cameraMoves);

    /// <summary>会话边界归零（新会话不得继承上一会话的判定状态与计数）。</summary>
    public void Reset()
    {
        _streak = 0;
        _minimizedSkips = 0;
        _occludedSkips = 0;
        _noDirtySkips = 0;
        _staticSkips = 0;
        _resumeProbes = 0;
        _cameraMoves = 0;
        _staticApplicable = false;
    }

    /// <summary>原因优先级：能整拍跳过的（最小化 / 遮挡）先判，其次才是只跳渲染的两类。</summary>
    /// <para><c>NoDirtyWork</c> 只在「确实无脏」时成立；相机位姿变化由宿主在判定前转成
    /// <see cref="FrameIdleReason.CameraMoved"/> 的补帧，不会被这一路吞掉。</para>
    private static FrameIdleReason Classify(in FrameIdleInputs inputs)
    {
        if (inputs.Minimized == true) return FrameIdleReason.Minimized;
        if (inputs.Occluded == true) return FrameIdleReason.Occluded;
        if (inputs.HasDirtyWork == false) return FrameIdleReason.NoDirtyWork;
        if (inputs.SceneStatic == true) return FrameIdleReason.StaticScene;
        return FrameIdleReason.None;
    }

    private static FrameIdleAction ActionOf(FrameIdleReason reason) => reason switch
    {
        FrameIdleReason.Minimized or FrameIdleReason.Occluded => FrameIdleAction.SkipTick,
        // 相机变化不是可跳过的空闲：即使落到这里也必须出帧。
        FrameIdleReason.CameraMoved => FrameIdleAction.Render,
        _ => FrameIdleAction.SkipRender,
    };
}
