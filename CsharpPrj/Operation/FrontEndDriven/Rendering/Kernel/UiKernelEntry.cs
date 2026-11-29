#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 帧内核入口（影子期）：在一次渲染事务完成后采集一帧，只读、不写界面、不落日志。
/// <para>M1/M2 对账载体：<see cref="LastFacts"/> + <see cref="LastControlIds"/>。</para>
/// <para><see cref="ShadowMode"/> 只在 M1–M3 存在，M4 删除（判据：命中 0）。</para>
/// </summary>
internal static class UiKernelEntry
{
    // 影子开关：static readonly（不用 const，避免 if (!ShadowMode) return 被判不可达）。
    // M4 判据：删除此字段与全部引用（命中 = 0）。
    internal static readonly bool ShadowMode = true;

    private static readonly ConditionalWeakTable<Control, UiTransaction> Transactions = new();
    private static readonly UiFactSink SilentSink = new(null, null);
    private static readonly IReadOnlyList<string> EmptyIds = Array.Empty<string>();

    private static FrameFacts? _lastFacts;
    private static IReadOnlyList<string> _lastControlIds = EmptyIds;
    private static IReadOnlyList<string> _previousControlIds = EmptyIds;
    private static IReadOnlyList<string> _lastAdded = EmptyIds;
    private static IReadOnlyList<string> _lastRemoved = EmptyIds;
    private static int _captureCount;
    private static int _skipCount;
    private static int _lastProjectionTargets;
    private static int _lastProjectionChanged;

    /// <summary>最近一次布局投影的目标数（来自 <c>LayoutProjector.LastProjectionStats.Targets</c>）。</summary>
    internal static int LastProjectionTargets => _lastProjectionTargets;

    /// <summary>最近一次布局投影的实际变更数。</summary>
    internal static int LastProjectionChanged => _lastProjectionChanged;

    /// <summary>
    /// 投影完成回执（M1 对账面）：投影层与帧内核各自观测同一棵控件树，
    /// 两个数必须可对账——不一致即两套遍历出现分歧，必须先修再切主。
    /// </summary>
    internal static void RecordProjection(int targets, int changed)
    {
        _lastProjectionTargets = targets;
        _lastProjectionChanged = changed;
    }

    /// <summary>可选根提供者；未注册时回退 <see cref="Form.ActiveForm"/>（仅 UI 线程可用）。</summary>
    internal static Func<Control?>? RootProvider { get; set; }

    /// <summary>目标几何来源（M3 接线点）；未注入时 Plan 退化为快照差异。</summary>
    internal static IUiGeometrySource GeometrySource { get; private set; } = NullGeometrySource.Instance;

    private static readonly MapGeometrySource MapSource = new();

    /// <summary>
    /// 投影阶段注入本帧目标几何（M3 接线：只此一个调用点）。
    /// 传入空集合等价于清空；不清空则沿用上帧目标（差异会持续被计划检出）。
    /// </summary>
    internal static void SetTargets(IReadOnlyDictionary<Control, UiRect> targets)
    {
        MapSource.SetTargets(targets);
        GeometrySource = MapSource;
    }

    internal static FrameFacts? LastFacts => _lastFacts;

    internal static IReadOnlyList<string> LastControlIds => _lastControlIds;

    /// <summary>本帧新增的 ControlId（相对上一次采集；首帧 = 全部）。</summary>
    internal static IReadOnlyList<string> LastAdded => _lastAdded;

    /// <summary>本帧消失的 ControlId（相对上一次采集）。</summary>
    internal static IReadOnlyList<string> LastRemoved => _lastRemoved;

    internal static int CaptureCount => _captureCount;

    internal static int SkipCount => _skipCount;

    /// <summary>
    /// M3 写面切换开关：为 true 时由 <see cref="ApplyNow"/> 成为 <c>Control.Bounds</c> 的唯一写者，
    /// 同时必须移除 <c>LayoutProjector</c> 内的 ApplyBounds 物理写（否则两个写者）。
    /// <para>M4 判据：本字段随 <see cref="ShadowMode"/> 一并删除（命中 = 0）。</para>
    /// </summary>
    internal static readonly bool ApplyInProjection = false;

    /// <summary>
    /// 以 Kernel 为唯一写者执行一次 Apply（Collect → Plan → Apply → Present → Commit）。
    /// <para>只在 <see cref="ApplyInProjection"/> 为 true 后由投影入口调用；返回值 = 是否执行。</para>
    /// <para>无目标几何时 Plan 不产生 Layout 变更 ⇒ 本方法为 no-op，不会误写。</para>
    /// </summary>
    internal static bool ApplyNow(Control root, string scope)
    {
        if (root is null || root.IsDisposed || !root.IsHandleCreated)
            return false;

        try
        {
            var transaction = new UiTransaction(SilentSink, applyEnabled: true, GeometrySource);
            _lastFacts = transaction.Run(root, scope);
            return true;
        }
        catch (Exception)
        {
            _skipCount++;
            return false;
        }
    }

    /// <summary>渲染事务完成后的影子采集。任何异常不得影响主渲染路径。</summary>
    internal static void Capture(string scope)
    {
        if (!ShadowMode)
            return;

        try
        {
            var root = RootProvider?.Invoke() ?? Form.ActiveForm;
            if (root is null || root.IsDisposed || !root.IsHandleCreated)
            {
                _skipCount++;
                return;
            }

            var transaction = Transactions.GetValue(root, _ => new UiTransaction(SilentSink, applyEnabled: false, GeometrySource));
            _lastFacts = transaction.Run(root, scope);

            var current = SnapshotIds(root);
            ComputeDiff(_previousControlIds, current, out var added, out var removed);
            _lastControlIds = current;
            _lastAdded = added;
            _lastRemoved = removed;
            _previousControlIds = current;
            _captureCount++;
        }
        catch (Exception)
        {
            // 影子期契约：只读旁路，异常即丢弃本帧，不改变主路径行为。
            _skipCount++;
        }
    }

    /// <summary>测试/诊断用：清空影子状态（不触碰任何界面）。</summary>
    internal static void Reset()
    {
        _lastFacts = null;
        _lastControlIds = EmptyIds;
        _previousControlIds = EmptyIds;
        _lastAdded = EmptyIds;
        _lastRemoved = EmptyIds;
        _captureCount = 0;
        _skipCount = 0;
        _lastProjectionTargets = 0;
        _lastProjectionChanged = 0;
        RootProvider = null;
        MapSource.Clear();
        GeometrySource = NullGeometrySource.Instance;
    }

    private static void ComputeDiff(
        IReadOnlyList<string> previous,
        IReadOnlyList<string> current,
        out IReadOnlyList<string> added,
        out IReadOnlyList<string> removed)
    {
        if (previous.Count == 0)
        {
            added = current;
            removed = EmptyIds;
            return;
        }

        var prevSet = new HashSet<string>(previous, StringComparer.Ordinal);
        var currSet = new HashSet<string>(current, StringComparer.Ordinal);

        var add = new List<string>();
        foreach (var id in current)
            if (prevSet.Add(id))
                add.Add(id);

        var remove = new List<string>();
        foreach (var id in previous)
            if (currSet.Add(id))
                remove.Add(id);

        added = add;
        removed = remove;
    }

    private static IReadOnlyList<string> SnapshotIds(Control root)
    {
        var ids = new List<string>(256);
        Collect(root, ids, new Dictionary<string, int>(StringComparer.Ordinal));
        return ids;
    }

    private static void Collect(Control control, List<string> ids, Dictionary<string, int> seen)
    {
        if (control.IsDisposed)
            return;

        var name = string.IsNullOrEmpty(control.Name) ? control.GetType().Name : control.Name;
        if (!seen.TryGetValue(name, out var ordinal))
        {
            seen[name] = 0;
            ids.Add(name);
        }
        else
        {
            ordinal++;
            seen[name] = ordinal;
            ids.Add(name + "#" + ordinal.ToString());
        }

        foreach (Control child in control.Controls)
            Collect(child, ids, seen);
    }
}
