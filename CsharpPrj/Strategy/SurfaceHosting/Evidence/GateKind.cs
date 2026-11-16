#nullable enable

namespace Strategy.SurfaceHosting.Evidence;

/// <summary>
/// 闸类别（**一 msgId 一闸类别**）：同一事实只能有一种放行口径，重复声明直接失败。
/// <para>类别语义与 <c>Share.SurfacePaint.Compat.SurfaceLogEmission</c> 的五个预算族一一对应，
/// 但本层不引用该类型：由 L3 的 Sink 适配器把类别映射到具体实现。</para>
/// </summary>
public enum GateKind
{
    /// <summary>必发（逐键每拍有行数上限）。</summary>
    EveryBeat = 0,

    /// <summary>状态变化必发 + 兜底窗口。</summary>
    Changed = 1,

    /// <summary>窗口合并（窗口内最多一行）。</summary>
    Windowed = 2,

    /// <summary>形状签名变化才发 + 心跳兜底（签名只含结构身份）。</summary>
    Shape = 3,

    /// <summary>条件发射：由调用点给出结构判据，本类不再拦截。</summary>
    Conditional = 4,
}
