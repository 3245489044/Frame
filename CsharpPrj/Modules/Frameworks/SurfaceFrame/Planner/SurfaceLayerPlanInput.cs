#nullable enable

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 单层强类型事实（计划输入）：载体侧把已解析层规格投影成本类型，Planner 只做定序与能力降级。
/// <para>不得携带令牌名或原始文本；缺值用 null（由计划阶段记原因，不在执行器取默认）。</para>
/// </summary>
/// <param name="Op">层意图算子（可能在能力协商中降级）。</param>
/// <param name="LayerId">层标识（诊断与稳定序用）。</param>
/// <param name="Depth">体积列 z 起点（声明深度单位；定序第二键）。</param>
/// <param name="Params">已解析参数。</param>
/// <param name="Opacity">整层不透明度（0..1）。</param>
/// <param name="ProjectionOwner">唯一投影出口；能力降级不改变源层的专属出口。</param>
public sealed record SurfaceLayerPlanInput(
    SurfaceDrawOp Op,
    string LayerId,
    int Depth,
    SurfaceDrawParams Params,
    float Opacity = 1f,
    SurfaceProjectionOwner ProjectionOwner = SurfaceProjectionOwner.Frame)
{
    /// <summary>兼容旧烘焙调用方的四参构造；默认归属通用帧投影。</summary>
    public SurfaceLayerPlanInput(SurfaceDrawOp op, string layerId, int depth, SurfaceDrawParams parameters)
        : this(op, layerId, depth, parameters, 1f, SurfaceProjectionOwner.Frame)
    {
    }

    /// <summary>兼容旧烘焙调用方的五参构造（含 opacity）。</summary>
    public SurfaceLayerPlanInput(
        SurfaceDrawOp op, string layerId, int depth, SurfaceDrawParams parameters, float opacity)
        : this(op, layerId, depth, parameters, opacity, SurfaceProjectionOwner.Frame)
    {
    }
}
