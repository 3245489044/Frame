#nullable enable

using System;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 采集 pass 台账（**采集侧唯一写者**）：开 pass → 三条出口（完成 / 过期 / 作废）+ 退休计数。
/// <para>
/// 与 <see cref="FrameLedger"/> **正交**，刻意不合并：那个账记「合成帧的出口」，
/// 本账记「采集 pass 的推进」，两者输入集合不相交（同一事实的写者仍各为 1）。
/// 合账会让 <c>Started == Composed + Skipped + Aborted</c> 被采集 pass 污染而失真。
/// </para>
/// <para>
/// 恒等式 <c>Started == Completed + Expired + Invalidated</c> 只在**无在途 pass** 时成立；
/// <see cref="CapturePassLedgerFacts.InFlight"/> 把在途数显式暴露，禁用「差值恰好为 0」冒充平衡。
/// </para>
/// </summary>
public static class CapturePassLedger
{
    private static readonly object Gate = new();

    private static long _started;
    private static long _completed;
    private static long _expired;
    private static long _invalidated;
    private static long _retired;

    /// <summary>开一个 pass。</summary>
    public static void Begin()
    {
        lock (Gate) _started++;
    }

    /// <summary>记一个 pass 完成。</summary>
    public static void Complete()
    {
        lock (Gate) _completed++;
    }

    /// <summary>记一个 pass 过期（切片数/时限触顶）。</summary>
    public static void Expire()
    {
        lock (Gate) _expired++;
    }

    /// <summary>记一个 pass 作废（外部原因）。</summary>
    public static void Invalidate()
    {
        lock (Gate) _invalidated++;
    }

    /// <summary>记退休释放的帧数（代际保留到期）。</summary>
    /// <param name="count">本次实际释放数（≥0）。</param>
    public static void Retire(int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        lock (Gate) _retired += count;
    }

    /// <summary>当前账本快照（累计值）。</summary>
    public static CapturePassLedgerFacts Snapshot()
    {
        lock (Gate)
        {
            return new CapturePassLedgerFacts(_started, _completed, _expired, _invalidated, _retired);
        }
    }

    /// <summary>清零（仅测试/卸载复用；运行期不得调用）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _started = 0;
            _completed = 0;
            _expired = 0;
            _invalidated = 0;
            _retired = 0;
        }
    }
}

/// <summary>
/// 采集台账快照。
/// </summary>
/// <param name="Started">开 pass 次数。</param>
/// <param name="Completed">完成次数。</param>
/// <param name="Expired">过期次数。</param>
/// <param name="Invalidated">作废次数。</param>
/// <param name="Retired">退休释放帧数。</param>
public sealed record CapturePassLedgerFacts(
    long Started,
    long Completed,
    long Expired,
    long Invalidated,
    long Retired)
{
    /// <summary>在途 pass 数（未到任何出口）。负值说明有出口被记了两次。</summary>
    public long InFlight => Started - (Completed + Expired + Invalidated);

    /// <summary>无在途 pass 时恒等式成立（有在途 ⇒ false，属正常中间态）。</summary>
    public bool IdentityHolds => InFlight == 0;
}
