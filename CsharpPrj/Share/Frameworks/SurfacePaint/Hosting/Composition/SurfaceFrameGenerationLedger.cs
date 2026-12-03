#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.DeliveryChain;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 合成 → 上屏的**代次关联账**（每窗口一份）：回答「第 N 拍合成去了哪里」，而不只是累计差额。
/// <para>唯一账本 = K2 交付链（主体 = windowId）；本类只保留「最近代次 / 未闭合窗口」投影，
/// 恒等式由 <see cref="DeliveryCounts.IdentityHolds"/> 单点判定（不做第二份对账）。</para>
/// <para>写点两条：合成器出口（<see cref="NoteComposed"/>）、上屏出口（<see cref="NoteDelivered"/> /
/// <see cref="NoteSuperseded"/>）。读点只在周期账，不参与像素决策。</para>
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
        internal DeliveryToken Live;
        internal bool HasLive;
        internal string? LastAbandonCause;
    }

    // 实例持有账本（仅容器是静态 readonly，状态在实例内 ⇒ 满足 CF-W-09）。
    private static readonly DeliveryChain Chain = new();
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

    /// <summary>记一次成功合成（代次进入未闭合集合；更早的在途代次由内核取代）。</summary>
    public static void NoteComposed(string windowId, long generation)
    {
        if (string.IsNullOrEmpty(windowId) || generation <= 0) return;
        lock (Gate)
        {
            var ledger = Of(windowId);
            var token = Chain.Submit(windowId, generation);
            ledger.HasLive = true;
            ledger.Live = token;
            ledger.LastComposed = generation;
            ledger.Open.Enqueue(generation);
            while (ledger.Open.Count > Capacity)
            {
                ledger.Open.Dequeue();
                // 容量截断 = 明确取代：否则内核会保留永不闭合的在途令牌。
                Chain.SupersedeOlder(windowId, generation, "capacity");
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

            if (ledger.HasLive && ledger.Live.Generation == generation)
            {
                // 交付 = 发布 + 落屏（内核状态机要求两步；缺一步即不可落屏）。
                Chain.Publish(ledger.Live);
                Chain.Apply(ledger.Live, "delivered");
                ledger.HasLive = false;
            }

            var keep = new Queue<long>(ledger.Open.Count);
            while (ledger.Open.Count > 0)
            {
                var open = ledger.Open.Dequeue();
                if (open > generation) keep.Enqueue(open);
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
            if (ledger.HasLive && ledger.Live.Generation == generation)
            {
                Chain.Supersede(ledger.Live, "superseded");
                ledger.HasLive = false;
            }
            else
            {
                Chain.SupersedeOlder(windowId, generation + 1, "superseded");
            }

            var keep = new Queue<long>(ledger.Open.Count);
            while (ledger.Open.Count > 0)
            {
                var open = ledger.Open.Dequeue();
                if (open != generation) keep.Enqueue(open);
            }

            while (keep.Count > 0) ledger.Open.Enqueue(keep.Dequeue());
        }
    }

    /// <summary>
    /// 窗口销毁/摘除时把仍未闭合的代次一次性收口为 <c>Abandoned</c>。
    /// <para>为什么必须显式收口：未闭合集合只回答「还可能在等上屏」，窗口没了就永远等不到；
    /// 不收口会让恒等式 <c>Composed = Delivered + Superseded + Abandoned + Open</c> 永久缺口，
    /// 差额又只能靠人猜（复发分析 R2 的「账本说交付、屏幕没有」同型）。</para>
    /// </summary>
    /// <param name="windowId">窗口标识。</param>
    /// <param name="cause">受控原因（如 <c>window-detached</c>）。</param>
    public static void NoteAbandonedOpen(string windowId, string cause)
    {
        if (string.IsNullOrEmpty(windowId)) return;
        lock (Gate)
        {
            if (!Windows.TryGetValue(windowId, out var ledger)) return;
            var abandoned = Chain.AbandonLive(windowId, cause);
            ledger.HasLive = false;
            ledger.Open.Clear();
            if (abandoned > 0) ledger.LastAbandonCause = cause;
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

            var counts = Chain.Snapshot(windowId);
            return new SurfaceFrameGenerationFacts(
                (int)counts.Live, oldest, newest, counts.Submitted, ledger.LastComposed, ledger.LastDelivered,
                counts.AppliedBy("delivered"), counts.Superseded, counts.Abandoned, ledger.LastAbandonCause,
                counts.IdentityHolds);
        }
    }
}

/// <summary>一个窗口的合成 → 上屏代次账（未闭合集合 + 已交付/已取代/已放弃计数）。</summary>
/// <param name="OpenCount">已合成但尚未以新像素上屏的代次数（= Pending）。</param>
/// <param name="OpenOldest">未闭合集合中最早的代次（-1 = 空）。</param>
/// <param name="OpenNewest">未闭合集合中最新的代次（-1 = 空）。</param>
/// <param name="Composed">进入未闭合集合的累计代次数（分母）。</param>
/// <param name="LastComposed">最近一次成功合成的代次（-1 = 尚未合成）。</param>
/// <param name="LastDelivered">最近一次新像素上屏的代次（-1 = 尚未上屏）。</param>
/// <param name="Delivered">新像素上屏的累计代次数。</param>
/// <param name="Superseded">被更新代次/折叠/判重取代的累计代次数。</param>
/// <param name="Abandoned">窗口摘除等终态放弃的累计代次数（非待上屏）。</param>
/// <param name="LastAbandonCause">最近一次放弃的受控原因（空 = 未发生）。</param>
/// <param name="KernelIdentityHolds">内核恒等式判定（唯一实现来源）。</param>
public readonly record struct SurfaceFrameGenerationFacts(
    int OpenCount, long OpenOldest, long OpenNewest, long Composed, long LastComposed, long LastDelivered,
    long Delivered, long Superseded, long Abandoned, string? LastAbandonCause, bool KernelIdentityHolds)
{
    /// <summary>待上屏代次（未闭合集合的唯一投影）。</summary>
    public long Pending => OpenCount;

    /// <summary>
    /// 代次恒等式：每个已合成代次恰落入 已上屏 / 被取代 / 已放弃 / 待上屏 之一。
    /// <para>转发内核判定（K2 单点实现），本记录不重算。</para>
    /// </summary>
    public bool IdentityHolds => KernelIdentityHolds;

    /// <summary>无账（未合成/未上屏）。</summary>
    public static readonly SurfaceFrameGenerationFacts Empty =
        new(0, -1, -1, 0, -1, -1, 0, 0, 0, null, true);
}
