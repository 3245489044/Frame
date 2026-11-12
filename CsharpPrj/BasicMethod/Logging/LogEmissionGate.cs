using System;
using System.Collections.Generic;
using System.Threading;

namespace Common.Diagnostics;

/// <summary>
/// 日志发射闸（**限频/去重的唯一实现**）：把「同一 key 在窗口内最多打 N 条」从各发射点手写
/// <c>HashSet</c>/<c>volatile long</c>/自有窗口逻辑收敛为一个进程级实现。
/// <para>判据（可复算）：<see cref="ShouldEmit"/> 为纯结构判定（key + 窗口 + 上限），
/// 不读执行者叙述；<see cref="ConsumeSuppressed"/> 给出窗口内被折叠的真实条数，
/// 使「首见一条 + 计数」不丢发生量（对齐 NoSilentOutlet：不静默省略）。</para>
/// <para>有界：key 数达上限整表清空，仅影响计数起点，不丢事件（事件仍逐条入档）。</para>
/// <para>职责边界：本类只决定「要不要调用日志门面」，不控制台打印、不改级别、不落盘；
/// 显示层折叠仍由 <see cref="LogCollapser"/> 单源承担。</para>
/// </summary>
public static class LogEmissionGate
{
    /// <summary>受控桶上限（有界；超限整表清空）。</summary>
    public const int Capacity = 1024;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, WindowState> States = new(StringComparer.Ordinal);
    private static long _suppressedTotal;
    private static long _capacityClears;

    /// <summary>累计被本闸抑制的发射次数（诊断口径：应为 0 增长的部分可被显式观测）。</summary>
    public static long SuppressedTotal => Interlocked.Read(ref _suppressedTotal);

    /// <summary>
    /// 因受控桶达上限而整表清空的次数（判据：正常负载下 = 0）。
    /// 清空只重置窗口起点，不丢事件；但清空次数非 0 说明 key 空间无界（多半是把 bounds/时间戳放进了 key）。
    /// </summary>
    public static long CapacityClears => Interlocked.Read(ref _capacityClears);

    /// <summary>窗口内是否允许发射（固定窗口：首条开启窗口，窗口到期重置）。</summary>
    /// <param name="key">受控键（建议 <c>{msgId}|{scope}|{subject}</c>；禁把时间戳/bounds 等易变值放进 key）。</param>
    /// <param name="windowMs">窗口毫秒（≤0 视作不限频）。</param>
    /// <param name="maxPerWindow">窗口内最多发射条数（默认 1）。</param>
    public static bool ShouldEmit(string key, int windowMs, int maxPerWindow = 1)
    {
        if (string.IsNullOrEmpty(key) || windowMs <= 0 || maxPerWindow <= 0) return true;

        var now = Environment.TickCount64;
        lock (Gate)
        {
            if (States.TryGetValue(key, out var state))
            {
                if (now - state.WindowStart >= windowMs)
                {
                    state.WindowStart = now;
                    state.Emitted = 0;
                }

                if (state.Emitted >= maxPerWindow)
                {
                    state.Suppressed++;
                    Interlocked.Increment(ref _suppressedTotal);
                    return false;
                }

                state.Emitted++;
                return true;
            }

            if (States.Count >= Capacity)
            {
                States.Clear();
                Interlocked.Increment(ref _capacityClears);
            }

            States[key] = new WindowState { WindowStart = now, Emitted = 1 };
            return true;
        }
    }

    /// <summary>取走并清零该 key 的抑制计数（用于「首见一条 + 折叠 N 条」汇总行）。</summary>
    public static long ConsumeSuppressed(string key)
    {
        if (string.IsNullOrEmpty(key)) return 0;
        lock (Gate)
        {
            if (!States.TryGetValue(key, out var state)) return 0;
            var value = state.Suppressed;
            state.Suppressed = 0;
            return value;
        }
    }

    /// <summary>清空全部窗口与计数（测试/批次边界）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            States.Clear();
        }
        Interlocked.Exchange(ref _suppressedTotal, 0);
        Interlocked.Exchange(ref _capacityClears, 0);
    }

    private sealed class WindowState
    {
        public long WindowStart;

        public int Emitted;

        public long Suppressed;
    }
}
