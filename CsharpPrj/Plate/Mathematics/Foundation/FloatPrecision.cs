using TConfig.GameMath;

namespace MathematicalAlgorithms.Foundation;

/// <summary>
/// float 精度契约：世界坐标越大，ulp 越大（2^20 cm 处 ulp≈0.125 cm，已大于规划 ε=0.01 cm）。
/// <para>因此大坐标的量必须在整数域做（<see cref="WorldOrigin"/> / <see cref="CellPose"/>），
/// float 只用于「相对当前帧原点」的量，且本地绝对值不得超过 <see cref="MaxLocalExtentCm"/>。</para>
/// </summary>
public static class FloatPrecision
{
    /// <summary>
    /// 本地坐标上限（cm）：2^19 = 524,288 cm（≈5.24 km）。该处 ulp = 0.0625 cm，远小于 1 体素。
    /// </summary>
    public const float MaxLocalExtentCm = 1 << 19;

    /// <summary>世界格 ↔ 本地坐标往返的允许误差（cm），见不变式 M1。</summary>
    public const float RoundTripSlackCm = 0.5f;

    /// <summary>单值本地安全判定；NaN / ∞ 判不安全（不静默放行）。</summary>
    public static bool IsLocalSafe(float cm) => MathF.Abs(cm) <= MaxLocalExtentCm;

    public static bool IsLocalSafe(in Vec3 localCm)
        => IsLocalSafe(localCm.X) && IsLocalSafe(localCm.Y) && IsLocalSafe(localCm.Z);

    /// <summary>该值处的 float 相邻间距（cm）。<c>UlpCm(2^19)=0.0625</c>、<c>UlpCm(2^23)=1</c>。</summary>
    public static float UlpCm(float cm)
    {
        float magnitude = MathF.Abs(cm);
        return MathF.BitIncrement(magnitude) - magnitude;
    }
}
