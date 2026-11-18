#nullable enable

using System;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 一个绘制步骤（纯数据）：执行器只把它翻译成载体 API，不再判断材质/档位/能力。
/// </summary>
/// <param name="Op">算子（必须在 <see cref="SurfaceDrawOpVocabulary"/> 内）。</param>
/// <param name="LayerId">层标识（诊断与稳定序用；空串允许，但同面内应唯一）。</param>
/// <param name="Params">已解析参数。</param>
/// <param name="Opacity">整步不透明度（0..1）。</param>
public sealed record SurfaceDrawStep(
    SurfaceDrawOp Op,
    string LayerId,
    SurfaceDrawParams Params,
    float Opacity)
{
    /// <summary>创建步骤（词表外的算子直接拒绝：INV-2）。</summary>
    public static SurfaceDrawStep Create(SurfaceDrawOp op, string layerId, SurfaceDrawParams parameters, float opacity)
    {
        if (!SurfaceDrawOpVocabulary.IsDefined(op))
        {
            throw new ArgumentOutOfRangeException(nameof(op), op, "绘制算子不在 SurfaceDrawOp 词表内（INV-2）。");
        }

        if (!float.IsFinite(opacity) || opacity < 0f || opacity > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "不透明度必须落在 0..1。");
        }

        return new SurfaceDrawStep(op, layerId ?? string.Empty, parameters, opacity);
    }
}
