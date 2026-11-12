using TConfig.GameMath;

namespace MathematicalAlgorithms.Foundation;

/// <summary>深度约定：D3D11 深度范围为 [0,1]（不含 GL 的 [-1,1]）。</summary>
public enum DepthConvention
{
    /// <summary>现状语义：近平面 → 0，远平面 → 1（清深 1，比较 LessEqual）。</summary>
    ZeroToOneForwardZ,

    /// <summary>反向 Z：近平面 → 1，远平面 → 0（清深 0，比较 GreaterEqual），近距离精度更高。</summary>
    ZeroToOneReverseZ,
}

/// <summary>深度比较函数（深度写入后的通过判据）。</summary>
public enum DepthTest
{
    LessEqual,
    GreaterEqual,
}

/// <summary>
/// 投影与深度契约（唯一出口）：行向量 <c>v' = v*M</c>，视图空间前方 -Z，<c>clip.w = -z_view</c>。
/// <para>反向 Z 的 <c>zScale = near/(far-near)</c>、<c>wzScale = near·far/(far-near)</c>；
/// 正向 Z 对应 <c>-far/(far-near)</c> 与 <c>-near·far/(far-near)</c>（与既有 <see cref="Matrix4x4.Perspective"/> 逐位一致）。</para>
/// <para>配套契约缺一即错：清深值 + 比较函数 + 着色器直写投影矩阵 + 天空先写最远值。</para>
/// </summary>
public static class ProjectionContract
{
    public static Matrix4x4 Perspective(
        float fovRad, float aspect, float nearCm, float farCm, DepthConvention convention)
    {
        if (!(fovRad > 0f) || !(fovRad < MathF.PI))
            throw new System.ArgumentOutOfRangeException(nameof(fovRad), fovRad, "垂直 FOV 必须落在 (0, π) rad");

        if (!(aspect > 0f) || !float.IsFinite(aspect))
            throw new System.ArgumentOutOfRangeException(nameof(aspect), aspect, "宽高比必须为有限正数");

        if (!(nearCm > 0f))
            throw new System.ArgumentOutOfRangeException(nameof(nearCm), nearCm, "近平面必须为正");

        if (!(farCm > nearCm))
            throw new System.ArgumentOutOfRangeException(nameof(farCm), farCm, "远平面必须大于近平面");

        float yScale = 1f / MathF.Tan(fovRad * 0.5f);
        float xScale = yScale / aspect;
        float range = farCm - nearCm;

        bool reverse = convention switch
        {
            DepthConvention.ZeroToOneReverseZ => true,
            DepthConvention.ZeroToOneForwardZ => false,
            _ => throw new System.ArgumentOutOfRangeException(nameof(convention), convention, "未知深度约定"),
        };

        float zScale = reverse ? nearCm / range : -farCm / range;
        float wzScale = reverse ? nearCm * farCm / range : -nearCm * farCm / range;

        return new Matrix4x4(
            xScale, 0, 0, 0,
            0, yScale, 0, 0,
            0, 0, zScale, -1,
            0, 0, wzScale, 0);
    }

    /// <summary>
    /// 远平面：取「最外 LOD 带外接半径」与「配置最小远平面」的较大者。
    /// <para>两个下限都由调用方给：本层不持有 <c>WorldUnits.CameraNearCm</c>/<c>EngineDefaults.StreamMaxDistance</c> 这类 L1 常量。</para>
    /// </summary>
    public static float FarForCoverage(float outermostBandRadiusCm, float minimumFarCm)
    {
        if (!(outermostBandRadiusCm > 0f))
            throw new System.ArgumentOutOfRangeException(nameof(outermostBandRadiusCm), outermostBandRadiusCm, "最外带半径必须为正");

        if (!(minimumFarCm > 0f))
            throw new System.ArgumentOutOfRangeException(nameof(minimumFarCm), minimumFarCm, "最小远平面必须为正");

        return MathF.Max(outermostBandRadiusCm, minimumFarCm);
    }

    /// <summary>
    /// 近平面：≥ 2× 体素边长，且不低于调用方给的下限。
    /// <para><paramref name="nearFloorCm"/> <b>无默认值</b>：其真实单源是 <c>WorldUnits.CameraNearCm</c>，
    /// 由调用方传入；本层不得用兜底常量把「谁提供单源」重新模糊掉。</para>
    /// </summary>
    public static float NearForVoxel(float voxelSizeCm, float nearFloorCm)
    {
        if (!(voxelSizeCm > 0f))
            throw new System.ArgumentOutOfRangeException(nameof(voxelSizeCm), voxelSizeCm, "体素边长必须为正");

        if (!(nearFloorCm > 0f))
            throw new System.ArgumentOutOfRangeException(nameof(nearFloorCm), nearFloorCm, "近平面下限必须为正");

        return MathF.Max(2f * voxelSizeCm, nearFloorCm);
    }

    /// <summary>深度清除值：反向 Z 清 0（最远），正向 Z 清 1。</summary>
    public static float DepthClearValue(DepthConvention convention) => convention switch
    {
        DepthConvention.ZeroToOneReverseZ => 0f,
        DepthConvention.ZeroToOneForwardZ => 1f,
        _ => throw new System.ArgumentOutOfRangeException(nameof(convention), convention, "未知深度约定"),
    };

    /// <summary>深度比较函数：反向 Z 用 <c>GreaterEqual</c>，正向 Z 用 <c>LessEqual</c>。</summary>
    public static DepthTest DepthComparison(DepthConvention convention) => convention switch
    {
        DepthConvention.ZeroToOneReverseZ => DepthTest.GreaterEqual,
        DepthConvention.ZeroToOneForwardZ => DepthTest.LessEqual,
        _ => throw new System.ArgumentOutOfRangeException(nameof(convention), convention, "未知深度约定"),
    };
}
