#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using ContractFramework.Runtime;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 整窗上屏阶段（**窗口像素唯一上屏点**）：一次合成 + 一次贴图，与控件数无关。
/// <para>仅在构造期选择整窗合成（<see cref="SurfaceCompositionOptions.ComposedPresent"/>）的宿主上挂载；
/// 默认路径仍由各控件 <see cref="SkinDecorator"/> 自绘贴图，两路径不共存于同一窗口。</para>
/// <para>层级：窗体自身 Paint 先于子控件，故合成层在底；原生控件（属性通道）仍自绘于其上，与现状一致。</para>
/// </summary>
internal static class SurfacePresentHost
{
    private static readonly Dictionary<Form, Hook> Hooks = new();

    private static long _presents;
    private static long _emptyPresents;
    private static long _capturedSkips;
    private static long _orderedDraws;
    private static long _unorderedDraws;

    /// <summary>上屏次数（判据 S1：每窗口每帧恰 +1，与控件数无关）。</summary>
    internal static long PresentCount => Interlocked.Read(ref _presents);

    /// <summary>
    /// 按声明顺序落笔的卡数（判据 A 分子）：累计 = 每次上屏传入合成的卡片条目数，
    /// 且**每一条**都来自 <see cref="SurfaceFrameSnapshot.OrderedKeys"/>。
    /// </summary>
    internal static long OrderedDrawCount => Interlocked.Read(ref _orderedDraws);

    /// <summary>
    /// 不在声明顺序里的卡片条目数（判据 A 分母；**稳态必须为 0**）。
    /// <para>它只可能在「载体有卡、快照声明表没有该键」时增长：那是顺序出现第二根
    /// （弱表枚举序/控件 z 序）的**唯一可观测痕迹**，因此计数而不是静默追加。</para>
    /// </summary>
    internal static long UnorderedDrawCount => Interlocked.Read(ref _unorderedDraws);

    /// <summary>无快照时跳过的上屏次数（诊断；稳态应只在首帧前出现）。</summary>
    internal static long EmptyPresents => Interlocked.Read(ref _emptyPresents);

    /// <summary>背板采集期跳过次数（防止 WM_PRINT 重入）。</summary>
    internal static long CaptureSkips => Interlocked.Read(ref _capturedSkips);

    /// <summary>挂载整窗上屏（同一窗体幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Attach(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (Hooks.ContainsKey(form)) return;

        var hook = new Hook();
        hook.Handler = (_, e) => Present(form, e);
        form.Paint += hook.Handler;
        form.Disposed += (_, _) => Detach(form);
        Hooks.Add(form, hook);
    }

    /// <summary>摘除整窗上屏（幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Detach(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook)) return;
        if (hook.Handler is not null && !form.IsDisposed) form.Paint -= hook.Handler;
        hook.Handler = null;
        Hooks.Remove(form);
    }

    /// <summary>窗体当前是否挂着整窗上屏。</summary>
    internal static bool IsAttached(Form? form) => form is not null && Hooks.ContainsKey(form);

    private static void Present(Form form, PaintEventArgs e)
    {
        // 窗口级背板采集会以 WM_PRINT 重入；此时留空（父级背景即「背后」），防递归。
        if (SurfaceWindowBackdropSource.IsCapturing)
        {
            Interlocked.Increment(ref _capturedSkips);
            return;
        }

        // 四态查找（D1）：NoHost 是「接线缺失」，与「首帧未产出」的处置不同，不得压平成一个空快照。
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost)
        {
            ReportNoHostOnce(form);
            Interlocked.Increment(ref _emptyPresents);
            return;
        }

        var snapshot = lookup.Snapshot;
        if (snapshot is null || !snapshot.HasContent)
        {
            Interlocked.Increment(ref _emptyPresents);
            return;
        }

        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return;

        // 顺序**只在这里**执行一次：载体只提供「键 → 几何」查表（SkinDecorator.ComposedCardsByKey），
        // 排序真源是快照的 OrderedKeys（Depth → 面积↓ → Key，由 Composer 唯一产出）。
        // 旧实现把弱表枚举序直接交给合成器 ⇒ 同一窗口的「谁压谁」随挂载/哈希序漂移（03 §2.3）。
        var order = SurfacePresentOrder.Of(snapshot, SkinDecorator.ComposedCardsByKey(form));

        var target = SurfaceWindowComposition.Rent(client);
        SurfaceWindowComposition.Compose(snapshot, order.Cards, target);

        // 上屏：整窗一次贴图（唯一落笔点）。
        e.Graphics.DrawImageUnscaled(target, 0, 0);
        Interlocked.Add(ref _orderedDraws, order.Ordered);
        Interlocked.Add(ref _unorderedDraws, order.Unordered);
        Interlocked.Increment(ref _presents);

        // 单帧单代：本拍所有像素只来自这一份快照（同一窗口不会半新半旧）。
        SurfaceRefreshHost.RecordPaintedGeneration(form, snapshot.Generation);
        SurfaceRefreshHost.ReleaseConsumed(form, snapshot);
    }

    /// <summary>
    /// 整窗上屏已挂载却查不到宿主 ⇒ 本窗口永远不会产出帧：同一窗口只发一次判据事实（不逐帧刷）。
    /// <para>这正是 D1 要保留的区分：旧 <c>?? Empty</c> 把它记成「首帧前的空上屏」，接线缺失因此永久不可见。</para>
    /// </summary>
    private static void ReportNoHostOnce(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook) || hook.NoHostReported) return;
        hook.NoHostReported = true;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface",
            "present-host",
            "surface-present-no-host",
            "整窗上屏已挂载，但该窗口没有 SurfaceRefreshHost（未 EnsureFor 或已释放）：本窗口不会产出任何帧"));
    }

    private sealed class Hook
    {
        internal PaintEventHandler? Handler { get; set; }

        /// <summary>NoHost 事实是否已上报（每窗口一次）。</summary>
        internal bool NoHostReported { get; set; }
    }
}

/// <summary>
/// 整窗合成前的**唯一排序执行点**：把「键 → 几何」按快照声明顺序排成落笔序列。
/// <para>为什么必须有这一层：<see cref="SurfaceWindowComposition.Compose"/> 只按传入列表的先后落笔，
/// 而载体侧的卡片表来自弱表/控件树（枚举序未定义）。声明顺序的唯一真源是
/// <see cref="SurfaceFrameSnapshot.OrderedKeys"/>，因此排序只能发生在这里一次，
/// 下游（合成器）继续不自算排序，载体侧也不再提供任何顺序（只给几何）。</para>
/// <para>判据（可失败）：<see cref="Unordered"/> 必须为 0。它只在「载体有卡、声明表里没有该键」时增长，
/// 也就是顺序出现第二根的唯一痕迹；把它计数而不是静默追加，是为了让「又绕回枚举序」可被读数抓到。</para>
/// </summary>
internal static class SurfacePresentOrder
{
    /// <summary>按声明顺序排好的落笔序列 + 两条判据计数。</summary>
    /// <param name="Cards">落笔序列（声明序的子序列；声明表里没有的卡不进入）。</param>
    /// <param name="Ordered">来自声明表的条目数。</param>
    /// <param name="Unordered">不在声明表里的条目数（必须为 0）。</param>
    internal readonly record struct Result(List<SurfaceComposedCard> Cards, int Ordered, int Unordered);

    /// <summary>按 <see cref="SurfaceFrameSnapshot.OrderedKeys"/> 排序（每键只落一次）。</summary>
    /// <param name="snapshot">窗口帧快照（提供声明顺序）。</param>
    /// <param name="byKey">载体侧几何（键 → 合成输入；不含顺序）。</param>
    internal static Result Of(
        SurfaceFrameSnapshot snapshot, IReadOnlyDictionary<string, SurfaceComposedCard> byKey)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(byKey);

        var keys = snapshot.OrderedKeys;
        var cards = new List<SurfaceComposedCard>(Math.Min(keys.Count, byKey.Count));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            if (!seen.Add(key)) continue;
            if (!byKey.TryGetValue(key, out var card)) continue;
            cards.Add(card);
            ordered++;
        }

        // 声明表外的键：计数但不落笔（落笔等于承认载体枚举序是第二套顺序真源）。
        var unordered = 0;
        foreach (var key in byKey.Keys)
        {
            if (!seen.Contains(key)) unordered++;
        }

        return new Result(cards, ordered, unordered);
    }
}
