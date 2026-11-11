using Modules.DeclarativeDataflow.RunState;

namespace Operation.HierarchyMethod.Hierarchy.Dataflow.RunState;

/// <summary>
/// 受控阶段词表（内核 <see cref="RunStateStage"/>）与运行快照发布 stage（<see cref="Share.HierarchySupport.RuntimeStage"/>）
/// 之间的**跨程序集接缝**。
/// <para>
/// 归属说明：内核只承载中性受控词，不引用 <c>Share.HierarchySupport</c>（守零项目引用）。
/// 快照发布词表已降为 <see cref="RunStateStage"/> 的纯投影（同值别名），故本接缝不再有「折叠」语义：
/// 两个方向都只走唯一归一表 <see cref="RunStateStage.Normalize"/>，失败/取消在两侧读出同一个值。
/// </para>
/// </summary>
public static class RunStateStageBridge
{
    /// <summary>运行快照 stage → 受控阶段（同一归一表；未知 → <see cref="RunStateStage.Idle"/>）。</summary>
    public static string FromRuntimeStage(string? stage) => RunStateStage.Normalize(stage);

    /// <summary>受控阶段 → 运行快照 stage（同一归一表；失败/取消不再折成 idle）。</summary>
    public static string ToRuntimeStage(string? stage) => RunStateStage.Normalize(stage);
}
