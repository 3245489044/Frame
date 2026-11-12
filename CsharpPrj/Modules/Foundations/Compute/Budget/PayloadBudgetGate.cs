namespace Modules.Compute.Budget;

/// <summary>
/// 字节预算的档位阈值（全部由调用方注入，本层不内置任何数值）。
/// <para>阈值不是手感值：每档都必须能由「预算字节 × 百分比」复算，且三个百分比互相约束
/// <c>RecoverBelow &lt; 100 &lt; TrimAt</c>；<c>TrimKeepPercent</c> 是裁剪后的保留比例。</para>
/// </summary>
public readonly record struct PayloadBudgetPolicy(
    int TrimAtPercentOfBudget,
    int RecoverBelowPercentOfBudget,
    int TrimKeepPercent,
    int WarnIntervalMilliseconds,
    int AccessChecksBetweenObservations);

/// <summary>
/// 一次预算判定的纯结论（只描述"该做什么"，不做任何裁剪或日志）。
/// <para><see cref="Critical"/> ⇒ <see cref="OverBudget"/>；二者同时为 false 即 Normal 档。</para>
/// </summary>
public readonly record struct PayloadBudgetGateDecision(
    bool OverBudget,
    bool Critical,
    bool FreezeEnters,
    bool TrimHaloOnly,
    bool ShouldTrim,
    bool ShouldReport,
    bool Recovered,
    long PeakBytes)
{
    public bool AnyOverBudget => OverBudget || Critical;
}

/// <summary>
/// 字节预算的滞回档位与上报节流（单一实现）：输入「当前总量 + 预算字节 + 时钟」，输出档位与动作。
/// <para>本类型不测量、不裁剪、不写日志：计量口径与淘汰副作用留在调用方，因此它可以被任何
/// 「条目数 × 单条字节」的账复用（值/块/占用摘要之外不必再写第二套滞回）。</para>
/// <para>滞回：进入下档需要越过 <c>TrimAtPercentOfBudget</c>；回到 Normal 必须低于
/// <c>RecoverBelowPercentOfBudget</c>；两阈值之间保持上一档，避免在阈值上抖动。</para>
/// <para>上报节流：Normal 档只在档位变化时报一次；非 Normal 档首次越档后每
/// <c>WarnIntervalMilliseconds</c> 至少一条。<see cref="WarnCount"/> 只计"报出的非 Normal 条数"。</para>
/// </summary>
public sealed class PayloadBudgetGate
{
    private readonly Func<long> _clock;
    private bool _overBudget;
    private bool _critical;
    private long _lastReportMilliseconds = long.MinValue / 2;
    private int _accesses;

    /// <param name="policy">档位阈值（调用方声明，本层不设默认值）。</param>
    /// <param name="clockMilliseconds">单调毫秒时钟；可注入以便按住上报节奏做负向实验。</param>
    public PayloadBudgetGate(PayloadBudgetPolicy policy, Func<long>? clockMilliseconds = null)
    {
        Policy = policy;
        _clock = clockMilliseconds ?? (static () => Environment.TickCount64);
    }

    public PayloadBudgetPolicy Policy { get; }

    /// <summary>历史峰值（只增，含本次判定后的值）。</summary>
    public long PeakBytes { get; private set; }

    /// <summary>当前是否处于「≥ 100% 预算」或更高档。</summary>
    public bool OverBudget => _overBudget;

    /// <summary>当前是否处于「≥ TrimAtPercentOfBudget」档。</summary>
    public bool Critical => _critical;

    /// <summary>累计报出的非 Normal 条数（含首次越档与按间隔重报）。</summary>
    public int WarnCount { get; private set; }

    /// <summary>调用方实际完成裁剪的次数（由调用方在裁剪生效后回填，本层不猜）。</summary>
    public int TrimCount { get; private set; }

    /// <summary>访问计数是否到达自检点：访问本身只 +1，不做除法。</summary>
    public bool ShouldObserveOnAccess()
        => ++_accesses % Policy.AccessChecksBetweenObservations == 0;

    /// <summary>记一次真正生效的裁剪。</summary>
    public void RecordTrim() => TrimCount++;

    /// <summary>
    /// 做一次预算判定。<paramref name="budgetBytes"/> ≤ 0 表示"不启用预算"：恒 Normal，既不冻结也不裁剪。
    /// </summary>
    public PayloadBudgetGateDecision Observe(long totalBytes, long budgetBytes)
    {
        if (totalBytes > PeakBytes) PeakBytes = totalBytes;

        bool overBudget;
        bool critical;
        if (budgetBytes <= 0)
        {
            overBudget = false;
            critical = false;
        }
        else if (totalBytes * 100 >= budgetBytes * Policy.TrimAtPercentOfBudget)
        {
            overBudget = true;
            critical = true;
        }
        else if (totalBytes >= budgetBytes)
        {
            overBudget = true;
            critical = false;
        }
        else if (totalBytes * 100 < budgetBytes * Policy.RecoverBelowPercentOfBudget)
        {
            overBudget = false;
            critical = false;
        }
        else
        {
            // 滞回带：保持上一档，不因单次采样在阈值附近来回翻转。
            overBudget = _overBudget;
            critical = _critical;
        }

        bool levelChanged = overBudget != _overBudget || critical != _critical;
        long now = _clock();
        bool due = !overBudget
            ? levelChanged
            : levelChanged || now - _lastReportMilliseconds >= Policy.WarnIntervalMilliseconds;

        if (due)
        {
            _lastReportMilliseconds = now;
            if (overBudget) WarnCount++;
        }

        _overBudget = overBudget;
        _critical = critical;

        bool freeze = overBudget;
        return new PayloadBudgetGateDecision(
            overBudget, critical, freeze, freeze,
            ShouldTrim: critical && due,
            ShouldReport: due,
            Recovered: due && !overBudget,
            PeakBytes);
    }
}
