using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Observe.Emission;

/// <summary>发射策略：同一事实的重复输出按策略收敛，不再由各调用点各写一份去重逻辑。</summary>
public enum EmissionPolicy
{
    /// <summary>同键只发射一次；之后只累计命中数。</summary>
    Once = 0,

    /// <summary>同键在窗口内只发射一次；窗口到期发射重复行（带折叠计数）。</summary>
    FoldWindow = 1,

    /// <summary>首次或指纹变化才发射；指纹不变不输出。</summary>
    ChangeOnly = 2,
}

/// <summary>一次观测的裁决：是否发射、是否首发、被折叠数、累计命中数。</summary>
/// <param name="Emit">本轮是否应落盘。</param>
/// <param name="First">是否该键的首次命中。</param>
/// <param name="Folded">本轮之前被折叠掉的命中数（仅重复行有意义）。</param>
/// <param name="Count">该键累计观测次数（含本轮）。</param>
public readonly record struct EmissionVerdict(bool Emit, bool First, int Folded, long Count);

/// <summary>键的累计状态（诊断/测试读取面）。</summary>
/// <param name="Count">累计观测次数。</param>
/// <param name="FirstMs">首次命中时刻（TickCount64）。</param>
/// <param name="LastMs">最近一次发射时刻（TickCount64）。</param>
/// <param name="Fingerprint">最近一次内容指纹（ChangeOnly 用）。</param>
public readonly record struct EmissionState(long Count, long FirstMs, long LastMs, string? Fingerprint);

/// <summary>
/// 发射闸（通用件）：把「首发 / 窗口折叠 / 变化才发」收敛为一种键控策略。
/// <para>键空间由调用方按受控原因码 × 载体域构造，天然有界；本类不做 LRU。</para>
/// <para>线程安全：单锁 + 预分配状态表；发射计数单调只增，供削减验收复算。</para>
/// </summary>
public sealed class EmissionGate
{
    private readonly object _gate = new();
    private readonly Dictionary<string, EmissionState> _states = new(StringComparer.Ordinal);
    private long _emitted;
    private long _folded;

    /// <summary>实际发射行数（削减验收用；日志自身不能当证据）。</summary>
    public long EmittedLines => Interlocked.Read(ref _emitted);

    /// <summary>被策略折叠掉的行数。</summary>
    public long FoldedLines => Interlocked.Read(ref _folded);

    /// <summary>
    /// 观测一个键并给出本轮裁决。
    /// </summary>
    /// <param name="key">稳定键（原因码 + 载体域）；空 ⇒ 参数异常（禁无名发射）。</param>
    /// <param name="policy">发射策略。</param>
    /// <param name="windowMs">FoldWindow 的窗口长度（毫秒）。</param>
    /// <param name="fingerprint">ChangeOnly 的内容指纹；其余策略可为空。</param>
    /// <param name="nowMs">时钟（默认 <see cref="Environment.TickCount64"/>；测试可注入）。</param>
    public EmissionVerdict Observe(
        string key,
        EmissionPolicy policy,
        int windowMs = 5000,
        string? fingerprint = null,
        long? nowMs = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("发射键不能为空（禁无名发射）。", nameof(key));

        var now = nowMs ?? Environment.TickCount64;
        bool emit;
        bool first;
        int folded;
        long count;

        lock (_gate)
        {
            if (!_states.TryGetValue(key, out var state))
            {
                count = 1;
                emit = true;
                first = true;
                folded = 0;
                _states[key] = new EmissionState(1, now, now, fingerprint);
            }
            else
            {
                count = state.Count + 1;
                first = false;
                switch (policy)
                {
                    case EmissionPolicy.Once:
                        emit = false;
                        folded = 0;
                        _states[key] = state with
                        {
                            Count = count,
                            LastMs = now,
                            Fingerprint = fingerprint ?? state.Fingerprint,
                        };
                        break;

                    case EmissionPolicy.FoldWindow:
                        var withinWindow = unchecked(now - state.LastMs) < Math.Max(1, windowMs);
                        if (withinWindow)
                        {
                            emit = false;
                            folded = 0;
                            // 折叠不改 LastMs：窗口从「上次实际发射」起算。
                            _states[key] = state with
                            {
                                Count = count,
                                Fingerprint = fingerprint ?? state.Fingerprint,
                            };
                        }
                        else
                        {
                            emit = true;
                            folded = (int)Math.Min(int.MaxValue, count - 1);
                            _states[key] = new EmissionState(count, state.FirstMs, now, fingerprint ?? state.Fingerprint);
                        }
                        break;

                    case EmissionPolicy.ChangeOnly:
                        emit = !string.Equals(state.Fingerprint, fingerprint, StringComparison.Ordinal);
                        folded = 0;
                        _states[key] = state with
                        {
                            Count = count,
                            LastMs = emit ? now : state.LastMs,
                            Fingerprint = fingerprint ?? state.Fingerprint,
                        };
                        break;

                    default:
                        throw new ArgumentOutOfRangeException(nameof(policy), policy, "未知发射策略。");
                }
            }

            if (emit) Interlocked.Increment(ref _emitted);
            else Interlocked.Increment(ref _folded);
        }

        return new EmissionVerdict(emit, first, folded, count);
    }

    /// <summary>当前状态快照（诊断/测试；返回副本，不暴露内部表）。</summary>
    public IReadOnlyDictionary<string, EmissionState> Snapshot()
    {
        lock (_gate) return new Dictionary<string, EmissionState>(_states, StringComparer.Ordinal);
    }

    /// <summary>该键是否已观测过（不改变状态）。</summary>
    public bool Contains(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_gate) return _states.ContainsKey(key);
    }

    /// <summary>清空全部状态与计数（测试/会话重建）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _states.Clear();
            Interlocked.Exchange(ref _emitted, 0);
            Interlocked.Exchange(ref _folded, 0);
        }
    }
}
