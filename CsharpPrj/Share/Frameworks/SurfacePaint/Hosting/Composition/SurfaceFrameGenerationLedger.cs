#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 合成 → 上屏的**代次关联账**（每窗口一份）：回答「第 N 拍合成去了哪里」，而不只是累计差额。
/// <para>为什么需要：合成、交付、上屏各自有计数，但只有代次能把三段串起来。未闭合集合 = 已合成、
/// 但尚未以新像素上屏、也未被明确取代的代次；它把「总量对得上」升级为「逐拍可追踪」。</para>
/// <para>写点两条：合成器出口（<see cref="NoteComposed"/>）、上屏出口（<see cref="NoteDelivered"/> / <see cref="NoteSuperseded"/>）。
/// 读点只在周期账，不参与像素决策。</para>
/// </summary>
public static class SurfaceFrameGenerationLedger
{
    /// <summary>未闭合代次的最大保留数（超出按最旧移除并计入 superseded，避免无界增长）。</summary>
    private const int Capacity = 64;

    private sealed class WindowLedger
    {
        internal readonly Queue<long> Open = new();
        internal long LastComposed = -1;
        internal long LastDelivered = -1;
        internal long Delivered;
        internal long Superseded;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, WindowLedger> Windows = new(StringComparer.Ordinal);

    private static WindowLedger Of(string windowId)
    {
        if (!Windows.TryGetValue(windowId, out var ledger))
        {
            ledger = new WindowLedger();
            Windows[windowId] = ledger;
        }

        return ledger;
    }

    /// <summary>记一次成功合成（代次进入未闭合集合）。</summary>
    public static void NoteComposed(string windowId, long generation)
    {
        if (string.IsNullOrEmpty(windowId) || generation <= 0) return;
        lock (Gate)
        {
            var ledger = Of(windowId);
            ledger.LastComposed = generation;
            ledger.Open.Enqueue(generation);
            while (ledger.Open.Count > Capacity)
            {
                ledger.Open.Dequeue();
                ledger.Superseded++;
            }
        }
    }

    /// <summary>记一次「新像素上屏」：该代次闭合；更早仍未闭合的代次视为被更新代次取代。</summary>
    public static void NoteDelivered(string windowId, long generation)
    {
        if (string.IsNullOrEmpty(windowId) || generation <= 0) return;
        lock (Gate)
        {
            var ledger = Of(windowId);
            ledger.LastDelivered = generation;
            ledger.Delivered++;
            // 队列按合成顺序入队：移除该代次及其之前的所有代次（它们不可能再作为新像素上屏）。
            var keep = new Queue<long>(ledger.Open.Count);
            while (ledger.Open.Count > 0)
            {
                var open = ledger.Open.Dequeue();
                if (open < generation) ledger.Superseded++;
                else if (open > generation) keep.Enqueue(open);
            }

            while (keep.Count > 0) ledger.Open.Enqueue(keep.Dequeue());
        }
    }

    /// <summary>记一次明确取代（渲染器折叠 / 交付判重 / 代际门拒绝）：该代次不再等待上屏。</summary>
    public static void NoteSuperseded(string windowId, long generation)
    {
        if (string.IsNullOrEmpty(windowId) || generation <= 0) return;
        lock (Gate)
        {
            var ledger = Of(windowId);
            if (!ledger.Open.Contains(generation)) return;
            var keep = new Queue<long>(ledger.Open.Count);
            while (ledger.Open.Count > 0)
            {
                var open = ledger.Open.Dequeue();
                if (open == generation) ledger.Superseded++;
                else keep.Enqueue(open);
            }

            while (keep.Count > 0) ledger.Open.Enqueue(keep.Dequeue());
        }
    }

    /// <summary>本窗口的代次账快照（周期账直接输出；无记录 ⇒ 全 -1 / 0）。</summary>
    public static SurfaceFrameGenerationFacts FactsOf(string windowId)
    {
        if (string.IsNullOrEmpty(windowId)) return SurfaceFrameGenerationFacts.Empty;
        lock (Gate)
        {
            if (!Windows.TryGetValue(windowId, out var ledger)) return SurfaceFrameGenerationFacts.Empty;
            var oldest = -1L;
            var newest = -1L;
            if (ledger.Open.Count > 0)
            {
                oldest = ledger.Open.Peek();
                foreach (var generation in ledger.Open) newest = generation;
            }

            return new SurfaceFrameGenerationFacts(
                ledger.Open.Count, oldest, newest, ledger.LastComposed, ledger.LastDelivered,
                ledger.Delivered, ledger.Superseded);
        }
    }
}

/// <summary>一个窗口的合成 → 上屏代次账（未闭合集合 + 已交付/已取代计数）。</summary>
/// <param name="OpenCount">已合成但尚未以新像素上屏的代次数。</param>
/// <param name="OpenOldest">未闭合集合中最早的代次（-1 = 空）。</param>
/// <param name="OpenNewest">未闭合集合中最新的代次（-1 = 空）。</param>
/// <param name="LastComposed">最近一次成功合成的代次（-1 = 尚未合成）。</param>
/// <param name="LastDelivered">最近一次新像素上屏的代次（-1 = 尚未上屏）。</param>
/// <param name="Delivered">新像素上屏的累计代次数。</param>
/// <param name="Superseded">被更新代次/折叠/判重取代的累计代次数。</param>
public readonly record struct SurfaceFrameGenerationFacts(
    int OpenCount, long OpenOldest, long OpenNewest, long LastComposed, long LastDelivered,
    long Delivered, long Superseded)
{
    /// <summary>无账（未合成/未上屏）。</summary>
    public static readonly SurfaceFrameGenerationFacts Empty = new(0, -1, -1, -1, -1, 0, 0);
}
