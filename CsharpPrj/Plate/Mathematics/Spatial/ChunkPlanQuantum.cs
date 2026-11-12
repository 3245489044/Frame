namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 相机位姿量化口径的唯一 ε（位置 cm / 角度 rad）。
/// <para><b>CameraPoseDelta 与 ChunkPlanKey 必须同源：改一处即改两处判据。</b>
/// 重绘判定（宿主）与规划门控（可见性）若各留一份容差，就会出现「宿主判没动、门控判动了」
/// 的每拍空转——重算整段候选却不出帧。</para>
/// <para>量化不是比较：键要逐位相等，浮点末位抖动必须落进同一个桶。</para>
/// </summary>
public static class ChunkPlanQuantum
{
    /// <summary>位置容差 0.01 cm（0.1 mm）：低于可见位移，高于位姿积分抖动。</summary>
    public const float PositionEpsilonCm = 0.01f;

    /// <summary>角度容差 1e-4 rad（≈0.0057°）：鼠标 1 px = 2.2e-3 rad 的 1/22，不会吞输入。</summary>
    public const float AngleEpsilonRad = 1e-4f;

    /// <summary>位置或角度任一维度超出各自 ε 即 true（低于阈值 ⇒ 不值得重算/重绘）。</summary>
    public static bool Exceeds(float positionDeltaCm, float angleDeltaRad)
        => MathF.Abs(positionDeltaCm) > PositionEpsilonCm
           || MathF.Abs(angleDeltaRad) > AngleEpsilonRad;
}
