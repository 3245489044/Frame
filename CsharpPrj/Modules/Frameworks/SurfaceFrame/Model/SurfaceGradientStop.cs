#nullable enable

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>渐变色标（仅 <see cref="SurfaceDrawOp.Fill"/> 使用）。</summary>
/// <param name="Offset">位置（0..1）。</param>
/// <param name="Argb">颜色（打包 ARGB）。</param>
public readonly record struct SurfaceGradientStop(float Offset, int Argb);
