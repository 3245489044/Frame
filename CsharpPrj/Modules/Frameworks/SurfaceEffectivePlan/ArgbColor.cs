using System;

namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>
/// 唯一跨边界颜色值：内部始终为 0xAARRGGBB 整数，不持有 System.Drawing 类型。
/// </summary>
public readonly record struct ArgbColor : IEquatable<ArgbColor>
{
    public ArgbColor(int argb) => Argb = argb;

    public int Argb { get; }

    public byte A => (byte)((uint)Argb >> 24);

    public byte R => (byte)((uint)Argb >> 16);

    public byte G => (byte)((uint)Argb >> 8);

    public byte B => (byte)Argb;

    public static ArgbColor FromArgb(int argb) => new(argb);

    public static ArgbColor FromArgb(byte alpha, byte red, byte green, byte blue)
        => new(unchecked((int)((uint)alpha << 24 | (uint)red << 16 | (uint)green << 8 | blue)));

    /// <summary>CSS 8 位 #RRGGBBAA；不透明时也保留末尾 FF，便于无损诊断。</summary>
    public string ToCssHex()
        => FormattableString.Invariant($"#{R:x2}{G:x2}{B:x2}{A:x2}");

    /// <summary>CSS 紧凑形式：不透明输出 #RRGGBB，否则输出 #RRGGBBAA。</summary>
    public string ToCssCompact()
        => A == 255
            ? FormattableString.Invariant($"#{R:x2}{G:x2}{B:x2}")
            : ToCssHex();

    /// <summary>Card 旧声明边界：#AARRGGBB。只允许在该边界显式调用。</summary>
    public string ToCardDeclaration() => $"#{Argb:X8}";

    public override string ToString() => ToCssHex();
}
