using System;

namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 光学场分辨率：只允许 DIP / cell 两个单位域。
/// <para><see cref="CellsPerDip"/> ∈ {1,2,4}；<c>cellSizeDip = 1 / CellsPerDip</c>。
/// 全屏稠密覆盖在任何档位都禁止：覆盖是稀疏的，基底是解析的。</para>
/// </summary>
public readonly record struct SurfaceFieldResolution(
    float CellsPerDip,
    float OriginXDip,
    float OriginYDip,
    int CellsX,
    int CellsY)
{
    /// <summary>默认分辨率（1 cell = 1 DIP，原点 0，零格）。</summary>
    public static readonly SurfaceFieldResolution Empty = new(1f, 0f, 0f, 0, 0);

    /// <summary>单格边长（DIP）。</summary>
    public float CellSizeDip => CellsPerDip > 0f ? 1f / CellsPerDip : 0f;

    /// <summary>DIP x → 格下标（唯一取整口径）。</summary>
    public int CellXOf(float xDip) => (int)MathF.Floor((xDip - OriginXDip) * CellsPerDip);

    /// <summary>DIP y → 格下标（唯一取整口径）。</summary>
    public int CellYOf(float yDip) => (int)MathF.Floor((yDip - OriginYDip) * CellsPerDip);
}
