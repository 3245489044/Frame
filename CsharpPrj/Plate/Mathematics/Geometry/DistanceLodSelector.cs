using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 距离分档（LOD）阈值选择：给定升序阈值与当前档，返回带 5% 回差的稳定档位。
/// <para>档位 0 = 最近（全细节），档位 N = 超过 N 个阈值（最粗）。
/// 回差方向：变粗需多越过 5%，变细需回落 5%，避免相机停在阈值上抖动。</para>
/// <para>纯策略运算，不认 LOD 名称；调用方把档位映射成自己的枚举。</para>
/// </summary>
public static class DistanceLodSelector
{
    public const float DefaultHysteresisRatio = 0.05f;

    public static int Select(
        int currentStage,
        float distance,
        IReadOnlyList<float> thresholds,
        float hysteresisRatio = DefaultHysteresisRatio)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        if (thresholds.Count == 0) return 0;

        int clampedCurrent = Math.Clamp(currentStage, 0, thresholds.Count);
        int raw = 0;
        for (int i = 0; i < thresholds.Count; i++)
        {
            if (distance > thresholds[i])
            {
                raw = i + 1;
            }
        }

        if (raw == clampedCurrent) return raw;

        float ratio = Math.Clamp(hysteresisRatio, 0f, 0.5f);

        // 变粗：需要越过目标阈值 1 + ratio。
        if (raw > clampedCurrent)
        {
            float threshold = thresholds[raw - 1];
            return distance > threshold * (1f + ratio) ? raw : clampedCurrent;
        }

        // 变细：需要回落到上一档阈值 1 - ratio 以下。
        float lower = thresholds[clampedCurrent - 1] * (1f - ratio);
        return distance < lower ? raw : clampedCurrent;
    }
}
