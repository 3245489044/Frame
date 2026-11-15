#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 帧账本（**帧生命周期的唯一写者**）：开帧 → 三条出口 + 出口裁决 + 阻断类别 + 阶段合成。
/// <para>不变式：<c>Started == Composed + Skipped + Aborted</c>（无在途帧时），
/// <c>Composed == Outlets.Total</c>（出口账）；每条都由本类单一处判定。</para>
/// <para>同一帧同一段最多记一次：由本类按帧 id 幂等判定，不再依赖调用方票据自觉；
/// 只认序号与下标，不认域枚举，故可被任意载体复用而零域依赖。</para>
/// </summary>
public static class FrameLedger
{
    /// <summary>逐帧保留窗口容量：超出窗口的帧只进累计账，逐帧明细按此容量显式截断。</summary>
    /// <remarks>窗口外帧数 = <c>Started - Snapshot().PerFrame.Count</c>，可由快照直接复算，故不另设截断计数。</remarks>
    public const int PerFrameCapacity = 256;

    private const int InitialBuckets = 8;

    private static readonly object Gate = new();
    private static readonly FrameCell[] Cells = CreateCells();
    private static readonly long[] OutletTotals = new long[(int)OutletVerdict.Failed + 1];

    private static long _sequence;
    private static long _started;
    private static long _composed;
    private static long _skipped;
    private static long _aborted;
    private static long[] _blocked = new long[InitialBuckets];
    private static long[] _stages = new long[InitialBuckets];

    /// <summary>已分配的帧序号（只增；用于「是否开了新帧」的快速判定）。</summary>
    public static long Sequence
    {
        get
        {
            lock (Gate) return _sequence;
        }
    }

    /// <summary>开一帧并占一个逐帧单元；被挤出的未出口帧按「未记账退出」入累计账。</summary>
    public static FrameId Begin()
    {
        lock (Gate)
        {
            var value = _sequence + 1;
            var cell = Cells[IndexOf(value)];
            if (cell.Id != 0 && cell.Exit == FrameExitKind.Pending)
            {
                _aborted++;
            }

            cell.Reset(value);
            _sequence = value;
            _started++;
            return new FrameId(value);
        }
    }

    /// <summary>开一帧并返回作用域票据（出口由票据兜底）。</summary>
    public static FrameScope Open() => new(Begin());

    /// <summary>出口一：本帧执行了完整合成（未记裁决 ⇒ 计入未记裁决）。</summary>
    /// <param name="id">帧 id。</param>
    public static void Composed(in FrameId id) => Exit(id.Value, FrameExitKind.Composed, -1);

    /// <summary>出口二：本帧被前置闸判定为输入等价而跳过。</summary>
    /// <param name="id">帧 id。</param>
    public static void Skipped(in FrameId id) => Exit(id.Value, FrameExitKind.Skipped, -1);

    /// <summary>出口二（带原因）：跳过并保留域侧归因下标。</summary>
    /// <param name="id">帧 id。</param>
    /// <param name="reasonIndex">域侧原因下标（-1 = 未归因）。</param>
    public static void Skipped(in FrameId id, int reasonIndex) => Exit(id.Value, FrameExitKind.Skipped, reasonIndex);

    /// <summary>出口三：进入但未到任何出口即退出（异常 / 提前返回）。</summary>
    /// <param name="id">帧 id。</param>
    public static void Aborted(in FrameId id) => Exit(id.Value, FrameExitKind.Aborted, -1);

    /// <summary>兜底出口：未出口则记「未记账退出」，已出口则不动（幂等）。</summary>
    /// <param name="id">帧 id。</param>
    public static void AbortIfOpen(in FrameId id) => Exit(id.Value, FrameExitKind.Aborted, -1);

    /// <summary>出口裁决：同一帧首个裁决生效；只在已合成帧上计数，其它状态忽略并保留首值。</summary>
    /// <remarks>已逐出的帧不再接受裁决：其合成已按未记裁决入账（窗口截断的显式降级）。</remarks>
    /// <param name="id">帧 id。</param>
    /// <param name="verdict">出口裁决。</param>
    public static void Record(in FrameId id, OutletVerdict verdict)
    {
        if ((uint)verdict > (uint)OutletVerdict.Failed)
        {
            throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "裁决值未定义。");
        }

        lock (Gate)
        {
            var cell = Track(id.Value);
            if (cell is null || cell.Exit != FrameExitKind.Composed || cell.HasOutlet) return;

            cell.HasOutlet = true;
            if (verdict == OutletVerdict.Unrecorded) return;

            cell.Outlet = verdict;
            OutletTotals[(int)OutletVerdict.Unrecorded]--;
            OutletTotals[(int)verdict]++;
        }
    }

    /// <summary>记一次阻断（下标 = 域侧枚举值；负下标视为未分类，不入桶也不建桶）。</summary>
    /// <param name="index">域侧类别下标。</param>
    public static void BlockedBy(int index)
    {
        if (index < 0) return;
        lock (Gate)
        {
            Increment(ref _blocked, index);
        }
    }

    /// <summary>记一次阻断并归到该帧：累计桶与逐帧归因同一写点，不设第二套计数。</summary>
    /// <param name="id">帧 id。</param>
    /// <param name="index">域侧类别下标。</param>
    public static void BlockedBy(in FrameId id, int index)
    {
        if (index < 0) return;
        lock (Gate)
        {
            var cell = Track(id.Value);
            Increment(ref _blocked, index);
            if (cell is not null) cell.Attribute(cell.Blocked, index);
        }
    }

    /// <summary>记一次阶段合成（下标 = 域侧阶段枚举值）。</summary>
    /// <param name="index">域侧阶段下标。</param>
    public static void StageComposed(int index)
    {
        if (index < 0) return;
        lock (Gate)
        {
            Increment(ref _stages, index);
        }
    }

    /// <summary>记一次阶段合成并归到该帧（累计桶与逐帧归因同一写点）。</summary>
    /// <param name="id">帧 id。</param>
    /// <param name="index">域侧阶段下标。</param>
    public static void StageComposed(in FrameId id, int index)
    {
        if (index < 0) return;
        lock (Gate)
        {
            var cell = Track(id.Value);
            Increment(ref _stages, index);
            if (cell is not null) cell.Attribute(cell.Stages, index);
        }
    }

    /// <summary>快照（深拷贝；逐帧按序号升序，含仍 Pending 的帧，域侧据此发现未记账退出）。</summary>
    public static FrameLedgerFacts Snapshot()
    {
        lock (Gate)
        {
            var perFrame = new List<FrameExitFact>(PerFrameCapacity);
            foreach (var cell in Cells)
            {
                if (cell.Id == 0) continue;
                perFrame.Add(new FrameExitFact(
                    new FrameId(cell.Id),
                    cell.Exit,
                    cell.Outlet,
                    cell.ReasonIndex,
                    FrameCell.CopySorted(cell.Blocked),
                    FrameCell.CopySorted(cell.Stages)));
            }

            perFrame.Sort(static (left, right) => left.Id.Value.CompareTo(right.Id.Value));

            return new FrameLedgerFacts(
                _started,
                _composed,
                _skipped,
                _aborted,
                (long[])_blocked.Clone(),
                (long[])_stages.Clone())
            {
                PerFrame = perFrame,
                Outlets = new FrameOutlets(
                    OutletTotals[(int)OutletVerdict.Unrecorded],
                    OutletTotals[(int)OutletVerdict.Committed],
                    OutletTotals[(int)OutletVerdict.Duplicate],
                    OutletTotals[(int)OutletVerdict.Rejected],
                    OutletTotals[(int)OutletVerdict.Degraded],
                    OutletTotals[(int)OutletVerdict.Failed]),
            };
        }
    }

    /// <summary>累计恒等式：<c>Started == Composed + Skipped + Aborted</c>；差额即可见化的在途帧数。</summary>
    public static bool IdentityHolds
    {
        get
        {
            lock (Gate) return _started == _composed + _skipped + _aborted;
        }
    }

    /// <summary>逐帧恒等式：保留窗口内不存在「未出口」单元。</summary>
    public static bool IdentityHoldsPerFrame
    {
        get
        {
            lock (Gate)
            {
                foreach (var cell in Cells)
                {
                    if (cell.Id != 0 && cell.Exit == FrameExitKind.Pending) return false;
                }

                return true;
            }
        }
    }

    /// <summary>出口恒等式：<c>Composed == Outlets.Total</c>（未记裁决的合成帧计为未记裁决）。</summary>
    public static bool OutletIdentityHolds
    {
        get
        {
            lock (Gate)
            {
                long total = 0;
                foreach (var bucket in OutletTotals) total += bucket;
                return _composed == total;
            }
        }
    }

    /// <summary>某类阻断的累计次数（下标越界 ⇒ 0）。</summary>
    /// <param name="index">域侧类别下标。</param>
    public static long BlockedCount(int index) => CountAt(ref _blocked, index);

    /// <summary>某阶段合成的累计次数（下标越界 ⇒ 0）。</summary>
    /// <param name="index">域侧阶段下标。</param>
    public static long StageComposedCount(int index) => CountAt(ref _stages, index);

    // 三条出口共用这一个计时点：首次出口生效，重复出口与逐出后的迟到出口都不再计数。
    private static void Exit(long id, FrameExitKind kind, int reasonIndex)
    {
        lock (Gate)
        {
            var cell = Track(id);
            if (cell is null || cell.Exit != FrameExitKind.Pending) return;

            cell.Exit = kind;
            cell.ReasonIndex = kind == FrameExitKind.Skipped ? reasonIndex : -1;
            switch (kind)
            {
                case FrameExitKind.Composed:
                    _composed++;
                    OutletTotals[(int)OutletVerdict.Unrecorded]++;
                    break;
                case FrameExitKind.Skipped:
                    _skipped++;
                    break;
                case FrameExitKind.Aborted:
                    _aborted++;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "出口状态未定义。");
            }
        }
    }

    // 已逐出的帧在逐出时已入累计账，故返回 null；未由开帧分配的序号必须显式失败，不静默记账。
    private static FrameCell? Track(long id)
    {
        if (id <= 0 || id > _sequence)
        {
            throw new ArgumentOutOfRangeException(nameof(id), id, "帧序号未由开帧分配。");
        }

        var cell = Cells[IndexOf(id)];
        return cell.Id == id ? cell : null;
    }

    private static FrameCell[] CreateCells()
    {
        var cells = new FrameCell[PerFrameCapacity];
        for (var i = 0; i < cells.Length; i++) cells[i] = new FrameCell();
        return cells;
    }

    // 序号与单元映射一一对应：窗口容量内的相邻序号必落到不同单元。
    private static int IndexOf(long id) => (int)(id % PerFrameCapacity);

    private static void Increment(ref long[] buckets, int index)
    {
        if (index >= buckets.Length) Array.Resize(ref buckets, index + 1);
        buckets[index]++;
    }

    private static long CountAt(ref long[] buckets, int index)
    {
        if (index < 0) return 0;
        lock (Gate)
        {
            return index < buckets.Length ? buckets[index] : 0;
        }
    }

    // 固定容量环形窗口的单元；Id = 0 表示空闲（帧序号从 1 起）。
    private sealed class FrameCell
    {
        public long Id;
        public FrameExitKind Exit;
        public OutletVerdict Outlet;
        public bool HasOutlet;
        public int ReasonIndex = -1;
        public readonly List<int> Blocked = new();
        public readonly List<int> Stages = new();

        public void Reset(long id)
        {
            Id = id;
            Exit = FrameExitKind.Pending;
            Outlet = OutletVerdict.Unrecorded;
            HasOutlet = false;
            ReasonIndex = -1;
            Blocked.Clear();
            Stages.Clear();
        }

        // 逐帧归因是「本帧命中过哪些下标」的集合，重复命中只留一个，避免同一帧内的无界增长。
        public void Attribute(List<int> target, int index)
        {
            if (target.Contains(index)) return;
            target.Add(index);
        }

        public static int[] CopySorted(List<int> source)
        {
            var copy = source.ToArray();
            Array.Sort(copy);
            return copy;
        }
    }
}

/// <summary>
/// 帧的出口状态（逐帧视角）；<see cref="Pending"/> 必须可见，否则「未记账就退出」无法被发现。
/// </summary>
public enum FrameExitKind
{
    /// <summary>已开帧，尚未到任何出口。</summary>
    Pending = 0,

    /// <summary>完整合成。</summary>
    Composed = 1,

    /// <summary>输入等价跳过。</summary>
    Skipped = 2,

    /// <summary>未记账即退出。</summary>
    Aborted = 3,
}

/// <summary>
/// 逐帧出口事实（仅保留窗口内）；窗口外帧只留在累计账，明细按 <see cref="FrameLedger.PerFrameCapacity"/> 截断。
/// </summary>
/// <param name="Id">帧 id。</param>
/// <param name="Exit">出口状态（可能为 <see cref="FrameExitKind.Pending"/>）。</param>
/// <param name="Outlet">出口裁决（未合成或未记裁决 ⇒ 默认值）。</param>
/// <param name="ReasonIndex">跳过原因下标（-1 = 未归因）。</param>
/// <param name="Blocked">本帧命中过的阻断下标（升序去重）。</param>
/// <param name="Stages">本帧命中过的阶段下标（升序去重）。</param>
public sealed record FrameExitFact(
    FrameId Id,
    FrameExitKind Exit,
    OutletVerdict Outlet,
    int ReasonIndex,
    IReadOnlyList<int> Blocked,
    IReadOnlyList<int> Stages);

/// <summary>
/// 出口裁决累计账：六类互斥，合计恒等于合成次数（未记裁决也是一类，不能被 0 吞掉）。
/// </summary>
/// <param name="Unrecorded">已合成但未记裁决。</param>
/// <param name="Committed">已落定。</param>
/// <param name="Duplicate">输入等价去重。</param>
/// <param name="Rejected">非法被拒。</param>
/// <param name="Degraded">降级落定。</param>
/// <param name="Failed">失败。</param>
public sealed record FrameOutlets(
    long Unrecorded,
    long Committed,
    long Duplicate,
    long Rejected,
    long Degraded,
    long Failed)
{
    /// <summary>六类合计（= 已合成次数）。</summary>
    public long Total => Unrecorded + Committed + Duplicate + Rejected + Degraded + Failed;
}

/// <summary>
/// 帧账本快照：四条数量 + 两张分桶表 + 逐帧出口事实 + 出口裁决累计账。
/// <para><see cref="Blocked"/> / <see cref="Stages"/> 是纯下标桶：域侧按自己枚举的 <c>(int)</c> 取值还原，
/// 账本本身不引入域枚举（否则「以帧为原语」会退化为「以某类载体为原语」）。</para>
/// </summary>
/// <param name="Started">开帧次数。</param>
/// <param name="Composed">完整合成次数。</param>
/// <param name="Skipped">输入等价跳过次数。</param>
/// <param name="Aborted">未记账即退出次数。</param>
/// <param name="Blocked">阻断类别分桶。</param>
/// <param name="Stages">阶段合成分桶。</param>
public sealed record FrameLedgerFacts(
    long Started,
    long Composed,
    long Skipped,
    long Aborted,
    IReadOnlyList<long> Blocked,
    IReadOnlyList<long> Stages)
{
    /// <summary>逐帧出口事实（序号升序，含仍 Pending 的帧）。</summary>
    /// <remarks>窗口外帧数 = <c>Started - PerFrame.Count</c>；这是容量截断的显式降级，不是静默丢弃。</remarks>
    public IReadOnlyList<FrameExitFact> PerFrame { get; init; } = Array.Empty<FrameExitFact>();

    /// <summary>出口裁决累计账（六类合计 = <see cref="Composed"/>）。</summary>
    public FrameOutlets Outlets { get; init; } = new(0, 0, 0, 0, 0, 0);

    /// <summary>恒等式是否成立。</summary>
    public bool IdentityHolds => Started == Composed + Skipped + Aborted;

    /// <summary>按域侧下标取阻断计数（越界 ⇒ 0）。</summary>
    /// <param name="index">域侧类别下标。</param>
    public long BlockedAt(int index) => index >= 0 && index < Blocked.Count ? Blocked[index] : 0;

    /// <summary>按域侧下标取阶段计数（越界 ⇒ 0）。</summary>
    /// <param name="index">域侧阶段下标。</param>
    public long StageAt(int index) => index >= 0 && index < Stages.Count ? Stages[index] : 0;
}
