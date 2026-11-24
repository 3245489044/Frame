using System;
using System.Collections.Generic;

namespace Modules.Node.Frame;

/// <summary>
/// 帧链/编辑诊断原因码（受控词单源）：框架只出结构词，不写领域词与 UI 文案。
/// <para>消费方：链计划（同序冲突）、覆写通道（键/校验失败）、可编辑判定（只读原因）。</para>
/// </summary>
public static class FrameEditReasonIds
{
    /// <summary>覆写端口不可用（库未装配）。</summary>
    public const string OverlayStoreUnbound = "overlay-store-unbound";

    /// <summary>覆写载荷非法/合并失败（值不可用，视图仍显示基底）。</summary>
    public const string OverlayInvalid = "overlay-invalid";

    /// <summary>基底键无法派生覆写键（键文法不可识别）。</summary>
    public const string OverlayKeyUnparseable = "overlay-key-unparseable";

    /// <summary>覆写记录 schema 与当前版本不符（须迁移）。</summary>
    public const string OverlaySchemaMismatch = "overlay-schema-mismatch";

    /// <summary>所属组仍在运行（组未封存 ⇒ 基底只读）。</summary>
    public const string GroupRunning = "group-running";

    /// <summary>同组同序冲突（链载荷非法，须可见化）。</summary>
    public const string ChainSeqConflict = "chain-seq-conflict";

    /// <summary>该帧类别只读（策略未授予文本编辑动作）。</summary>
    public const string FrameReadonly = "frame-readonly";

    /// <summary>节点整体只读。</summary>
    public const string NodeReadonly = "node-readonly";

    /// <summary>轮级固定槽未在声明面登记（声明新增槽前该槽只读）。</summary>
    public const string RoundSlotUndeclared = "round-slot-undeclared";

    /// <summary>策略声明缺失（缺省策略生效，可见不猜）。</summary>
    public const string DeclarationMissing = "declaration-missing";
}

/// <summary>调用-结果配对口径（声明注入；缺省 = 同 CallId 精确配对，缺失回退 LIFO）。</summary>
public enum FramePairPolicy
{
    /// <summary>同 CallId 精确配对；无 CallId 时按后进先出回退。</summary>
    CallIdThenLifo = 0,

    /// <summary>只按同 CallId 精确配对（无 CallId 不配对）。</summary>
    CallIdOnly = 1,

    /// <summary>不做配对（只产顺序边/跨组边）。</summary>
    None = 2,
}

/// <summary>
/// 链基座声明（宿主注入）：kind → 角色、配对口径、冲突原因码。
/// <para>
/// 纪律：框架零领域词——角色表由声明面投影（<see cref="FrameRoleSpec"/>），本记录只持有结果；
/// 缺省（<see cref="Empty"/>）可跑：全部 <see cref="FrameRoleIds.Plain"/>、不产配对边、冲突仍可见。
/// </para>
/// </summary>
/// <param name="Roles">kind → 角色（声明投影；缺省空表）。</param>
/// <param name="Pairing">配对口径（声明投影）。</param>
/// <param name="SeqConflictReason">同组同序冲突的原因码（受控词）。</param>
public sealed record FrameChainSpec(
    IReadOnlyDictionary<string, FrameRoleSpec> Roles,
    FramePairPolicy Pairing = FramePairPolicy.CallIdThenLifo,
    string SeqConflictReason = FrameEditReasonIds.ChainSeqConflict)
{
    /// <summary>空声明（缺省可跑）。</summary>
    public static readonly FrameChainSpec Empty =
        new(new Dictionary<string, FrameRoleSpec>(StringComparer.Ordinal));
}
