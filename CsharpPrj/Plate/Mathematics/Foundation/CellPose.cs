using TConfig.GameMath;

namespace MathematicalAlgorithms.Foundation;

/// <summary>
/// 规划位姿：全部整数，任何世界坐标下逐位可比（键里不再有 float）。
/// <para>位置 1 cm 格；角度 1e-6 rad（≈0.000057°，1 px ≈ 2.2e-3 rad，不会吞输入）；宽高比 ×1000。</para>
/// <para>键相等 ⇒ 同一流式参数下可见集逐项相同（Plan 纯函数）。</para>
/// <para>已知边界：位置恰在 <c>x.5</c> cm 时，±0.1 cm 抖动会翻桶；这是整数化固有边界，
/// 由调用方「相对已采纳位姿超出阈值才换键」的滞回处理，不在本类型内消除。</para>
/// </summary>
public readonly record struct CellPose(
    long VoxelX, long VoxelY, long VoxelZ,
    int YawMicroRad, int PitchMicroRad, int FovMicroRad,
    int ChunkSizeCm, int AspectMilli)
{
    /// <summary>由本地坐标生成（帧原点 + 本地量化）；热路径入口。</summary>
    public static CellPose FromLocal(
        in Vec3 eyeLocalCm, float yawRad, float pitchRad, float fovRad,
        int chunkSizeCm, float aspect, in WorldFrame frame)
    {
        Validate(fovRad, chunkSizeCm, aspect);

        return new CellPose(
            frame.Origin.VoxelX + CellPoseQuantizer.QuantizeVoxel(eyeLocalCm.X),
            frame.Origin.VoxelY + CellPoseQuantizer.QuantizeVoxel(eyeLocalCm.Y),
            frame.Origin.VoxelZ + CellPoseQuantizer.QuantizeVoxel(eyeLocalCm.Z),
            CellPoseQuantizer.QuantizeMicroRad(yawRad),
            CellPoseQuantizer.QuantizeMicroRad(pitchRad),
            CellPoseQuantizer.QuantizeMicroRad(fovRad),
            chunkSizeCm,
            CellPoseQuantizer.QuantizeRatioMilli(aspect));
    }

    /// <summary>由世界坐标生成：逐轴 <c>double</c> 减原点后再量化（先降 float 会丢掉 40 km 处的厘米位）。</summary>
    public static CellPose FromPose(
        in Vec3 eyeWorldCm, float yawRad, float pitchRad, float fovRad,
        int chunkSizeCm, float aspect, in WorldFrame frame)
    {
        Validate(fovRad, chunkSizeCm, aspect);

        return new CellPose(
            frame.Origin.VoxelX + CellPoseQuantizer.QuantizeVoxel((double)eyeWorldCm.X - frame.Origin.Xcm),
            frame.Origin.VoxelY + CellPoseQuantizer.QuantizeVoxel((double)eyeWorldCm.Y - frame.Origin.Ycm),
            frame.Origin.VoxelZ + CellPoseQuantizer.QuantizeVoxel((double)eyeWorldCm.Z - frame.Origin.Zcm),
            CellPoseQuantizer.QuantizeMicroRad(yawRad),
            CellPoseQuantizer.QuantizeMicroRad(pitchRad),
            CellPoseQuantizer.QuantizeMicroRad(fovRad),
            chunkSizeCm,
            CellPoseQuantizer.QuantizeRatioMilli(aspect));
    }

    private static void Validate(float fovRad, int chunkSizeCm, float aspect)
    {
        if (!(fovRad > 0f) || !(fovRad < MathF.PI))
            throw new System.ArgumentOutOfRangeException(nameof(fovRad), fovRad, "垂直 FOV 必须落在 (0, π) rad");

        if (chunkSizeCm <= 0)
            throw new System.ArgumentOutOfRangeException(nameof(chunkSizeCm), chunkSizeCm, "分块边长必须为正");

        if (!(aspect > 0f) || !float.IsFinite(aspect))
            throw new System.ArgumentOutOfRangeException(nameof(aspect), aspect, "宽高比必须为有限正数");
    }
}

/// <summary>位姿量化口径：取整一律 <c>AwayFromZero</c>，越界显式抛（不静默饱和）。</summary>
public static class CellPoseQuantizer
{
    private const double MicroRadPerRad = 1e6;
    private const double MilliPerRatio = 1e3;

    public static long QuantizeVoxel(double cm)
    {
        if (!double.IsFinite(cm))
            throw new System.ArgumentOutOfRangeException(nameof(cm), cm, "坐标必须有限");

        double rounded = System.Math.Round(cm, System.MidpointRounding.AwayFromZero);
        if (rounded >= (double)long.MaxValue || rounded <= (double)long.MinValue)
            throw new System.ArgumentOutOfRangeException(nameof(cm), cm, "坐标超出 long 体素表示范围");

        return (long)rounded;
    }

    public static int QuantizeMicroRad(float radians)
    {
        if (!float.IsFinite(radians))
            throw new System.ArgumentOutOfRangeException(nameof(radians), radians, "角度必须有限");

        double micro = System.Math.Round((double)radians * MicroRadPerRad, System.MidpointRounding.AwayFromZero);
        if (micro > int.MaxValue || micro < int.MinValue)
            throw new System.ArgumentOutOfRangeException(nameof(radians), radians, "角度超出 ±2,147 rad 的微弧度表示范围");

        return (int)micro;
    }

    public static int QuantizeRatioMilli(float ratio)
    {
        if (!float.IsFinite(ratio))
            throw new System.ArgumentOutOfRangeException(nameof(ratio), ratio, "比例必须有限");

        double milli = System.Math.Round((double)ratio * MilliPerRatio, System.MidpointRounding.AwayFromZero);
        if (milli > int.MaxValue || milli < int.MinValue)
            throw new System.ArgumentOutOfRangeException(nameof(ratio), ratio, "比例超出千分表示范围");

        return (int)milli;
    }
}
