using System;
using System.Collections.Generic;
using Share.SurfaceVolume.Model;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Assembly;

/// <summary>未声明字段导致的「不产体积」原因（Unknown 出口，必须可见）。</summary>
public enum SurfaceVolumeGapReason
{
    /// <summary>近端深度未声明。</summary>
    DepthUndeclared = 0,

    /// <summary>厚度未声明。</summary>
    ThicknessUndeclared = 1,

    /// <summary>透射率未声明（σ 不可得）。</summary>
    TransmittanceUndeclared = 2,

    /// <summary>折射率未声明。</summary>
    IorUndeclared = 3,

    /// <summary>吸收色未声明。</summary>
    AbsorbColorUndeclared = 4,
}

/// <summary>一条「未产体积」的结构事实（归因 + 原因，非日志文本）。</summary>
/// <param name="CardKey">卡键。</param>
/// <param name="LayerName">层名。</param>
/// <param name="MaterialName">材质名。</param>
/// <param name="Reason">未声明原因。</param>
public readonly record struct SurfaceVolumeGap(
    string CardKey, string LayerName, string MaterialName, SurfaceVolumeGapReason Reason);

/// <summary>
/// 装配结果：体积序列 + 未声明出口（Known=体积（含零厚恒等元） / Unknown=Gaps）。
/// <para>两层集合的并集 = 输入层数；禁把任意一层静默吞掉。</para>
/// </summary>
public sealed record SurfaceVolumeAssembly
{
    /// <summary>产出的体积（未排序；序归模型层 <c>SurfaceVolumeVisibility.CompareOrder</c>，分块归 <see cref="SurfaceVolumeChunker"/>）。</summary>
    public IReadOnlyList<VolumeModel> Volumes { get; init; } = Array.Empty<VolumeModel>();

    /// <summary>
    /// 与 <see cref="Volumes"/> 逐项对齐的**声明吸收色**（sRGB 8 位 ARGB）。
    /// <para>线性解码只在消费者（内核）发生一次：本值原样过线，禁由 <see cref="VolumeModel.Tint"/> 反编码回来。</para>
    /// </summary>
    public IReadOnlyList<int> DeclaredTintArgb { get; init; } = Array.Empty<int>();

    /// <summary>因未声明而不产体积的层（Unknown，必须可见）。</summary>
    public IReadOnlyList<SurfaceVolumeGap> Gaps { get; init; } = Array.Empty<SurfaceVolumeGap>();
}

/// <summary>
/// 运行时规格 → 体积序列（装配；零求值）。
/// <para>唯一取值口径：厚度 = 声明厚度 × <see cref="SurfaceVolumeAssemblyParameters.DepthUnitDip"/> × 斜视折算；
/// 远端 = 近端 + 厚度（不写第二个厚度真值）；σ 与染色经 <see cref="ISurfaceVolumeOpticsPort"/> 由内核换算。</para>
/// </summary>
public static class SurfaceVolumeAssembler
{
    /// <summary>装配（非法声明值 ⇒ 抛；未声明 ⇒ Gap；显式零厚度 ⇒ 恒等元体积，远端 = 近端）。</summary>
    /// <param name="layers">运行时层规格投影。</param>
    /// <param name="parameters">坐标系参数。</param>
    /// <param name="optics">内核拥有的光学换算。</param>
    public static SurfaceVolumeAssembly Assemble(
        IReadOnlyList<SurfaceVolumeLayerInput> layers,
        in SurfaceVolumeAssemblyParameters parameters,
        ISurfaceVolumeOpticsPort optics)
    {
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(optics);
        parameters.Validate("SurfaceVolumeAssembler.Assemble");

        var volumes = new List<VolumeModel>(layers.Count);
        var declaredTintArgb = new List<int>(layers.Count);
        var gaps = new List<SurfaceVolumeGap>();

        for (var i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer is null)
                throw new ArgumentException($"SurfaceVolumeAssembler.Assemble: 第 {i} 项为 null", nameof(layers));

            if (!layer.NearDepthDip.TryGet(out var nearDepthDip))
            {
                gaps.Add(Gap(layer, SurfaceVolumeGapReason.DepthUndeclared));
                continue;
            }

            if (!layer.ThicknessUnits.TryGet(out var thicknessUnits))
            {
                gaps.Add(Gap(layer, SurfaceVolumeGapReason.ThicknessUndeclared));
                continue;
            }

            if (!float.IsFinite(thicknessUnits) || thicknessUnits < 0f)
                throw new ArgumentException(
                    $"SurfaceVolumeAssembler.Assemble: {layer.CardKey}/{layer.LayerName} 厚度非法（{thicknessUnits}）");

            // 显式 0 = 零厚薄片：照产恒等元（远端 = 近端，模型层已允许 Far == Near）。
            // D=0 档「有卡即有候选」依赖它进候选集；它不是「没有体积」，也不是「未声明」。

            if (!layer.TransmittancePerUnit.TryGet(out var transmittance))
            {
                gaps.Add(Gap(layer, SurfaceVolumeGapReason.TransmittanceUndeclared));
                continue;
            }

            if (!layer.Ior.TryGet(out var ior))
            {
                gaps.Add(Gap(layer, SurfaceVolumeGapReason.IorUndeclared));
                continue;
            }

            if (!layer.AbsorbColorArgb.TryGet(out var absorbArgb))
            {
                gaps.Add(Gap(layer, SurfaceVolumeGapReason.AbsorbColorUndeclared));
                continue;
            }

            var thicknessDip = thicknessUnits * parameters.DepthUnitDip * parameters.ObliqueScale;
            var volume = new VolumeModel
            {
                MinXDip = layer.MinXDip,
                MinYDip = layer.MinYDip,
                MaxXDip = layer.MaxXDip,
                MaxYDip = layer.MaxYDip,
                CornerRadiusDip = layer.CornerRadiusDip,
                ThicknessDip = thicknessDip,
                NearDepthDip = nearDepthDip,
                // 远端不是独立真值：唯一程长真值是 ThicknessDip（模型层契约）。
                FarDepthDip = nearDepthDip + thicknessDip,
                // τ 以「厚度单位」计 ⇒ 1/DIP 需除以单位长度；−ln τ 由内核端口给出。
                SigmaPerDip = optics.ExtinctionPerUnit(transmittance) / parameters.DepthUnitDip,
                Ior = ior,
                Tint = optics.DecodeAbsorbColor(absorbArgb),
                OrderedRank = layer.OrderedRank,
                FaceId = layer.FaceId,
            };

            volume.Validate("SurfaceVolumeAssembler.Assemble");
            volumes.Add(volume);
            declaredTintArgb.Add(absorbArgb);
        }

        return new SurfaceVolumeAssembly
        {
            Volumes = volumes,
            DeclaredTintArgb = declaredTintArgb,
            Gaps = gaps,
        };
    }

    private static SurfaceVolumeGap Gap(SurfaceVolumeLayerInput layer, SurfaceVolumeGapReason reason)
        => new(layer.CardKey, layer.LayerName, layer.MaterialName, reason);
}
