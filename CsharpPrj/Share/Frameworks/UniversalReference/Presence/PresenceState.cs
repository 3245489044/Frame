namespace UniversalWorkflowFramework.Presence;

/// <summary>
/// 存在性四态（唯一出口词表）：<see cref="Absent"/> 是「已证实不存在」，
/// 读失败/未覆盖是 <see cref="Undecidable"/>，探针或端口缺失是 <see cref="Unsupported"/>。
/// <para>禁把后两者压平成 <see cref="Absent"/>（拒绝动作可以相同，原因出口必须不同）。</para>
/// </summary>
public enum PresenceState
{
    /// <summary>已证实存在。</summary>
    Present = 0,

    /// <summary>已证实不存在（唯一可据以宣称「不存在」的状态）。</summary>
    Absent = 1,

    /// <summary>不可判定：读面失败 / 索引未覆盖（禁据此宣称不存在）。</summary>
    Undecidable = 2,

    /// <summary>能力或端口缺失：探针未装配 / 该键类型无探针（装配缺陷，fail-fast）。</summary>
    Unsupported = 3,
}
