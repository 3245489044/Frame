#nullable enable

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>算子落笔目标（载体侧最小端口；不暴露宿主控件类型）。</summary>
public interface ISurfaceMaterialTarget
{
    /// <summary>落一个算子（只含 id / 材质 / 档位；载体自行解释参数）。</summary>
    /// <param name="opId">算子 id。</param>
    /// <param name="materialId">材质 id。</param>
    /// <param name="tierId">档位 id。</param>
    void ApplyOp(string opId, string materialId, string tierId);
}

/// <summary>
/// 载体材质后端（**唯一契约**）：只答“这个算子我能不能做、怎么兑现”，不判断材质名。
/// <para>P1–P3 可引用本接口；Engine 因二进制边界不直接引用，由 Frame 侧边界投影器输出请求 DTO。</para>
/// </summary>
public interface ISurfaceMaterialBackend
{
    /// <summary>载体 id。</summary>
    string Carrier { get; }

    /// <summary>查算子能力（唯一来源 = <see cref="SurfaceMaterialTable"/> / 声明 carriers）。</summary>
    /// <param name="opId">算子 id。</param>
    SurfaceCapabilityCell Capability(string opId);

    /// <summary>按计划落笔；缺算子由解释器先行降级，本方法不再判材质名。</summary>
    /// <param name="plan">解释器产物。</param>
    /// <param name="target">落笔目标。</param>
    void Apply(in SurfaceMaterialPlan plan, ISurfaceMaterialTarget target);
}
