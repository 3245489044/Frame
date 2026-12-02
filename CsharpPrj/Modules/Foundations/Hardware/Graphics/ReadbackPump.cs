using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 异步 GPU→CPU 回读状态机（载体中立）：五态、槽环、满态背压、有界自旋与超时归因。
/// <para>提交阶段只经 <see cref="IReadbackBackend{TSource}.CopyToSlot"/> 发一次拷贝；读取阶段默认
/// <c>DoNotWait</c>，拿不到就跳过本帧。需要「同一调用内提交并取回」的场景可传入有界 <paramref name="waitMs"/>：
/// 只自旋等这一帧的拷贝完成（上限毫秒），不会无限期阻塞调用线程。</para>
/// <para>完成信号携带提交票据（<see cref="ReadbackTicket"/>）：拷 A 读 A 由状态机内部保证，
/// 调用方不需要再维护「序号 → 身份」的第二张表。</para>
/// <para>满态由本类返回 <see cref="ReadbackStatus.Full"/> 形成背压，不静默丢帧：丢帧会让
/// 「已提交但 host 还没读」的帧消失，表现为提交数远大于读取数。</para>
/// <para>返回的像素为行主序、自上而下；通道序与位深由后端保证，本类只做行拷贝。</para>
/// </summary>
public sealed class AsyncReadbackPump<TSource> : IDisposable
{
    /// <summary>待读帧：槽位 + 提交票据 + 本地高精度时刻（延迟归因用）。</summary>
    private readonly record struct PendingFrame(int Slot, ReadbackTicket Ticket, long SubmittedTicks);

    /// <summary>
    /// Map 成功后对 staging 槽位的租约：取得即拥有，Dispose 归还（<see cref="IReadbackBackend{TSource}.Unmap"/>）。
    /// <para>归还写成作用域对象而不是在每个 return 前手写一次：成功、行视图不可用、拷贝抛异常
    /// 三条路径都经过同一处归还，漏归还不再是「某分支忘了写」而是「不写作用域就不成立」。</para>
    /// </summary>
    private readonly struct MappedSlot : IDisposable
    {
        private readonly IReadbackBackend<TSource> _backend;
        private readonly int _slot;

        public MappedSlot(IReadbackBackend<TSource> backend, int slot)
        {
            _backend = backend;
            _slot = slot;
        }

        public void Dispose() => _backend.Unmap(_slot);
    }

    private readonly IReadbackBackend<TSource> _backend;
    private readonly Queue<PendingFrame> _pending = new();
    private readonly int _width;
    private readonly int _height;
    private readonly int _capacity;
    private readonly bool _reuseReadBuffer;
    private byte[]? _readBuffer;
    private int _nextSlot;
    private bool _isDisposed;

    /// <summary>构造回读状态机。</summary>
    /// <param name="reuseReadBuffer">
    /// <c>true</c> ⇒ 读取结果复用同一个内部缓冲（省掉每次 <c>new byte[rowBytes × height]</c>）。
    /// <para><b>契约</b>：复用开启时，<see cref="TryRead"/> 返回的数组**由本对象持有，仅在下一次 <see cref="TryRead"/> 之前有效**；
    /// 调用方不得保存它、不得跨调用使用（需要长期持有请自行拷贝）。<c>false</c> 时每次返回新数组，语义与旧实现一致。</para>
    /// </param>
    public AsyncReadbackPump(
        IReadbackBackend<TSource> backend, int capacity, int width, int height, bool reuseReadBuffer = false)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (capacity < 2)
            throw new ArgumentOutOfRangeException(nameof(capacity), "异步回读至少需要 2 个槽位（双缓冲）");
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "回读尺寸必须为正");

        _backend = backend;
        _capacity = capacity;
        _width = width;
        _height = height;
        _reuseReadBuffer = reuseReadBuffer;
    }

    /// <summary>正在等待读取的帧数。</summary>
    public int PendingCount => _pending.Count;

    /// <summary>队首待读帧的年龄（毫秒）；无待读帧时为 0。用于判断「迟迟不完成」而不是「没提交」。</summary>
    public double OldestPendingAgeMs
    {
        get
        {
            if (_pending.Count == 0) return 0;
            var head = _pending.Peek();
            return (Stopwatch.GetTimestamp() - head.SubmittedTicks) * 1000.0 / Stopwatch.Frequency;
        }
    }

    /// <summary>staging 槽位数（诊断：待读帧数达到它时提交直接拒绝）。</summary>
    public int Capacity => _capacity;

    /// <summary>本帧是否攒下了一帧延迟（超过容量说明 GPU 跟不上，调用方应降频）。</summary>
    public bool IsBacklogged => _pending.Count >= _capacity;

    /// <summary>诊断：累计提交被拒拍数（满态且排空也没能腾出槽位）。</summary>
    public long FullRejections { get; private set; }

    /// <summary>诊断：当前连续被拒拍数（成功提交即归零）。</summary>
    public int ConsecutiveFullBeats { get; private set; }

    /// <summary>
    /// 诊断：历史最长连续被拒拍数。
    /// <para>它才是「队列自锁」的可观测答案：排空边在本类内部，能腾出槽位就不算卡住；
    /// 只有排空也失败、提交被连续拒绝时才增长。</para>
    /// </summary>
    public int MaxConsecutiveFullBeats { get; private set; }

    /// <summary>诊断：满态时由本类主动丢弃的最旧帧数。<para>改为「满态背压、不排空」后应恒为 0；一旦 &gt;0 即表示又出现了静默丢帧。</para></summary>
    public long DrainedFrames { get; private set; }

    /// <summary>诊断：累计被显存准入拒绝的提交数（staging 预算不足，不是满态）。</summary>
    public long ResourceRejections { get; private set; }

    /// <summary>诊断：当前连续被显存准入拒绝的拍数（成功提交即归零）。</summary>
    public int ConsecutiveResourceRejects { get; private set; }

    /// <summary>诊断：历史最长连续被显存准入拒绝的拍数。</summary>
    public int MaxConsecutiveResourceRejects { get; private set; }

    /// <summary>诊断：最近一次显存准入拒绝的原因码（成功提交时清空）。</summary>
    public string LastRejectReason { get; private set; } = string.Empty;

    /// <summary>诊断：累计 Map 尝试次数。</summary>
    public long MapAttempts { get; private set; }

    /// <summary>诊断：Map 返回「尚未完成」的累计次数。</summary>
    public long NotReadyAttempts { get; private set; }

    /// <summary>诊断：最近一次读取调用的 Map 次数（自旋了几轮）。</summary>
    public int LastReadAttempts { get; private set; }

    /// <summary>诊断：最近一次读取调用实际耗时（毫秒）；与等待预算对比可看出自旋是否超时。</summary>
    public double LastReadSpinMs { get; private set; }

    /// <summary>
    /// 诊断：进入最近一次读取时，被读那一帧「提交 → 本次查看」已经过去的毫秒数。
    /// <para>它把「提交到可用」拆成两段：这段是两次调用之间的空档（调度），
    /// <see cref="LastReadSpinMs"/> 是本次调用内的等待（GPU 在飞行中）。</para>
    /// </summary>
    public double LastPendingAgeAtEntryMs { get; private set; }

    /// <summary>诊断：最近一次「提交 → 读取成功」的实测延迟（毫秒）。</summary>
    public double LastAvailableDelayMs { get; private set; }

    /// <summary>
    /// 提交一次回读（仅拷贝到 staging，不阻塞），完成时原样带回 <paramref name="ticket"/>。
    /// <para>返回 <see cref="ReadbackStatus.Ready"/> 表示已入队；<see cref="ReadbackStatus.Full"/>
    /// 表示满态（背压，不丢帧）；<see cref="ReadbackStatus.ResourceRejected"/> 表示 staging 显存准入拒绝
    /// （本拍不拷贝，原因见 <see cref="LastRejectReason"/>）；<see cref="ReadbackStatus.DeviceLost"/>
    /// 表示拷贝阶段探测到设备级致命，必须向上冒泡。</para>
    /// </summary>
    public ReadbackStatus Submit(TSource source, ReadbackTicket ticket)
    {
        // 满态**背压**，不再静默排空：排空会把「刚完成、host 还没读到」的帧直接丢掉，
        // 于是 host 永远读不到完整帧（124 提交只回来 2 帧即此形态）。满就返回 Full，
        // 由调用方下一拍再提交；待读队列只由成功的 TryRead 缩短。
        if (_pending.Count >= _capacity)
        {
            FullRejections++;
            ConsecutiveFullBeats++;
            if (ConsecutiveFullBeats > MaxConsecutiveFullBeats)
                MaxConsecutiveFullBeats = ConsecutiveFullBeats;
            return ReadbackStatus.Full;
        }

        var slot = _nextSlot;
        _nextSlot = (_nextSlot + 1) % _capacity;

        var copy = _backend.CopyToSlot(slot, source);
        if (!copy.Copied)
        {
            // 显存准入拒绝：本拍没有拷贝，不能入队（否则会产生一个永远读不到的 pending）。
            // 独立计数，不混进 FullRejections：两者修法不同（扩张工作集 vs 降频）。
            ResourceRejections++;
            ConsecutiveResourceRejects++;
            if (ConsecutiveResourceRejects > MaxConsecutiveResourceRejects)
                MaxConsecutiveResourceRejects = ConsecutiveResourceRejects;
            LastRejectReason = copy.Reason;
            return ReadbackStatus.ResourceRejected;
        }

        LastRejectReason = string.Empty;
        ConsecutiveResourceRejects = 0;
        _pending.Enqueue(new PendingFrame(slot, ticket, Stopwatch.GetTimestamp()));
        ConsecutiveFullBeats = 0;
        return ReadbackStatus.Ready;
    }

    /// <summary>
    /// 兼容重载：无票据调用（既有对照测试/无身份场景）。票据只带提交时间戳，读完以 <c>long</c> 返回同一值。
    /// </summary>
    public ReadbackStatus Submit(TSource source, long submittedTimestamp)
        => Submit(source, new ReadbackTicket(string.Empty, 0, 0, string.Empty, string.Empty, 0, submittedTimestamp));

    /// <summary>
    /// 尝试读取最早提交的一帧。Map 使用 DoNotWait：GPU 未完成返回 <see cref="ReadbackStatus.NotReady"/>，
    /// 不阻塞调用线程；设备移除/重置返回 <see cref="ReadbackStatus.DeviceLost"/>；子资源不可用返回
    /// <see cref="ReadbackStatus.Invalid"/>。
    /// <para><paramref name="waitMs"/> &gt; 0 时在截止时间内反复 DoNotWait 自旋；超时仍按 NotReady 返回。
    /// 未声明预算（<paramref name="waitMs"/> ≤ 0）时按尝试数封顶：否则几十次 DoNotWait 只要几十微秒，
    /// 会把「按延迟预算等待」截断成常量空转。</para>
    /// </summary>
    public ReadbackStatus TryRead(out byte[]? rgba, out ReadbackTicket ticket, int waitMs = 0)
    {
        rgba = null;
        ticket = ReadbackTicket.None;

        if (_isDisposed || _pending.Count == 0)
            return ReadbackStatus.NotReady;

        var frame = _pending.Peek();
        // 截止时间必须用高精度时钟：Environment.TickCount64 的粒度约 15.6ms，
        // 拿它算 2ms 截止会随机「首轮就超时」或「空转十几毫秒」。
        var entryTicks = Stopwatch.GetTimestamp();
        // 「提交 → 本次查看」的空档：把总延迟拆成「两次调用之间的等待」与「本次调用内的自旋」两段。
        LastPendingAgeAtEntryMs = (entryTicks - frame.SubmittedTicks) * 1000.0 / Stopwatch.Frequency;
        LastReadAttempts = 0;
        double SinceEntryMs() => (Stopwatch.GetTimestamp() - entryTicks) * 1000.0 / Stopwatch.Frequency;
        var deadline = waitMs > 0
            ? entryTicks + (long)(waitMs * (double)Stopwatch.Frequency / 1000.0)
            : 0;

        while (true)
        {
            MapAttempts++;
            LastReadAttempts++;
            var outcome = _backend.TryMapStart(frame.Slot, out var rows);
            if (outcome.Kind == MapOutcomeKind.NotReady)
            {
                NotReadyAttempts++;
                // 有界：未声明预算（waitMs ≤ 0）时本拍只试一次，由下一拍重试；
                // 声明了预算就按时间界退出，绝不无限自旋、不 Sleep。
                if (deadline == 0 || Stopwatch.GetTimestamp() >= deadline)
                {
                    LastReadSpinMs = SinceEntryMs();
                    return ReadbackStatus.NotReady;
                }
                Thread.Yield(); // 有界让步：让 GPU/其他线程推进。
                continue;
            }

            if (outcome.Kind == MapOutcomeKind.Failed)
            {
                LastReadSpinMs = SinceEntryMs();
                _pending.Dequeue();
                return outcome.DeviceLost ? ReadbackStatus.DeviceLost : ReadbackStatus.Invalid;
            }

            // 取得即拥有：Map 成功后的归还由作用域负责，下列所有出口都走同一处 Unmap。
            var status = ReadbackStatus.Invalid;
            using (new MappedSlot(_backend, frame.Slot))
            {
                var rowBytes = _width * 4;
                // Map 成功 ≠ 子资源可用：空指针读裸指针即原生 AV；行距不足由 RowCopy 的
                // 同一判据拒绝（判据只有一处），此处只把它转成可判定的 Invalid。
                if (rows.DataPointer != IntPtr.Zero && RowsAreUsable(rows.RowPitch, rowBytes))
                {
                    // 复用缓冲时返回值只在下次 TryRead 前有效（契约见构造函数注释）；
                    // 陈旧帧被丢弃的路径也走同一块缓冲，不再为「读出即丢」付整帧分配。
                    var buffer = _reuseReadBuffer
                        ? _readBuffer ??= new byte[rowBytes * _height]
                        : new byte[rowBytes * _height];
                    RowCopy.Copy(rows.DataPointer, rows.RowPitch, buffer, rowBytes, rowBytes, _height);
                    rgba = buffer;
                    status = ReadbackStatus.Ready;
                }
            }

            // 出队与判据在归还之后：槽位先回到「可再次 Map」，帧才离开待读队列。
            _pending.Dequeue();
            LastReadSpinMs = SinceEntryMs();
            if (status != ReadbackStatus.Ready)
                return status; // 丢弃不可用帧，避免队列被永久卡住。

            LastAvailableDelayMs =
                (Stopwatch.GetTimestamp() - frame.SubmittedTicks) * 1000.0 / Stopwatch.Frequency;
            ticket = frame.Ticket;
            return ReadbackStatus.Ready;
        }
    }

    /// <summary>
    /// 兼容重载：只返回提交时间戳（无票据场景）。实现仍走票据路径，不产生第二份状态机。
    /// </summary>
    public ReadbackStatus TryRead(out byte[]? rgba, out long submittedTimestamp, int waitMs = 0)
    {
        var status = TryRead(out rgba, out ReadbackTicket ticket, waitMs);
        submittedTimestamp = ticket.SubmittedTimestamp;
        return status;
    }

    /// <summary>行距是否足够读到完整一行（判据转译：<see cref="RowCopy.Validate"/> 抛即不可用）。</summary>
    private static bool RowsAreUsable(int rowPitch, int rowBytes)
    {
        try
        {
            RowCopy.Validate(rowPitch, rowBytes, rowBytes);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>丢弃所有待读帧（重建前止血：防止旧 pending 挂到新资源上）。返回被丢弃的帧数。</summary>
    public int CancelPending()
    {
        var discarded = _pending.Count;
        _pending.Clear();
        return discarded;
    }

    public void Dispose()
    {
        if (_isDisposed) return;

        _pending.Clear();
        _isDisposed = true;
    }
}
