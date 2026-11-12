using MathematicalAlgorithms.Foundation;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 重绘阈值（位置 cm / 角度 rad）——<b>不是规划键的量化口径</b>。
/// <para>宿主「是否重绘」看人眼是否看得出来（本类）；规划键看可见集是否可能改变，已改为整数
/// <see cref="CellPose"/>（1 cm / 1e-6 rad），不得再用本类的 ε 取整入键。</para>
/// <para><b>数值单源 = <see cref="Tolerance.Redraw"/>；本类只做 <c>const</c> 别名，不得重写字面量。</b>
/// 重绘判定与流式滞回必须同源，否则会出现「宿主判没动、门控判动了」的每拍空转。</para>
/// </summary>
public static class ChunkPlanQuantum
{
    /// <summary>位置容差 0.01 cm（0.1 mm）：低于可见位移，高于位姿积分抖动。</summary>
    public const float PositionEpsilonCm = Tolerance.Redraw.PositionCm;

    /// <summary>角度容差 1e-4 rad（≈0.0057°）：鼠标 1 px = 2.2e-3 rad 的 1/22，不会吞输入。</summary>
    public const float AngleEpsilonRad = Tolerance.Redraw.AngleRad;

    /// <summary>位置或角度任一维度超出各自 ε 即 true（低于阈值 ⇒ 不值得重算/重绘）。</summary>
    public static bool Exceeds(float positionDeltaCm, float angleDeltaRad)
        => MathF.Abs(positionDeltaCm) > PositionEpsilonCm
           || MathF.Abs(angleDeltaRad) > AngleEpsilonRad;
}
