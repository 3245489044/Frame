#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 一个 subject 在本拍的结论（<b>唯一裁决词表</b>）。
/// <para>与 <see cref="FrameDeliveryOutcome"/> 的区别：后者是「这次交付判定」，本枚举是「subject 的当前状态」，
/// 多出 <see cref="Warming"/>（首帧未完成，不计失败）与 <see cref="Cleared"/>（缓存命中/退避清除，不是一次交付）。</para>
/// </summary>
public enum FrameSubjectVerdict
{
    /// <summary>尚无事实。</summary>
    Unknown = 0,

    /// <summary>首帧/预热：本拍已提交但未出帧；不计失败、不登记在途。</summary>
    Warming = 1,

    /// <summary>未就绪/积压/错位：本拍未完成，下一拍再来。</summary>
    NotReady = 2,

    /// <summary>已交付。</summary>
    Delivered = 3,

    /// <summary>判据拒绝（真实故障）。</summary>
    Rejected = 4,

    /// <summary>被外部取消（未完成，不是失败）。</summary>
    Cancelled = 5,

    /// <summary>回读帧不属于本请求（错帧）。</summary>
    Mismatched = 6,

    /// <summary>缓存命中/退避清除：只清节奏状态，不计一次交付。</summary>
    Cleared = 7,
}

/// <summary>
/// 一个 subject 的状态行（读侧投影；写侧只有 <see cref="FrameSubjectLedger.Apply"/>）。
/// <para>时间为 <see cref="Environment.TickCount64"/> 毫秒；0 = 该维度尚未发生。</para>
/// </summary>
/// <param name="LastDeliveredAtMs">最近一次成功交付时刻。</param>
/// <param name="WarmStartedAtMs">本轮预热起点（0 = 不在预热）。</param>
/// <param name="WarmBeats">本轮预热累计拍数。</param>
/// <param name="ConsecutiveNotReady">连续未就绪计数（交付/清除即归零）。</param>
/// <param name="CooldownUntilMs">冷却截止时刻（0 = 不在冷却）。</param>
/// <param name="InFlightSinceMs">最近一次登记在途的时刻（0 = 无在途）。</param>
/// <param name="LastVerdict">最近一次结论。</param>
public readonly record struct FrameSubjectState(
    long LastDeliveredAtMs,
    long WarmStartedAtMs,
    int WarmBeats,
    int ConsecutiveNotReady,
    long CooldownUntilMs,
    long InFlightSinceMs,
    FrameSubjectVerdict LastVerdict);

/// <summary>
/// 本拍对某个 subject 的意图：subject 身份 + 交付身份 + 本拍是否提交。
/// <para><paramref name="Subject"/> = 语义身份（域|角色|内容，几何不得进入）；
/// <paramref name="InFlight"/> = 交付身份（域|token），只用于「同 token 仍在画」的在途判定。</para>
/// </summary>
/// <param name="Subject">subject 键（账本行身份）。</param>
/// <param name="InFlight">在途键（交付身份；<c>null</c> = 本拍不登记在途）。</param>
/// <param name="Requested">本拍是否真的向端口提交（false ⇒ 只读取/投影，不推进在途与预热拍数）。</param>
public readonly record struct FramePlan(string Subject, string? InFlight, bool Requested);

/// <summary>本拍对某个 subject 的事实（结论 + 可选时刻 + 可选的 compose 帧号）。</summary>
/// <param name="Verdict">结论。</param>
/// <param name="AtMs">事实时刻（0 ⇒ 由账本取当前单调时钟；对拍时可用同一时刻消除边界抖动）。</param>
/// <param name="FrameId">compose 帧号（0 ⇒ 不按帧去重；连续未就绪按帧只计一次，与旧账同口径）。</param>
public readonly record struct FrameObserved(FrameSubjectVerdict Verdict, long AtMs = 0, long FrameId = 0)
{
    /// <summary>构造一条「取账本当前时钟」的事实。</summary>
    public static FrameObserved Of(FrameSubjectVerdict verdict, long frameId = 0) => new(verdict, 0, frameId);
}

/// <summary>对拍的维度：同一 subject 的哪个判据出现了新旧不一致。</summary>
public enum FrameLedgerFacet
{
    /// <summary>冷却期判定（<c>InCooldown</c>）。</summary>
    Cooldown = 0,

    /// <summary>在途阻塞判定（<c>InFlightBlocks</c>）。</summary>
    InFlight = 1,
}

/// <summary>一条影子对拍差异（只描述差异，不承载处置）。</summary>
/// <param name="Subject">subject 键。</param>
/// <param name="InFlight">在途键（冷却维度为空串）。</param>
/// <param name="Facet">出现差异的判据维度。</param>
/// <param name="Legacy">旧账的答案。</param>
/// <param name="Ledger">新账的答案。</param>
public readonly record struct FrameLedgerDivergence(
    string Subject,
    string InFlight,
    FrameLedgerFacet Facet,
    bool Legacy,
    bool Ledger);

/// <summary>
/// 对拍出口（宿主实现）：只有影子阶段使用；旧账仍是真值，本接口不得回写。
/// <para>定义在账本文件而不是 <c>IFrameBeatObserver</c>，是为了让观测面与契约面解耦：
/// 未实现本接口的宿主不付出任何代价，实现者才拿到差异。</para>
/// </summary>
public interface IFrameLedgerDivergenceSink
{
    /// <summary>一条「同一 subject、同一判据、新旧答案不同」的事实。</summary>
    /// <param name="divergence">差异内容。</param>
    /// <param name="context">本拍宿主上下文（不透明）。</param>
    void Divergence(in FrameLedgerDivergence divergence, object? context);
}

/// <summary>
/// 帧 subject 账本：<b>warm / inFlight / cooldown / streak / lastDelivered 的唯一状态表</b>。
/// <para>本类型回答一个问题：「这个 subject 现在什么状态」。唯一写入口是 <see cref="Apply"/>；
/// 其余方法都是只读投影。键 = subject 的语义身份（域|角色|内容），几何不得进入。</para>
/// <para>类型名不叫 <c>FrameLedger</c>：本程序集已有 <c>Modules.Hardware.Scheduling.FrameLedger</c>
/// （帧相位预算账本），同名会让两处 using 同时生效的文件产生歧义。</para>
/// <para>S2-a 阶段本账只是旧账的影子：同一组事实双写，旧账仍裁决；差异经
/// <see cref="IFrameLedgerDivergenceSink"/> 露出，差异为 0 才允许切换为唯一写者。</para>
/// <para>线程安全：所有写/读过同一把门；调度线程是唯一写者，其他线程只读。</para>
/// </summary>
public sealed class FrameSubjectLedger
{
    private sealed class Row
    {
        public long LastDeliveredAtMs;
        public long WarmStartedAtMs;
        public int WarmBeats;
        public int ConsecutiveNotReady;
        /// <summary>最近一次计入连续数的 compose 帧号（0 = 尚未计入）。</summary>
        public long NotReadyFrame;
        public long CooldownUntilMs;
        public long InFlightSinceMs;
        public FrameSubjectVerdict LastVerdict;
    }

    /// <summary>subject 行数超过此值才做一次空闲行清扫（常态不产生额外扫描）。</summary>
    private const int Capacity = 1024;

    private readonly object _gate = new();
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _inFlight = new(StringComparer.Ordinal);
    private readonly List<string> _scratch = new();
    private readonly int _graceMs;
    private readonly int _cooldownMs;
    private readonly int _softLimit;
    private readonly int _hardLimit;
    private readonly Func<long> _clock;

    /// <param name="options">节奏声明（与交付账本同一份数值来源）。</param>
    /// <param name="clock">单调时钟（毫秒）；<c>null</c> = <see cref="Environment.TickCount64"/>（测试可注入）。</param>
    public FrameSubjectLedger(FrameDeliveryOptions options, Func<long>? clock = null)
    {
        _graceMs = Math.Max(0, options.InFlightGraceMs);
        _cooldownMs = Math.Max(0, options.CooldownMs);
        _softLimit = Math.Max(1, options.SoftLimit);
        _hardLimit = Math.Max(_softLimit, options.HardLimit);
        _clock = clock ?? (static () => Environment.TickCount64);
    }

    /// <summary>受跟踪的 subject 行数（有界：窗口数 × 角色数；超界才清扫空闲行）。</summary>
    public int Count
    {
        get { lock (_gate) return _rows.Count; }
    }

    /// <summary>仍在宽限期内的在途键数。</summary>
    public int ActiveInFlightCount
    {
        get
        {
            var now = _clock();
            lock (_gate)
            {
                var active = 0;
                foreach (var pair in _inFlight)
                {
                    if (now - pair.Value < _graceMs) active++;
                }

                return active;
            }
        }
    }

    /// <summary>
    /// 拍边界：回收过期冷却/在途，并在行数超界时清扫完全空闲的行。
    /// <para>只在这里做回收：与 <see cref="Apply"/> 分离，保证「一拍一次」而不是「一次判定一次」。</para>
    /// </summary>
    public void BeginBeat()
    {
        var now = _clock();
        lock (_gate)
        {
            foreach (var pair in _rows)
            {
                if (pair.Value.CooldownUntilMs != 0 && now >= pair.Value.CooldownUntilMs)
                    pair.Value.CooldownUntilMs = 0;
            }

            _scratch.Clear();
            foreach (var pair in _inFlight)
            {
                if (now - pair.Value >= _graceMs) _scratch.Add(pair.Key);
            }

            for (var i = 0; i < _scratch.Count; i++) _inFlight.Remove(_scratch[i]);
            _scratch.Clear();

            if (_rows.Count <= Capacity) return;
            foreach (var pair in _rows)
            {
                var row = pair.Value;
                if (row.CooldownUntilMs == 0 && row.InFlightSinceMs == 0
                    && row.ConsecutiveNotReady == 0 && row.WarmStartedAtMs == 0)
                {
                    _scratch.Add(pair.Key);
                }
            }

            for (var i = 0; i < _scratch.Count; i++) _rows.Remove(_scratch[i]);
            _scratch.Clear();
        }
    }

    /// <summary>
    /// 唯一写入口：把「本拍意图 + 本拍事实」应用到该 subject 的状态行。
    /// <para>每种结论只在这里解释一次；调用方不得自行改状态。</para>
    /// </summary>
    /// <param name="plan">本拍意图（subject/交付身份/是否提交）。</param>
    /// <param name="observed">本拍事实。</param>
    public void Apply(in FramePlan plan, in FrameObserved observed)
    {
        var now = observed.AtMs != 0 ? observed.AtMs : _clock();
        lock (_gate)
        {
            if (!_rows.TryGetValue(plan.Subject, out var row))
            {
                row = new Row();
                _rows[plan.Subject] = row;
            }

            row.LastVerdict = observed.Verdict;
            switch (observed.Verdict)
            {
                case FrameSubjectVerdict.Delivered:
                    Clear(row, plan.InFlight);
                    row.LastDeliveredAtMs = now;
                    break;

                case FrameSubjectVerdict.Cleared:
                    Clear(row, plan.InFlight);
                    break;

                case FrameSubjectVerdict.Warming:
                    if (row.WarmStartedAtMs == 0) row.WarmStartedAtMs = now;
                    if (plan.Requested) row.WarmBeats++;
                    break;

                case FrameSubjectVerdict.NotReady:
                    // 同一 compose 帧内同 subject 的多张卡各自未就绪只算一拍（与旧账同口径）：
                    // 逐卡累加会把「首拍全部延迟」误判成「连续失败 N 拍」并整组冷却。
                    if (observed.FrameId == 0 || row.NotReadyFrame != observed.FrameId)
                    {
                        row.NotReadyFrame = observed.FrameId;
                        row.ConsecutiveNotReady++;
                    }

                    if (plan.Requested && !string.IsNullOrEmpty(plan.InFlight))
                    {
                        row.InFlightSinceMs = now;
                        _inFlight[plan.InFlight] = now;
                    }

                    if (row.ConsecutiveNotReady >= _hardLimit || row.ConsecutiveNotReady >= _softLimit)
                    {
                        row.CooldownUntilMs = now + _cooldownMs;
                        // 与旧账一致：进入冷却即消化连续数，避免冷却到期后一次失败就重新越限。
                        row.ConsecutiveNotReady = 0;
                        row.NotReadyFrame = observed.FrameId;
                    }
                    break;

                case FrameSubjectVerdict.Mismatched:
                    if (plan.Requested && !string.IsNullOrEmpty(plan.InFlight))
                    {
                        row.InFlightSinceMs = now;
                        _inFlight[plan.InFlight] = now;
                    }

                    break;

                case FrameSubjectVerdict.Cancelled:
                    if (!string.IsNullOrEmpty(plan.InFlight)) _inFlight.Remove(plan.InFlight);
                    row.InFlightSinceMs = 0;
                    break;

                case FrameSubjectVerdict.Rejected:
                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>该 subject 是否处于冷却期（过期即清，与旧账同样不保留）。</summary>
    public bool InCooldown(string subject)
    {
        var now = _clock();
        lock (_gate)
        {
            if (!_rows.TryGetValue(subject, out var row) || row.CooldownUntilMs == 0) return false;
            if (now < row.CooldownUntilMs) return true;
            row.CooldownUntilMs = 0;
            return false;
        }
    }

    /// <summary>该交付身份是否仍在在途宽限期内（过期即清）。</summary>
    public bool InFlightBlocks(string inFlight)
    {
        var now = _clock();
        lock (_gate)
        {
            if (!_inFlight.TryGetValue(inFlight, out var since)) return false;
            if (now - since < _graceMs) return true;
            _inFlight.Remove(inFlight);
            return false;
        }
    }

    /// <summary>读一个 subject 的状态行（读侧投影；不存在 ⇒ false）。</summary>
    public bool TryState(string subject, out FrameSubjectState state)
    {
        lock (_gate)
        {
            if (!_rows.TryGetValue(subject, out var row))
            {
                state = default;
                return false;
            }

            state = new FrameSubjectState(
                row.LastDeliveredAtMs,
                row.WarmStartedAtMs,
                row.WarmBeats,
                row.ConsecutiveNotReady,
                row.CooldownUntilMs,
                row.InFlightSinceMs,
                row.LastVerdict);
            return true;
        }
    }

    /// <summary>清运行态（在途/冷却/行）；诊断与重置用。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _rows.Clear();
            _inFlight.Clear();
        }
    }

    // 交付/清除共用的「清节奏状态」：三处语义一致（在途、冷却、连续计数），不各写一遍。
    private void Clear(Row row, string? inFlight)
    {
        if (!string.IsNullOrEmpty(inFlight)) _inFlight.Remove(inFlight);
        row.InFlightSinceMs = 0;
        row.WarmStartedAtMs = 0;
        row.WarmBeats = 0;
        row.ConsecutiveNotReady = 0;
        row.NotReadyFrame = 0;
        row.CooldownUntilMs = 0;
    }
}
