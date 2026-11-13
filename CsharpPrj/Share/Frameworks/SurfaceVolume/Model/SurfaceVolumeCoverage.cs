namespace Share.SurfaceVolume.Model;

/// <summary>
/// 覆盖（候选枚举）：某 DIP 点被哪些体积<b>几何</b>覆盖。
/// <para>口径 = 外接矩形含边界，<b>不扣圆角、不看厚薄与消光</b>（保守：多收不丢）。
/// <b>恒等元（零厚/σ=0）也算覆盖</b>——D=0 档依赖「有卡即有候选」，已烘卡面才能作为该 tile 的结果。</para>
/// <para>与 <see cref="SurfaceVolumeVisibility"/> 是两个事实：覆盖回答「这里有没有卡」，
/// 贡献回答「谁参与合成」。禁把两者合并成一条谓词。</para>
/// </summary>
public static class SurfaceVolumeCoverage
{
    /// <summary>该点是否落在体积的外接矩形内（含边界）。</summary>
    public static bool IsCovered(in SurfaceVolume volume, float xDip, float yDip)
        => volume.ContainsDip(xDip, yDip);
}
