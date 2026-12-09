namespace UniversalWorkflowFramework.Relations;

/// <summary>
/// 载体状态 → 实体面状态（C2 唯一映射点）。
/// <para>把 <see cref="CarrierState"/>（载体探针词表）收敛到规范词表 <see cref="EntityFaceState"/>；
/// 消费方读 <see cref="EntityFaceState"/>，禁各自重写 Satisfied/Present/Exists 的映射。</para>
/// </summary>
public static class EntityFaceStateMapping
{
    /// <summary>载体状态映射到实体面规范态（Present→Exists / Unknown→Unobservable）。</summary>
    /// <param name="state">载体状态。</param>
    public static EntityFaceState ToEntityFaceState(this CarrierState state) => state switch
    {
        CarrierState.Present => EntityFaceState.Exists,
        CarrierState.Missing => EntityFaceState.Missing,
        CarrierState.Unknown => EntityFaceState.Unobservable,
        CarrierState.NotApplicable => EntityFaceState.NotApplicable,
        _ => EntityFaceState.Unobservable,
    };
}
