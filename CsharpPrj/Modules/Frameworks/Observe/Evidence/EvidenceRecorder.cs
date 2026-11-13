using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Observe.Emission;
using Modules.Observe.Metrics;

namespace Modules.Observe.Evidence;

/// <summary>
/// 证据采集器：装配期按 <see cref="EvidenceCatalog"/> 预分配桶，采集期只做 O(1) 整数写入，
/// 判据只在 <see cref="Capture"/>（窗口边界）求值。
/// <para>关闭态唯一实例是 <see cref="Disabled"/>：<c>Probe</c> 返回 <c>default</c>，
/// 写入方法首行单分支短路，不分配、不取时钟、不触碰字符串/锁/虚调用。</para>
/// <para>并发边界：沿用「立即上下文单线程」契约；<c>Capture</c> 不得与写入并发。
/// 分布统计复用 <see cref="MetricHistogram"/>，精确分位复用 <see cref="MetricSampleWindow"/>，
/// 不复制第二套桶/百分位实现。</para>
/// </summary>
public sealed class EvidenceRecorder
{
    /// <summary>每个 (source,subject) 的窗口状态；只在构造/报告期访问。</summary>
    private sealed class SubjectState
    {
        internal string Key = string.Empty;
        internal MetricHistogram? Histogram;
        internal long Current;
        internal long LastValue;
        internal int Suppressed;
        internal int WindowsSinceEmit;
    }

    private static readonly string[] VerdictFingerprints =
    {
        nameof(EvidenceVerdict.True),
        nameof(EvidenceVerdict.False),
        nameof(EvidenceVerdict.Undetermined),
    };

    private static readonly EvidenceRecorder DisabledInstance = new(64, 1, enabled: false);

    /// <summary>关闭态唯一实例。</summary>
    public static EvidenceRecorder Disabled => DisabledInstance;

    private readonly bool _enabled;
    private readonly int _windowFrames;
    private readonly int _emitEveryWindows;
    private readonly int _sourceCount;
    private readonly int[] _subjectCapacity;
    private readonly int[] _slotBase;
    private readonly int _slotCount;
    private readonly EvidenceKind[] _kind;
    private readonly long[] _frames;
    private readonly SubjectState[] _states;
    private readonly long[] _sourceOverflow;
    private readonly MetricSampleWindow _percentileScratch;
    private readonly EmissionGate _gate = new();

    private long _subjectOverflow;
    private long _frameIndex;
    private long _lastSealedFrame;
    private long _framesSealed;
    private int _windowFilled;
    private int _cursor;

    /// <param name="windowFrames">窗口环形长度（帧数）；须 ≥1。</param>
    /// <param name="emitEveryWindows">
    /// 判定不变时的重发间隔（窗口数）；0 表示只在首窗与判定变化时发射。
    /// </param>
    public EvidenceRecorder(int windowFrames = 64, int emitEveryWindows = 1)
        : this(windowFrames, emitEveryWindows, enabled: true)
    {
    }

    private EvidenceRecorder(int windowFrames, int emitEveryWindows, bool enabled)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowFrames);
        ArgumentOutOfRangeException.ThrowIfNegative(emitEveryWindows);

        _enabled = enabled;
        _windowFrames = windowFrames;
        _emitEveryWindows = emitEveryWindows;
        _sourceCount = enabled ? EvidenceCatalog.Count : 0;

        _subjectCapacity = new int[_sourceCount];
        _slotBase = new int[_sourceCount];

        int slotCount = 0;
        for (int source = 0; source < _sourceCount; source++)
        {
            _subjectCapacity[source] = EvidenceCatalog.SubjectCapacityOf(source);
            _slotBase[source] = slotCount;
            slotCount += _subjectCapacity[source];
        }

        _slotCount = slotCount;
        _kind = new EvidenceKind[slotCount];
        _frames = new long[(long)slotCount * windowFrames];
        _states = new SubjectState[slotCount];

        for (int source = 0; source < _sourceCount; source++)
        {
            var declaration = EvidenceCatalog.DeclarationOf(new EvidenceSourceId(source));
            for (int subject = 0; subject < _subjectCapacity[source]; subject++)
            {
                int slot = _slotBase[source] + subject;
                _kind[slot] = declaration.Kind;

                var state = new SubjectState();
                state.Key = $"{declaration.Name}#{subject}";
                if (declaration.Kind == EvidenceKind.Distribution)
                    state.Histogram = new MetricHistogram();

                _states[slot] = state;
            }
        }

        _sourceOverflow = new long[_sourceCount];
        _percentileScratch = new MetricSampleWindow(windowFrames);
    }

    /// <summary>是否处于采集态；<see cref="Disabled"/> 恒为 false。</summary>
    public bool Enabled => _enabled;

    /// <summary>已封口帧数（单调只增）。</summary>
    public long FramesSealed => Interlocked.Read(ref _framesSealed);

    /// <summary>subject 越界累计次数（不静默丢弃：越界即显式计数，并使该源本窗判定为 ⊥）。</summary>
    public long SubjectOverflow => Interlocked.Read(ref _subjectOverflow);

    /// <summary>帧首：记录宿主帧号；窗口推进只由 <see cref="EndFrame"/> 完成。</summary>
    public void BeginFrame(long frameIndex)
    {
        if (!_enabled) return;
        _frameIndex = frameIndex;
    }

    /// <summary>
    /// 帧尾：把当前帧聚合值搬进环形窗口并清零帧内累加器。
    /// <para>不调用 <see cref="Capture"/>、不求值判据、不分配。</para>
    /// </summary>
    public void EndFrame()
    {
        if (!_enabled) return;

        int cursor = _cursor;
        for (int source = 0; source < _sourceCount; source++)
        {
            int baseSlot = _slotBase[source];
            int subjects = _subjectCapacity[source];
            for (int subject = 0; subject < subjects; subject++)
            {
                int slot = baseSlot + subject;
                var state = _states[slot]!;

                long value;
                if (_kind[slot] == EvidenceKind.Gauge)
                {
                    // Gauge 是水位：本帧未写时保持上次值，不回落为 0。
                    value = state.LastValue;
                }
                else
                {
                    value = state.Current;
                    state.Current = 0L;
                }

                _frames[(long)slot * _windowFrames + cursor] = value;
            }
        }

        _lastSealedFrame = _frameIndex;
        _cursor = cursor + 1 == _windowFrames ? 0 : cursor + 1;
        if (_windowFilled < _windowFrames) _windowFilled++;
        Interlocked.Increment(ref _framesSealed);
    }

    /// <summary>
    /// 取一个内联探针。关闭态返回 <c>default</c>；subject 越界返回 <c>default</c> 并计数。
    /// </summary>
    public EvidenceProbe Probe(EvidenceSourceId source, int subject = 0)
    {
        if (!_enabled) return default;

        int index = source.Value;
        if ((uint)index >= (uint)_sourceCount)
            ThrowUnregisteredSource(source);

        if ((uint)subject >= (uint)_subjectCapacity[index])
        {
            Interlocked.Increment(ref _sourceOverflow[index]);
            Interlocked.Increment(ref _subjectOverflow);
            return default;
        }

        return EvidenceProbe.Create(this, _slotBase[index] + subject);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowUnregisteredSource(EvidenceSourceId source) =>
        throw new ArgumentOutOfRangeException(nameof(source), source.Value, "证据源未登记。");

    /// <summary>
    /// 窗口边界求值：为每个 (source,subject) 生成至多一条证据记录，并按判定变化折叠。
    /// <para>只在 flush/批次边界调用；不得与帧内写入并发。</para>
    /// </summary>
    public EvidenceReport Capture()
    {
        if (!_enabled)
        {
            return new EvidenceReport(
                EvidenceSinks.Schema,
                _frameIndex,
                _windowFrames,
                Array.Empty<EvidenceSourceRecord>(),
                Array.Empty<EvidenceRecord>());
        }

        var sources = new EvidenceSourceRecord[_sourceCount];
        for (int source = 0; source < _sourceCount; source++)
        {
            var declaration = EvidenceCatalog.DeclarationOf(new EvidenceSourceId(source));
            sources[source] = new EvidenceSourceRecord(
                declaration.Name,
                declaration.Kind,
                declaration.SubjectCapacity,
                declaration.Criterion,
                declaration.Recompute);
        }

        int frames = _windowFilled;
        int cursor = _cursor;
        long endFrame = _lastSealedFrame;
        long startFrame = endFrame - frames + 1;
        var records = new List<EvidenceRecord>();

        if (frames > 0)
        {
            for (int source = 0; source < _sourceCount; source++)
            {
                var sourceRecord = sources[source];
                var criterion = sourceRecord.Criterion;
                bool overflowed = Volatile.Read(ref _sourceOverflow[source]) > 0;
                int baseSlot = _slotBase[source];

                for (int subject = 0; subject < _subjectCapacity[source]; subject++)
                {
                    int slot = baseSlot + subject;
                    var state = _states[slot]!;

                    var sample = BuildSample(slot, frames, cursor);
                    var verdict = EvidenceJudge.Evaluate(in criterion, in sample, out double value);
                    if (overflowed) verdict = EvidenceVerdict.Undetermined;

                    // 结构化抑制复用 EmissionGate（ChangeOnly = 首报 + 判定变化才发）；
                    // 不用其时钟语义，nowMs 固定 0，窗口推进只由宿主帧边界驱动。
                    var gate = _gate.Observe(
                        state.Key,
                        EmissionPolicy.ChangeOnly,
                        fingerprint: VerdictFingerprints[(int)verdict],
                        nowMs: 0);

                    bool emit = gate.Emit;
                    if (!emit && _emitEveryWindows > 0 && state.WindowsSinceEmit >= _emitEveryWindows)
                        emit = true;

                    if (!emit)
                    {
                        state.Suppressed++;
                        state.WindowsSinceEmit++;
                        continue;
                    }

                    int suppressed = state.Suppressed;
                    state.Suppressed = 0;
                    state.WindowsSinceEmit = 0;

                    records.Add(new EvidenceRecord(
                        sourceRecord.Source,
                        subject,
                        startFrame,
                        endFrame,
                        frames,
                        criterion.Statistic,
                        value,
                        criterion,
                        verdict,
                        new EvidenceProof(
                            sample.Sum,
                            sample.Min,
                            sample.Max,
                            sample.Mean,
                            sample.P50,
                            sample.P95,
                            sample.Slope),
                        suppressed));
                }
            }

            Array.Clear(_sourceOverflow, 0, _sourceOverflow.Length);
        }

        _windowFilled = 0;
        _cursor = 0;

        for (int slot = 0; slot < _slotCount; slot++)
            _states[slot]!.Histogram?.Reset();

        return new EvidenceReport(
            EvidenceSinks.Schema,
            _frameIndex,
            _windowFrames,
            sources,
            records.ToArray());
    }

    private EvidenceSample BuildSample(int slot, int frames, int cursor)
    {
        int window = _windowFrames;
        int oldest = frames >= window ? cursor : 0;
        long baseIndex = (long)slot * window;
        var state = _states[slot]!;

        long sum = 0L;
        long min = long.MaxValue;
        long max = long.MinValue;
        long sumX = 0L;
        long sumY = 0L;
        long sumXY = 0L;
        long sumXX = 0L;

        for (int i = 0; i < frames; i++)
        {
            int at = oldest + i;
            if (at >= window) at -= window;

            long value = _frames[baseIndex + at];
            sum += value;
            if (value < min) min = value;
            if (value > max) max = value;
            sumX += i;
            sumY += value;
            sumXY += (long)i * value;
            sumXX += (long)i * i;
        }

        long denominator = (long)frames * sumXX - sumX * sumX;
        double slope = denominator == 0
            ? 0d
            : (double)((long)frames * sumXY - sumX * sumY) / denominator;

        int newest = oldest + frames - 1;
        if (newest >= window) newest -= window;
        long newestValue = _frames[baseIndex + newest];

        if (_kind[slot] == EvidenceKind.Distribution)
        {
            var histogram = state.Histogram!;
            long samples = histogram.Total;
            double mean = samples > 0 ? (double)sum / samples : 0d;
            return new EvidenceSample(
                frames,
                sum,
                histogram.MinTicks,
                histogram.MaxTicks,
                state.LastValue,
                mean,
                histogram.PercentileTicks(0.5),
                histogram.PercentileTicks(0.95),
                slope);
        }

        double frameMean = (double)sum / frames;
        double p50 = 0d;
        double p95 = 0d;

        // 采集期不累积第二份样本；窗口边界把环形值搬进复用的精确窗口再取分位。
        var exact = _percentileScratch;
        exact.Reset();
        for (int i = 0; i < frames; i++)
        {
            int at = oldest + i;
            if (at >= window) at -= window;
            exact.Record(_frames[baseIndex + at]);
        }

        p50 = exact.Percentile(0.5);
        p95 = exact.Percentile(0.95);

        return new EvidenceSample(
            frames,
            sum,
            min,
            max,
            newestValue,
            frameMean,
            p50,
            p95,
            slope);
    }

    /// <summary>Counter 写入：帧内累加。</summary>
    internal void Add(int slot, long delta) =>
        Interlocked.Add(ref _states[slot].Current, delta);

    /// <summary>Gauge 写入：帧内覆盖，并保留水位供未写帧沿用。</summary>
    internal void Set(int slot, long value)
    {
        var state = _states[slot];
        state.Current = value;
        state.LastValue = value;
    }

    /// <summary>Distribution 写入：落 log2 桶（复用 <see cref="MetricHistogram"/>）并累计帧和。</summary>
    internal void Record(int slot, long value)
    {
        var state = _states[slot];
        state.Histogram?.Record(value);
        state.Current += value;
        state.LastValue = value;
    }
}

/// <summary>
/// 内联探针句柄：关闭时是 <c>default</c>（<see cref="IsActive"/> = false），
/// 三个写入方法首行单分支短路，不分配、不触碰字符串/锁/接口。
/// </summary>
public readonly struct EvidenceProbe
{
    private readonly EvidenceRecorder? _owner;
    private readonly int _slot;
    private readonly bool _active;

    internal EvidenceProbe(EvidenceRecorder owner, int slot)
    {
        _owner = owner;
        _slot = slot;
        _active = true;
    }

    public bool IsActive => _active;

    internal static EvidenceProbe Create(EvidenceRecorder owner, int slot) => new(owner, slot);

    /// <summary>Counter：帧内累加。</summary>
    public void Add(long delta = 1)
    {
        if (!_active) return;
        _owner!.Add(_slot, delta);
    }

    /// <summary>Gauge：帧内覆盖。</summary>
    public void Set(long value)
    {
        if (!_active) return;
        _owner!.Set(_slot, value);
    }

    /// <summary>Distribution：记录一个样本（非负值；负值与 0 落同一桶）。</summary>
    public void Record(long value)
    {
        if (!_active) return;
        _owner!.Record(_slot, value);
    }
}
