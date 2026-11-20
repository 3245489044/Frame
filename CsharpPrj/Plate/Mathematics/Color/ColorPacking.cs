using System.Numerics;

namespace MathematicalAlgorithms.Color;

/// <summary>
/// 8bit 打包颜色 → 0..1 向量（渲染实例数据的唯一解包实现）。
/// <para>口径：<c>0xAARRGGBB</c>；alpha = 0 视为不透明（旧快照/缺省值不带 alpha 位）。</para>
/// </summary>
public static class ColorPacking
{
    /// <summary>ARGB → (R, G, B, A)，各分量 0..1。</summary>
    public static Vector4 ArgbToVector4(uint argb)
    {
        float a = ((argb >> 24) & 0xFF) / 255f;
        return new Vector4(
            ((argb >> 16) & 0xFF) / 255f,
            ((argb >> 8) & 0xFF) / 255f,
            (argb & 0xFF) / 255f,
            a <= 0f ? 1f : a);
    }
}
