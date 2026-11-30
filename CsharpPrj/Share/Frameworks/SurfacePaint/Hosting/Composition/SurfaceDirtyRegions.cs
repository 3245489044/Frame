#nullable enable

using System;
using System.Collections.Generic;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 脏区失效范围（一次提交最多失效一个具名区域；全量 / 叠加层必须显式）。
/// </summary>
public enum SurfaceDirtyScope
{
    /// <summary>本拍无失效（指纹未变 / 跳拍 / 阻断）。</summary>
    None = 0,

    /// <summary>单一具名区域失效（键见 <see cref="SurfaceDirtyRegion"/>）。</summary>
    Region = 1,

    /// <summary>叠加层失效（显式触发，单独计数）。</summary>
    Overlay = 2,

    /// <summary>整窗失效（显式触发，单独计数）。</summary>
    Full = 3,
}

/// <summary>
/// 脏区（失效单位 = 具名区域 + revision，**不是**「某个控件 Paint 了一次」）。
/// <para><see cref="Revision"/> 取产生它的快照代次：同一 revision 下的失效集在任意载体上必须相同。</para>
/// </summary>
/// <param name="RegionKey">区域键（页场区域 / 卡片键 / 叠加层键）。</param>
/// <param name="Revision">失效所属代次（单调）。</param>
public readonly record struct SurfaceDirtyRegion(string RegionKey, long Revision)
{
    /// <summary>页场区域键（整窗底图；变了即整窗失效）。</summary>
    public const string PageKey = "page";

    /// <summary>叠加层区域键（显式失效，不与页场/卡片混计）。</summary>
    public const string OverlayKey = "overlay";

    /// <summary>页场区域失效。</summary>
    /// <param name="revision">代次。</param>
    public static SurfaceDirtyRegion Page(long revision) => new(PageKey, revision);

    /// <summary>叠加层失效（唯一入口；调用方必须显式使用，不得由指纹推导）。</summary>
    /// <param name="revision">代次。</param>
    public static SurfaceDirtyRegion Overlay(long revision) => new(OverlayKey, revision);
}

/// <summary>
/// 一次提交的脏区计划：<see cref="Scope"/> 是本拍唯一失效范围，<see cref="Regions"/> 是具名失效集。
/// <para><b>规则</b>：一帧最多失效一个具名区域；若指纹变化归因到多个卡片，则**显式**降级为
/// <see cref="SurfaceDirtyScope.Full"/>（计 <see cref="ReasonMultiRegion"/>），不得把 N 张卡各记一次。</para>
/// </summary>
/// <param name="Scope">失效范围。</param>
/// <param name="Regions">具名失效集（None ⇒ 空）。</param>
/// <param name="ChangedCards">本拍归因为变化的卡片数（诊断；Full 时也可能 &gt; 1）。</param>
/// <param name="Revision">失效所属代次。</param>
/// <param name="Reason">判据原因码（证据面，不得为空）。</param>
public readonly record struct SurfaceDirtyPlan(
    SurfaceDirtyScope Scope,
    IReadOnlyList<SurfaceDirtyRegion> Regions,
    int ChangedCards,
    long Revision,
    string Reason)
{
    /// <summary>本拍无失效。</summary>
    /// <param name="revision">代次。</param>
    public static SurfaceDirtyPlan None(long revision)
        => new(SurfaceDirtyScope.None, Array.Empty<SurfaceDirtyRegion>(), 0, revision, SurfaceDirtyReason.None);

    /// <summary>本拍整窗失效（显式）。</summary>
    /// <param name="revision">代次。</param>
    /// <param name="reason">原因码。</param>
    /// <param name="changedCards">变化的卡片数（缺省 0）。</param>
    public static SurfaceDirtyPlan Full(long revision, string reason, int changedCards = 0)
        => new(
            SurfaceDirtyScope.Full,
            new[] { SurfaceDirtyRegion.Page(revision) },
            changedCards,
            revision,
            reason);

    /// <summary>是否需要重画。</summary>
    public bool RequiresRepaint => Scope != SurfaceDirtyScope.None;

    /// <summary>是否整窗失效。</summary>
    public bool IsFull => Scope == SurfaceDirtyScope.Full;
}

/// <summary>脏区原因码的唯一字面量来源。</summary>
public static class SurfaceDirtyReason
{
    /// <summary>无失效（指纹等价 / 跳拍 / 阻断）。</summary>
    public const string None = "dirty-none";

    /// <summary>首帧（没有可比较的上一帧）。</summary>
    public const string FirstFrame = "dirty-first-frame";

    /// <summary>视口尺寸变了（整窗重建）。</summary>
    public const string Viewport = "dirty-viewport";

    /// <summary>页场变了（整窗底图）。</summary>
    public const string PageField = "dirty-page-field";

    /// <summary>单卡区域失效。</summary>
    public const string Region = "dirty-region";

    /// <summary>多个卡片同时变化（显式全量，不逐卡记）。</summary>
    public const string MultiRegion = "dirty-multi-region";

    /// <summary>指纹变了但归因不到具名区域（序/裁剪/光等）：显式全量。</summary>
    public const string Unattributed = "dirty-unattributed";

    /// <summary>阻断帧（没有新像素，保持上一帧）。</summary>
    public const string Blocked = "dirty-blocked";

    /// <summary>叠加层显式失效。</summary>
    public const string Overlay = "dirty-overlay-explicit";
}

/// <summary>
/// 逐窗口脏区账（**指纹是「变没变」的唯一判据**）：
/// <para>① 先比较整窗 <see cref="SurfaceFrameSnapshot.Fingerprint"/>——相等即无失效，不看位图引用、不看控件；
/// ② 不等时归因到**区域级**（页场 / 单卡），多区域变化一律显式全量；
/// ③ 全量与叠加层失效分别计数，不得沉默混进区域计数。</para>
/// <para>线程归属：与呈现/合成同线程串行调用；健康面只读计数。旧的「按控件 Paint 次数记脏」不再参与本账。</para>
/// </summary>
public sealed class SurfaceDirtyRegionLedger
{
    private readonly object _gate = new();
    private SurfaceFrameSnapshot? _last;
    private SurfaceDirtyPlan _plan = SurfaceDirtyPlan.None(0);
    private long _regionTotal;
    private long _fullTotal;
    private long _overlayTotal;

    /// <summary>最近一次判定的计划（健康/诊断读取面）。</summary>
    public SurfaceDirtyPlan LastPlan
    {
        get
        {
            lock (_gate) return _plan;
        }
    }

    /// <summary>累计区域级失效次数。</summary>
    public long RegionTotal
    {
        get
        {
            lock (_gate) return _regionTotal;
        }
    }

    /// <summary>累计整窗失效次数（显式计数）。</summary>
    public long FullTotal
    {
        get
        {
            lock (_gate) return _fullTotal;
        }
    }

    /// <summary>累计叠加层失效次数（显式计数）。</summary>
    public long OverlayTotal
    {
        get
        {
            lock (_gate) return _overlayTotal;
        }
    }

    /// <summary>
    /// 判定本拍失效计划（每次提交调用一次；内部更新「上一帧」比较基准）。
    /// </summary>
    /// <param name="snapshot">本拍快照。</param>
    public SurfaceDirtyPlan Evaluate(SurfaceFrameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_gate)
        {
            var plan = Classify(_last, snapshot);
            _last = snapshot;
            _plan = plan;

            switch (plan.Scope)
            {
                case SurfaceDirtyScope.Region:
                    _regionTotal++;
                    break;
                case SurfaceDirtyScope.Full:
                    _fullTotal++;
                    break;
            }

            return plan;
        }
    }

    /// <summary>
    /// 叠加层显式失效（唯一入口）：不从指纹推导、不改变「上一帧」基准，独立计数。
    /// </summary>
    /// <param name="revision">失效所属代次。</param>
    public SurfaceDirtyPlan InvalidateOverlay(long revision)
    {
        lock (_gate)
        {
            _overlayTotal++;
            var plan = new SurfaceDirtyPlan(
                SurfaceDirtyScope.Overlay,
                new[] { SurfaceDirtyRegion.Overlay(revision) },
                0,
                revision,
                SurfaceDirtyReason.Overlay);
            _plan = plan;
            return plan;
        }
    }

    /// <summary>清空比较基准与计数（卸载/测试）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _last = null;
            _plan = SurfaceDirtyPlan.None(0);
            _regionTotal = 0;
            _fullTotal = 0;
            _overlayTotal = 0;
        }
    }

    /// <summary>纯判定体（无状态；<paramref name="previous"/> 只作比较基准）。</summary>
    private static SurfaceDirtyPlan Classify(SurfaceFrameSnapshot? previous, SurfaceFrameSnapshot current)
    {
        var revision = current.Generation;

        // 没有新像素的三类拍（阻断 / 输入等价 / 空帧）一律不失效：它们不是「内容变了」。
        if (current.Disposition == SurfaceFrameDisposition.Blocked)
        {
            return new SurfaceDirtyPlan(
                SurfaceDirtyScope.None, Array.Empty<SurfaceDirtyRegion>(), 0, revision,
                SurfaceDirtyReason.Blocked);
        }

        if (current.Disposition == SurfaceFrameDisposition.Unchanged)
            return SurfaceDirtyPlan.None(revision);

        if (previous is null) return SurfaceDirtyPlan.Full(revision, SurfaceDirtyReason.FirstFrame);

        // ① 指纹唯一源：整窗指纹等价 ⇒ 无失效（即使位图引用/控件树不同）。
        if (string.Equals(previous.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
            return SurfaceDirtyPlan.None(revision);

        // ② 整窗相关变化：视口尺寸 / 页场底图 ⇒ 显式全量。
        if (previous.Viewport.Width != current.Viewport.Width
            || previous.Viewport.Height != current.Viewport.Height)
        {
            return SurfaceDirtyPlan.Full(revision, SurfaceDirtyReason.Viewport);
        }

        var pageChanged = previous.BackdropVersion != current.BackdropVersion
                          || (previous.PageField is null) != (current.PageField is null);
        if (pageChanged) return SurfaceDirtyPlan.Full(revision, SurfaceDirtyReason.PageField);

        // ③ 区域级归因：只比较逐卡指纹（派生于同一像素输入令牌，不另算几何）。
        var changed = ChangedCardKeys(previous, current);
        return changed.Count switch
        {
            0 => SurfaceDirtyPlan.Full(revision, SurfaceDirtyReason.Unattributed),
            1 => new SurfaceDirtyPlan(
                SurfaceDirtyScope.Region,
                new[] { new SurfaceDirtyRegion(changed[0], revision) },
                1,
                revision,
                SurfaceDirtyReason.Region),
            // 一帧最多失效一个具名区域：多区域变化必须显式全量，不得逐卡各记一次。
            _ => SurfaceDirtyPlan.Full(revision, SurfaceDirtyReason.MultiRegion, changed.Count),
        };
    }

    /// <summary>逐卡指纹差异（增删 + 指纹不等；序数排序保证证据稳定）。</summary>
    private static List<string> ChangedCardKeys(SurfaceFrameSnapshot previous, SurfaceFrameSnapshot current)
    {
        var changed = new List<string>();
        foreach (var pair in current.Cards)
        {
            if (!previous.Cards.TryGetValue(pair.Key, out var oldFace)
                || !string.Equals(oldFace.Fingerprint, pair.Value.Fingerprint, StringComparison.Ordinal))
            {
                changed.Add(pair.Key);
            }
        }

        foreach (var key in previous.Cards.Keys)
        {
            if (!current.Cards.ContainsKey(key)) changed.Add(key);
        }

        changed.Sort(StringComparer.Ordinal);
        return changed;
    }
}
