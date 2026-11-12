namespace MathematicalAlgorithms.Foundation;

/// <summary>
/// 容差注册表：按域登记，<b>不同域的 ε 不得互相赋值</b>（域隔离见不变式 M8）。
/// <para>本类持有的是各域的<b>唯一字面量</b>；既有常量改为引用这里的 <c>const</c> 别名，不改调用点。</para>
/// </summary>
public static class Tolerance
{
    /// <summary>输入/重绘域：人眼可见位移/转角阈值，只许用于宿主「是否重绘」。</summary>
    public static class Redraw
    {
        /// <summary>位置阈值 0.01 cm（0.1 mm）：低于可见位移，高于位姿积分抖动。</summary>
        public const float PositionCm = 0.01f;

        /// <summary>转角阈值 1e-4 rad（≈0.0057°）：鼠标 1 px = 2.2e-3 rad 的 1/22，不会吞输入。</summary>
        public const float AngleRad = 1e-4f;
    }

    /// <summary>规划域：整数口径（键必须逐位相等，不做浮点比较）。</summary>
    public static class Plan
    {
        /// <summary>位置量子：1 cm（1 体素）。</summary>
        public const int PositionQuantumCm = 1;

        /// <summary>角度量子：1 微弧度。</summary>
        public const int AngleQuantumMicroRad = 1;
    }

    /// <summary>LOD 域：屏幕误差阈值与升降层滞回。</summary>
    public static class Lod
    {
        /// <summary>屏幕空间误差阈值（像素）：选层判据。</summary>
        public const float TauPx = 1.0f;

        /// <summary>升降层滞回比：升层要求误差 &lt; τ/1.3，降层要求误差 &gt; τ×1.3。</summary>
        public const float HysteresisRatio = 1.3f;
    }
}
