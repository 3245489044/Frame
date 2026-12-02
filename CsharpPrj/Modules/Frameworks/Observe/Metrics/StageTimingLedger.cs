using System.Diagnostics;
using System.Text;

namespace Modules.Observe.Metrics;

/// <summary>阶段耗时账的记账域：启动阶段 / 帧内步骤 / 帧内相位。</summary>
public enum TimingScope
{
    /// <summary>启动阶段：序号 = 启动号（<see cref="StageTimingLedger.Launch"/>）。</summary>
    Startup,

    /// <summary>帧内步骤：序号 = 拍号。</summary>
    FrameStep,

    /// <summary>帧内相位：序号 = 拍号（与 <see cref="FrameStep"/> 同号，可直接 join）。</summary>
    FramePhase,
}

/// <summary>
/// 一条计时记录的显式键：<c>(域, 序号, 名字)</c>。
/// <para>启动 = <c>(Startup, 启动号, 阶段名)</c>；帧 = <c>(FrameStep|FramePhase, 拍号, 步骤名|相位名)</c>。
/// 步骤与相位同拍号，因此「同一拍的两套耗时」可按同一键配对，不再靠两套窗口并列推断。</para>
/// </summary>
public readonly record struct TimingKey(TimingScope Scope, long Sequence, string Name);

/// <summary>帧内 step/phase 两组的配对结论（累计，直到 <see cref="StageTimingLedger.ResetFrames"/>）。</summary>
public readonly record struct FrameTimingPairing(long Paired, long StepOnly, long PhaseOnly)
{
    /// <summary>两组是否严格同集：配对成立且没有任何单边拍号。</summary>
    public bool IsPaired => StepOnly == 0 && PhaseOnly == 0;
}

/// <summary>
/// 阶段耗时账（单源）：<b>一个时钟</b>记启动，<b>一个键</b>记帧内步骤与相位。
/// <list type="bullet">
///   <item><b>启动</b>：<see cref="OpenStartup"/> 无条件开一个新启动号（不做「已开则 no-op」——
///   那会让被取消的会话把下一次启动的时间轴接上去）。日志合计、状态行、装配报告三处读的都是
///   同一启动号的同一读数：<see cref="StartupElapsedMs"/> / <see cref="StartupTotalMs"/>。</item>
///   <item><b>帧</b>：步骤与相位各写一组行，键是 <c>(域, 拍号, 名字)</c>；<see cref="Pairing"/>
///   累计「已配对 / 只有步骤 / 只有相位」三类，漂移会永久留在计数里而不是被下一拍冲掉。</item>
/// </list>
/// <para>样本存储复用 <see cref="MetricSampleWindow"/>（精确分位、固定容量、不扩容），
/// 本类只做键、时钟与文本投影，不新建第二套观测设施。</para>
/// <para>并发：启动域的写入来自命令线程/UI 线程，读来自状态行线程，一律走同一把锁；
/// 帧域只在宿主 UI 线程写入与读取。</para>
/// </summary>
public sealed class StageTimingLedger
{
    /// <summary>窗口容量：1 s 内最多约 240 拍，256 足够；溢出只丢弃多余样本。</summary>
    public const int WindowCapacity = 256;

    /// <summary>列上限（步骤 8 / 相位 9，留余量）。</summary>
    public const int ColumnCapacity = 16;

    /// <summary>配对槽上限：相位最多滞后一拍，8 个槽足够发现漂移。</summary>
    private const int PairSlotCount = 8;

    private readonly object _gate = new();

    // ── 启动域：唯一时钟 ──
    private readonly Stopwatch _startupClock = new();
    private long _launch;
    private bool _startupOpen;
    private bool _startupClosed;
    private bool _startupOk;
    private long _startupTotalMicros;
    private long _startupStageRows;

    // ── 帧域：按名字的样本窗口 + 配对槽 ──
    private readonly string[] _stepNames = new string[ColumnCapacity];
    private readonly string[] _phaseNames = new string[ColumnCapacity];
    private readonly MetricSampleWindow[] _stepWindows;
    private readonly MetricSampleWindow[] _phaseWindows;
    private readonly string?[] _phaseStatus = new string?[ColumnCapacity];
    private readonly FrameSlot[] _slots = new FrameSlot[PairSlotCount];

    // ── 通用阶段样本域：只按名字记耗时（A–G 阶段账的唯一载体）──
    private readonly string[] _stageNames = new string[ColumnCapacity];
    private readonly MetricSampleWindow[] _stageWindows;
    private int _stageCount;
    private readonly StringBuilder _builder = new(320);
    private int _stepCount;
    private int _phaseCount;
    private int _slotNext;
    private long _paired;
    private long _stepOnly;
    private long _phaseOnly;

    /// <summary>窗口容量 = <see cref="WindowCapacity"/>。</summary>
    public StageTimingLedger() : this(WindowCapacity)
    {
    }

    /// <summary>
    /// 指定窗口容量（阶段样本域与帧域共用）。
    /// <para>调用方按自己的采样率给出容量：高活动窗口（每拍多阶段）需要的样本数远大于 256；
    /// 固定容量、满后丢弃，丢弃数由 <see cref="MetricSampleWindow.Dropped"/> 可读。</para>
    /// </summary>
    public StageTimingLedger(int windowCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowCapacity);
        _stepWindows = CreateWindows(windowCapacity);
        _phaseWindows = CreateWindows(windowCapacity);
        _stageWindows = CreateWindows(windowCapacity);
    }

    private struct FrameSlot
    {
        public long Sequence;
        public bool Used;
        public bool HasStep;
        public bool HasPhase;
        public bool Counted;
    }

    /// <summary>当前启动号（单调递增，永不复用；每次 <see cref="OpenStartup"/> +1）。</summary>
    public long Launch
    {
        get { lock (_gate) return _launch; }
    }

    /// <summary>是否有未收口的启动（<see cref="OpenStartup"/> 之后、<see cref="CloseStartup"/> 之前）。</summary>
    public bool StartupOpen
    {
        get { lock (_gate) return _startupOpen; }
    }

    /// <summary>当前启动号是否已收口（成功/失败都会收口；丢弃收口不算完成）。</summary>
    public bool StartupCompleted
    {
        get { lock (_gate) return _startupClosed; }
    }

    /// <summary>当前启动号的收口结论（未收口恒 false）。</summary>
    public bool StartupOk
    {
        get { lock (_gate) return _startupOk; }
    }

    /// <summary>本启动号的阶段行数（行键 = <c>(Startup, Launch, 阶段名)</c>；跨会话清零）。</summary>
    public int StartupStageRows
    {
        get { lock (_gate) return (int)_startupStageRows; }
    }

    /// <summary>
    /// 本启动号自 <see cref="OpenStartup"/> 起的毫秒数；已收口返回冻结的合计。
    /// <para>启动中 = 走表；已收口 = 同一个合计值。日志、状态行、报告读的都是本属性。</para>
    /// </summary>
    public long StartupElapsedMs
    {
        get { lock (_gate) return _startupOpen ? NowMicros() / 1000 : _startupTotalMicros / 1000; }
    }

    /// <summary>本启动号的合计毫秒（未收口时等于当前已过时间；收口后冻结）。</summary>
    public long StartupTotalMs
    {
        get { lock (_gate) return (_startupOpen ? NowMicros() : _startupTotalMicros) / 1000; }
    }

    /// <summary>
    /// 开启一次启动：<b>无条件</b>分配新启动号并重启时钟。
    /// <para>刻意不提供「已开则 no-op」：取消/失败未收口的会话会因此把下一次启动的时间轴接上去
    /// （旧实现的跨会话连续就是这样来的）。需要「同一次启动内反复进入保持首点」的语义由调用方
    /// 自行判断后再决定是否调用本方法，本账本不做隐式合并。</para>
    /// </summary>
    public long OpenStartup()
    {
        lock (_gate)
        {
            _launch++;
            _startupOpen = true;
            _startupClosed = false;
            _startupOk = false;
            _startupTotalMicros = 0;
            _startupStageRows = 0;
            _startupClock.Restart();
            return _launch;
        }
    }

    /// <summary>收口一次启动并冻结合计；返回该合计毫秒数（日志与报告都用它）。</summary>
    public long CloseStartup(bool ok)
    {
        lock (_gate)
        {
            if (_startupOpen)
            {
                _startupTotalMicros = NowMicros();
                _startupClock.Stop();
                _startupOpen = false;
            }

            _startupClosed = true;
            _startupOk = ok;
            return _startupTotalMicros / 1000;
        }
    }

    /// <summary>
    /// 丢弃当前启动号（停机收口用）：停止时钟、不作成功/失败结论，也不清进程级锚点。
    /// <para>下一次 <see cref="OpenStartup"/> 仍会分配新的启动号，因此「丢弃」不会让时间轴跨会话连续。</para>
    /// </summary>
    public void DiscardStartup()
    {
        lock (_gate)
        {
            if (_startupOpen)
            {
                _startupTotalMicros = NowMicros();
                _startupClock.Stop();
                _startupOpen = false;
            }

            _startupClosed = false;
            _startupOk = false;
        }
    }

    /// <summary>记一行启动阶段（键 = <c>(Startup, Launch, name)</c>）；只在启动未收口时记账。</summary>
    public TimingKey MarkStartupStage(string name)
    {
        lock (_gate)
        {
            if (_startupOpen && _startupStageRows < int.MaxValue) _startupStageRows++;
            return new TimingKey(TimingScope.Startup, _launch, name);
        }
    }

    /// <summary>启动号的单行文本（合计的唯一投影：日志/状态行/报告共用同一格式）。</summary>
    public string DescribeStartup()
        => $"launch={Launch} totalMs={StartupTotalMs} stages={StartupStageRows}"
           + $" ok={(StartupOk ? "true" : "false")} open={(StartupOpen ? "true" : "false")}";

    /// <summary>
    /// 登记帧内列名（装配期一次；运行期不扩容、不分配）。
    /// <para>步骤名与相位名各自有序：输出行按登记序渲染，与既有日志格式逐字一致。</para>
    /// </summary>
    public void RegisterFrameColumns(IReadOnlyList<string> stepNames, IReadOnlyList<string> phaseNames)
    {
        ArgumentNullException.ThrowIfNull(stepNames);
        ArgumentNullException.ThrowIfNull(phaseNames);
        if (stepNames.Count > ColumnCapacity || phaseNames.Count > ColumnCapacity)
            throw new ArgumentException($"帧计时列上限 {ColumnCapacity}（steps={stepNames.Count}, phases={phaseNames.Count}）");

        _stepCount = 0;
        foreach (var name in stepNames)
        {
            if (_stepCount >= ColumnCapacity) break;
            _stepNames[_stepCount] = name;
            _stepWindows[_stepCount].Reset();
            _stepCount++;
        }

        _phaseCount = 0;
        foreach (var name in phaseNames)
        {
            if (_phaseCount >= ColumnCapacity) break;
            _phaseNames[_phaseCount] = name;
            _phaseWindows[_phaseCount].Reset();
            _phaseStatus[_phaseCount] = null;
            _phaseCount++;
        }
    }

    /// <summary>记一拍的一个步骤耗时（键 = <c>(FrameStep, 拍号, 步骤名)</c>）。名字未登记即抛，不静默丢样本。</summary>
    public void RecordStep(long sequence, string name, double elapsedMs)
    {
        int index = IndexOf(_stepNames, _stepCount, name);
        if (index < 0)
            throw new InvalidOperationException($"帧步骤 '{name}' 未在账本登记（RegisterFrameColumns）。");

        _stepWindows[index].Record(ToMicros(elapsedMs));
        Mark(sequence, isStep: true);
    }

    /// <summary>
    /// 记一拍的一个相位（键 = <c>(FramePhase, 拍号, 相位名)</c>）。
    /// <para><paramref name="status"/> 为 null 表示该相位真的跑过（入耗时样本）；非 null 表示
    /// fused/skipped/notrun 等「没测到」的状态名，只记状态不记 0，避免把中位拉成 0。</para>
    /// </summary>
    public void RecordPhase(long sequence, string name, double elapsedMs, string? status)
    {
        int index = IndexOf(_phaseNames, _phaseCount, name);
        if (index < 0)
            throw new InvalidOperationException($"帧相位 '{name}' 未在账本登记（RegisterFrameColumns）。");

        _phaseStatus[index] = status;
        if (status is null) _phaseWindows[index].Record(ToMicros(elapsedMs));
        Mark(sequence, isStep: false);
    }

    /// <summary>帧内 step/phase 的配对累计（已配对 / 只有步骤 / 只有相位）。</summary>
    public FrameTimingPairing Pairing
    {
        get { return new FrameTimingPairing(_paired, _stepOnly, _phaseOnly); }
    }

    /// <summary>步骤窗口一行（<c>steps=…</c>）并清空窗口；无样本返回 <c>steps=-</c>。</summary>
    public string FormatStepsAndReset()
    {
        _builder.Clear();
        _builder.Append("steps=");

        double totalMs = 0d;
        int sampled = 0;
        Span<double> p50 = stackalloc double[ColumnCapacity];
        for (int i = 0; i < _stepCount; i++)
        {
            if (_stepWindows[i].Count == 0)
            {
                p50[i] = -1d;
                continue;
            }

            p50[i] = _stepWindows[i].Median / 1000d;
            totalMs += p50[i];
            sampled++;
        }

        if (sampled == 0)
        {
            _builder.Append('-');
        }
        else
        {
            bool first = true;
            for (int i = 0; i < _stepCount; i++)
            {
                if (p50[i] < 0d) continue;
                if (!first) _builder.Append('|');
                first = false;

                int share = totalMs > 0d ? (int)Math.Round(p50[i] * 100d / totalMs) : 0;
                _builder.Append(_stepNames[i]).Append(':');
                AppendDuration(_builder, p50[i]);
                _builder.Append('(').Append(share).Append("%)");
            }
        }

        ResetSteps();
        return _builder.ToString();
    }

    /// <summary>相位窗口一行（<c>phaseP50=…</c>）并清空窗口；没测到的相位输出其最近状态名。</summary>
    public string FormatPhasesAndReset()
    {
        _builder.Clear();
        _builder.Append("phaseP50=");

        for (int i = 0; i < _phaseCount; i++)
        {
            if (i > 0) _builder.Append('|');
            _builder.Append(_phaseNames[i]).Append(':');
            if (_phaseWindows[i].Count > 0)
                AppendDuration(_builder, _phaseWindows[i].Median / 1000d);
            else
                _builder.Append(_phaseStatus[i] ?? "notrun");
        }

        ResetPhases();
        return _builder.ToString();
    }

    /// <summary>一列阶段样本的聚合读数（毫秒；无样本时 Count=0、分位为 0，读取方据此判 null）。</summary>
    public readonly record struct StageSample(int Count, double P50Ms, double P95Ms, long Dropped);

    /// <summary>
    /// 登记阶段列（装配期一次；运行期不扩容）。阶段样本域与帧步骤/相位域互不覆盖，
    /// 只是复用同一个「固定容量 + 精确分位」的样本设施，不另建第二套统计器。
    /// </summary>
    public void RegisterStageColumns(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count > ColumnCapacity)
            throw new ArgumentException($"阶段列上限 {ColumnCapacity}（stages={names.Count}）");

        lock (_gate)
        {
            _stageCount = 0;
            foreach (var name in names)
            {
                if (_stageCount >= ColumnCapacity) break;
                _stageNames[_stageCount] = name;
                _stageWindows[_stageCount].Reset();
                _stageCount++;
            }
        }
    }

    /// <summary>记一次阶段耗时（键 = 列名）。名字未登记即抛，不静默丢样本。</summary>
    public void RecordStage(string name, double elapsedMs)
    {
        lock (_gate)
        {
            int index = IndexOf(_stageNames, _stageCount, name);
            if (index < 0)
                throw new InvalidOperationException($"阶段列 '{name}' 未在账本登记（RegisterStageColumns）。");

            _stageWindows[index].Record(ToMicros(elapsedMs));
        }
    }

    /// <summary>读取一列阶段样本的 p50/p95（毫秒）与丢弃数；count=0 表示本窗口该列无样本。</summary>
    public bool TryReadStage(string name, out StageSample sample)
    {
        lock (_gate)
        {
            int index = IndexOf(_stageNames, _stageCount, name);
            if (index < 0)
                throw new InvalidOperationException($"阶段列 '{name}' 未在账本登记（RegisterStageColumns）。");

            var window = _stageWindows[index];
            sample = window.Count == 0
                ? new StageSample(0, 0d, 0d, window.Dropped)
                : new StageSample(
                    window.Count,
                    window.Percentile(0.50) / 1000d,
                    window.Percentile(0.95) / 1000d,
                    window.Dropped);
            return window.Count > 0;
        }
    }

    /// <summary>清空阶段样本域（窗口边界）。</summary>
    public void ResetStages()
    {
        lock (_gate)
        {
            for (int i = 0; i < _stageCount; i++) _stageWindows[i].Reset();
        }
    }

    /// <summary>清空帧域全部状态（窗口 + 配对计数）：会话边界调用。</summary>
    public void ResetFrames()
    {
        ResetSteps();
        ResetPhases();
        Array.Clear(_slots);
        _slotNext = 0;
        _paired = 0;
        _stepOnly = 0;
        _phaseOnly = 0;
    }

    /// <summary>
    /// 固定单位口径：<b>&lt;1 ms 用 us，≥1 ms 用 ms</b>，始终带单位后缀。
    /// <para>统一 ms 会把亚毫秒步骤显示成 0.00（看起来像没测到）；统一 us 又让百毫秒级步骤失去可读性。</para>
    /// </summary>
    public static void AppendDuration(StringBuilder builder, double milliseconds)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (milliseconds >= 1d) builder.Append(milliseconds.ToString("F2")).Append("ms");
        else builder.Append((milliseconds * 1000d).ToString("F1")).Append("us");
    }

    private void Mark(long sequence, bool isStep)
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            if (!_slots[i].Used || _slots[i].Sequence != sequence) continue;
            Apply(ref _slots[i], isStep);
            return;
        }

        ref var slot = ref _slots[_slotNext];
        _slotNext = (_slotNext + 1) % _slots.Length;
        // 覆盖即「这个拍号再也不会补齐另一侧」：单边计数保留，漂移可见而不是被下一拍冲掉。
        slot.Sequence = sequence;
        slot.Used = true;
        slot.HasStep = false;
        slot.HasPhase = false;
        slot.Counted = false;
        Apply(ref slot, isStep);
    }

    private void Apply(ref FrameSlot slot, bool isStep)
    {
        if (isStep)
        {
            if (slot.HasStep) return;
            slot.HasStep = true;
        }
        else
        {
            if (slot.HasPhase) return;
            slot.HasPhase = true;
        }

        if (slot.Counted) return;
        if (slot.HasStep && slot.HasPhase)
        {
            slot.Counted = true;
            _paired++;
            // 先前记入单边的，配对后从单边扣除（单边只记「尚未配对」）。
            if (isStep) _phaseOnly = Math.Max(0, _phaseOnly - 1);
            else _stepOnly = Math.Max(0, _stepOnly - 1);
            return;
        }

        if (slot.HasStep) _stepOnly++;
        else _phaseOnly++;
    }

    private void ResetSteps()
    {
        for (int i = 0; i < _stepCount; i++) _stepWindows[i].Reset();
    }

    private void ResetPhases()
    {
        for (int i = 0; i < _phaseCount; i++)
        {
            _phaseWindows[i].Reset();
            _phaseStatus[i] = null;
        }
    }

    private long NowMicros() => _startupClock.ElapsedTicks * 1_000_000L / Stopwatch.Frequency;

    private static long ToMicros(double milliseconds) => (long)Math.Round(milliseconds * 1000d);

    private static int IndexOf(string[] names, int count, string name)
    {
        for (int i = 0; i < count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    private static MetricSampleWindow[] CreateWindows(int capacity)
    {
        var windows = new MetricSampleWindow[ColumnCapacity];
        for (int i = 0; i < windows.Length; i++)
            windows[i] = new MetricSampleWindow(capacity);
        return windows;
    }
}
