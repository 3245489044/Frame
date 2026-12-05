#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend.Abstractions;

/// <summary>写回计划种类（L1 通用契约；收敛整页/区域/键控树/叶子四通道，替代各后端各自为政的写分支）。</summary>
public enum UiWriteKind
{
    /// <summary>不写（显式空计划，取代哨兵串）。</summary>
    Skip = 0,
    /// <summary>区域写（按具名区域根；payload = HTML 片段，由写原语键控对齐）。</summary>
    Region,
    /// <summary>键控节点树写（payload = <see cref="UiNode"/>，经对齐原语落地）。</summary>
    Tree,
    /// <summary>叶子定点写（payload = 值；仅更新命中单元素）。</summary>
    Leaf,
    /// <summary>整文档写（首挂载/显式策略，非隐式回退）。</summary>
    FullDocument,

    /// <summary>键控树 + 易变叶子合并写（同拍：区域树先落地，叶子后定点更新；payload 按 <see cref="UiNode"/>/string 区分）。</summary>
    TreeAndLeaf,

    /// <summary>流追加（append-only 面：日志 / 过程帧 / 消息气泡；payload = <see cref="UiStreamAppend"/>）。
    /// 语义 = 只增不重建：按项 key 定点更新同名项，其余插入流首，并按 cap 裁尾。</summary>
    Append,

    /// <summary>流裁剪（保留流首 N 项；payload = <see cref="UiStreamTrim"/>）。</summary>
    Trim,

    /// <summary>同拍组合（树 + 流 + 叶子，按载荷形态分派；顺序 = 树 → 流 → 叶子）。
    /// payload 判别：<see cref="UiNode"/> / <see cref="UiStreamAppend"/> / string。</summary>
    Composite,
}

/// <summary>流项（append-only 面单条）：<paramref name="Key"/> 为稳定键（同键 ⇒ 定点更新，不新增行）。</summary>
public sealed record UiStreamItem(string Key, string Html);

/// <summary>流方向（DOM 序）：<see cref="NewestFirst"/> = 流首为最新（日志/过程帧）；<see cref="OldestFirst"/> = 流尾为最新（会话气泡）。</summary>
public enum UiStreamDirection
{
    NewestFirst = 0,
    OldestFirst,
}

/// <summary>流追加载荷：<paramref name="Items"/> 按「新→旧」序；<paramref name="Cap"/> 为流长度上限（null/≤0 = 不裁）；
/// <paramref name="Direction"/> 决定插入端与裁剪端（缺省 NewestFirst = 日志语义，零回归）。
/// <para><paramref name="Replace"/>=true 表示「本拍该流的**全集**就是这些段」：DOM 侧按 key 集合对齐后
/// 删除未声明的既有段（全集替换，非清空动词；集合为空 = 该流无段）。</para></summary>
public sealed record UiStreamAppend(
    IReadOnlyList<UiStreamItem> Items,
    int? Cap = null,
    UiStreamDirection Direction = UiStreamDirection.NewestFirst,
    bool Replace = false)
{
    /// <summary>全集替换载荷（单一构造点：流通道的「N↔0」唯一表达；不用 Trim(0)/空串清空）。</summary>
    public static UiStreamAppend Set(
        IReadOnlyList<UiStreamItem> items, UiStreamDirection direction = UiStreamDirection.OldestFirst)
    {
        if (items is null) throw new ArgumentNullException(nameof(items));
        return new UiStreamAppend(items, null, direction, Replace: true);
    }
}

/// <summary>流裁剪载荷：保留流首 <paramref name="Keep"/> 项（≤0 = 不裁）。</summary>
public sealed record UiStreamTrim(int Keep);

/// <summary>
/// 区域 HTML 载荷（显式标记）：同拍组合中按「区域键控对齐」写（区别于易变叶子字符串）。
/// <para>用于视图根投影（容器键 = 视图宿主名），使根写与叶子写分派可判。</para>
/// </summary>
public sealed record UiRegionHtml(string Html);

/// <summary>单条写回目标（Region/Tree/Leaf 用具名 Name；FullDocument 用 null）。Payload 形态随 Kind：Region=string / Tree=UiNode / Leaf=string / FullDocument=string。</summary>
public readonly record struct UiWriteTarget(string? Name, object? Payload);

/// <summary>
/// 写回计划（L1 通用契约）——业务/渲染侧唯一产出形态；由写协调器（单写者）独占执行，产出 <see cref="UiWriteResult"/>。
/// <paramref name="Interaction"/> 为键控对齐后回放的交互态（滚动/焦点）；<paramref name="TraceId"/> 为刷新链路追踪号（一次刷新一条轨迹）；
/// <paramref name="Source"/> 为写回来源（决定收敛窗口/合并优先级；Tick 只允许易变叶子目标）。
/// </summary>
public sealed record UiWritePlan(
    UiWriteKind Kind,
    IReadOnlyList<UiWriteTarget> Targets,
    string? Fingerprint = null,
    UiInteractionSnapshot? Interaction = null,
    string? TraceId = null,
    UiWriteSource Source = UiWriteSource.Mount,
    string? DocumentId = null)
{
    /// <summary>
    /// 写回结算回调（仅进程内使用）：由唯一写协调器在拿到逐目标结果后，以**实际执行计划**与结果调用；
    /// 异常/未执行时结果为 <see langword="null"/>。它不参与计划内容指纹与跨进程序列化。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Action<UiWritePlan, UiWriteResult?>? OnSettled { get; init; }

    /// <summary>不写（显式空计划）。</summary>
    public static UiWritePlan Skip { get; } = new(UiWriteKind.Skip, Array.Empty<UiWriteTarget>());

    /// <summary>单区域计划（HTML 片段写作载荷）。</summary>
    public static UiWritePlan Region(string regionName, string html, string? fingerprint = null, UiWriteSource source = UiWriteSource.Mount, string? documentId = null)
        => new(UiWriteKind.Region, new[] { new UiWriteTarget(regionName, html) }, fingerprint, null, null, source, documentId);

    /// <summary>
    /// 区域**清空**计划（唯一显式清空入口）。
    /// <para>存在理由（ERR-4）：空载荷此前只能靠「函数返回空串」间接表达，与「本拍无产出」不可区分；
    /// 清空必须是指令，不是缺值。非计划路径的空文本仍按「无内容写回」处理（不触 DOM）。</para>
    /// </summary>
    public static UiWritePlan Clear(string regionName, UiWriteSource source = UiWriteSource.Interactive, string? documentId = null)
        => new(UiWriteKind.Region, new[] { new UiWriteTarget(regionName, string.Empty) }, null, null, null, source, documentId);

    /// <summary>多区域计划。</summary>
    public static UiWritePlan Regions(IReadOnlyList<UiWriteTarget> regions, string? fingerprint = null, UiWriteSource source = UiWriteSource.Mount, string? documentId = null)
        => new(UiWriteKind.Region, regions, fingerprint, null, null, source, documentId);

    /// <summary>键控节点树计划（单区域）。</summary>
    public static UiWritePlan Tree(string regionName, UiNode tree, string? fingerprint = null, UiWriteSource source = UiWriteSource.Mount)
        => new(UiWriteKind.Tree, new[] { new UiWriteTarget(regionName, tree) }, fingerprint, null, null, source);

    /// <summary>键控节点树计划（多区域；每目标 payload = <see cref="UiNode"/>）。</summary>
    public static UiWritePlan Trees(IReadOnlyList<UiWriteTarget> trees, UiInteractionSnapshot? interaction = null, string? fingerprint = null, string? traceId = null, UiWriteSource source = UiWriteSource.Mount, string? documentId = null)
        => new(UiWriteKind.Tree, trees, fingerprint, interaction, traceId, source, documentId);

    /// <summary>带追踪号的键控节点树计划（多区域）。</summary>
    public static UiWritePlan TreesTraced(IReadOnlyList<UiWriteTarget> trees, UiInteractionSnapshot? interaction, string? traceId)
        => new(UiWriteKind.Tree, trees, null, interaction, traceId);

    /// <summary>键控节点树 + 易变叶子合并计划（同拍两通道：树先落地、叶子后定点；叶子不触发区域重渲染）。</summary>
    public static UiWritePlan TreesAndLeaves(
        IReadOnlyList<UiWriteTarget> trees, IReadOnlyList<UiWriteTarget> leaves,
        UiInteractionSnapshot? interaction = null, string? traceId = null)
    {
        var targets = new List<UiWriteTarget>(trees.Count + leaves.Count);
        targets.AddRange(trees);
        targets.AddRange(leaves);
        return new(UiWriteKind.TreeAndLeaf, targets, null, interaction, traceId);
    }

    /// <summary>叶子定点写计划。</summary>
    public static UiWritePlan Leaf(string name, string value)
        => new(UiWriteKind.Leaf, new[] { new UiWriteTarget(name, value) });
    /// <summary>多点叶子定点写计划（替换易变叶子值，不重渲染区域）。</summary>
    public static UiWritePlan Leaves(IReadOnlyList<UiWriteTarget> leaves, UiInteractionSnapshot? interaction = null, string? traceId = null, UiWriteSource source = UiWriteSource.Mount)
        => new(UiWriteKind.Leaf, leaves, null, interaction, traceId, source);

    /// <summary>流追加计划（append-only 面单点落地；<paramref name="items"/> 按「新→旧」序）。
    /// <paramref name="replace"/>=true ⇒ 全集替换（同 <see cref="UiStreamAppend.Set"/> 语义）。</summary>
    public static UiWritePlan Append(
        string stream, IReadOnlyList<UiStreamItem> items, int? cap = null,
        UiStreamDirection direction = UiStreamDirection.NewestFirst, UiWriteSource source = UiWriteSource.Mount,
        bool replace = false)
        => new(UiWriteKind.Append, new[] { new UiWriteTarget(stream, new UiStreamAppend(items, cap, direction, replace)) }, null, null, null, source);

    /// <summary>多流追加计划（每目标 `Name`=流名、payload=<see cref="UiStreamAppend"/>）。</summary>
    public static UiWritePlan AppendMany(IReadOnlyList<UiWriteTarget> streams, string? traceId = null, UiWriteSource source = UiWriteSource.Mount)
        => new(UiWriteKind.Append, streams, null, null, traceId, source);

    /// <summary>流裁剪计划（保留流首 <paramref name="keep"/> 项）。</summary>
    public static UiWritePlan Trim(string stream, int keep)
        => new(UiWriteKind.Trim, new[] { new UiWriteTarget(stream, new UiStreamTrim(keep)) });

    /// <summary>同拍组合计划（树 → 流 → 叶子；载荷形态分派）。</summary>
    public static UiWritePlan Composite(
        IReadOnlyList<UiWriteTarget> targets, UiInteractionSnapshot? interaction = null, string? traceId = null, UiWriteSource source = UiWriteSource.Mount, string? documentId = null)
        => new(UiWriteKind.Composite, targets, null, interaction, traceId, source, documentId);

    /// <summary>整文档写计划（唯一整页出口；缺省 Mount 语义）。</summary>
    public static UiWritePlan FullDocument(string html, string? fingerprint = null, UiWriteSource source = UiWriteSource.Mount, string? documentId = null)
        => new(UiWriteKind.FullDocument, new[] { new UiWriteTarget(null, html) }, fingerprint, null, null, source, documentId);
}
