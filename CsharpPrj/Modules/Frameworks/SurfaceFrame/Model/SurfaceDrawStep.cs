#nullable enable

using System;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>源层在载体上的唯一投影归属；同一 LayerId 只能由一个出口产生可见结果。</summary>
public enum SurfaceProjectionOwner
{
    /// <summary>通用帧背景/绘制步骤（Fill、Gradient、Backdrop 及其合法降级）。</summary>
    Frame = 0,

    /// <summary>描边、阴影、内光和高光的归一化 BorderModel 出口。</summary>
    BorderModel = 1,

    /// <summary>纹理、贴画及九宫格的专用出口。</summary>
    Texture = 2,
}

/// <summary>
/// 一个绘制步骤（纯数据）：执行器只把它翻译成载体 API，不再判断材质/档位/能力。
/// </summary>
/// <param name="Op">算子（必须在 <see cref="SurfaceDrawOpVocabulary"/> 内）。</param>
/// <param name="LayerId">层标识（诊断与稳定序用；空串允许，但同面内应唯一）。</param>
/// <param name="Params">已解析参数。</param>
/// <param name="Opacity">整步不透明度（0..1）。</param>
/// <param name="ProjectionOwner">唯一投影出口；仅约束载体翻译，不改变 GDI 等执行器按 Op 绘制。</param>
public sealed record SurfaceDrawStep(
    SurfaceDrawOp Op,
    string LayerId,
    SurfaceDrawParams Params,
    float Opacity,
    SurfaceProjectionOwner ProjectionOwner = SurfaceProjectionOwner.Frame)
{
    /// <summary>兼容旧烘焙调用方的四参构造；默认归属通用帧投影。</summary>
    public SurfaceDrawStep(SurfaceDrawOp op, string layerId, SurfaceDrawParams parameters, float opacity)
        : this(op, layerId, parameters, opacity, SurfaceProjectionOwner.Frame)
    {
    }

    /// <summary>兼容旧烘焙调用方的四参工厂；默认归属通用帧投影。</summary>
    public static SurfaceDrawStep Create(
        SurfaceDrawOp op, string layerId, SurfaceDrawParams parameters, float opacity)
        => Create(op, layerId, parameters, opacity, SurfaceProjectionOwner.Frame);

    /// <summary>创建步骤（词表外的算子直接拒绝：INV-2）。</summary>
    public static SurfaceDrawStep Create(
        SurfaceDrawOp op,
        string layerId,
        SurfaceDrawParams parameters,
        float opacity,
        SurfaceProjectionOwner projectionOwner = SurfaceProjectionOwner.Frame)
    {
        if (!SurfaceDrawOpVocabulary.IsDefined(op))
        {
            throw new ArgumentOutOfRangeException(nameof(op), op, "绘制算子不在 SurfaceDrawOp 词表内（INV-2）。");
        }

        if (!float.IsFinite(opacity) || opacity < 0f || opacity > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "不透明度必须落在 0..1。");
        }

        return new SurfaceDrawStep(op, layerId ?? string.Empty, parameters, opacity, projectionOwner);
    }
}
