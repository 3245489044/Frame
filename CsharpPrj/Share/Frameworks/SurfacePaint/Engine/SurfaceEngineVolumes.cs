#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Assembly;
using Share.SurfaceVolume.Model;
using UiBackend;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfacePaint.Engine;

/// <summary>单卡装配产物：模型体积 + 与之一一对应的声明吸收色（sRGB ARGB，原样过线）。</summary>
internal readonly record struct CollectedVolumes(VolumeModel[] Volumes, int[] TintArgb);

/// <summary>
/// 卡面体积的生产与挂载：运行时层规格（<c>depth/thickness</c>）× 玻璃体积光学（<see cref="SurfaceGlassSpec.Optics"/>）
/// → <see cref="EngineSurfaceVolume"/> 序列 → <see cref="SurfaceEngineFramePump.WithVolumes"/>（唯一挂载点）。
/// <para><b>空体积不是错误</b>：没有 <c>thickness &gt; 0</c> 的层（或声明的光学字段不全）⇒ 返回 null，
/// 作业原样返回、不写旁带、不记降级（旧帧语义逐位不变）。</para>
/// <para><b>单位</b>：1 声明深度单位 = 1 DIP —— 声明侧已定口径（<c>appearance.ushar</c>：
/// 「1 个 depth/thickness 单位 = 1 DIP … 无换算系数」），故无 cm/DIP 桥；σ 因此直接是 1/DIP。</para>
/// </summary>
internal static class SurfaceEngineVolumes
{
    /// <summary>
    /// 声明深度单位 → DIP：按声明口径恒为 1（唯一依据见类型注释；改口径须同步声明注释与 τ 反解表）。
    /// </summary>
    private const float DepthUnitDip = 1f;

    /// <summary>
    /// 产体积并挂到作业上（内联装配；无法装配的层不进旁带，也不阻断帧）。
    /// </summary>
    /// <param name="job">帧泵已构建的作业（null 原样返回）。</param>
    /// <param name="request">卡片合成请求（几何/事实的唯一来源）。</param>
    /// <param name="material">已解析材质（层栈来源）。</param>
    public static SurfaceFrameJob? Attach(
        SurfaceFrameJob? job, SurfaceBackendRequest request, ResolvedMaterial material)
    {
        if (job is null) return null;

        // 开关只读组合根（唯一来源；本工程不存第二份 flag）。两次判定是两个独立事实：
        // ①ProduceVolumes=产体积 ②WriteSideband=写旁带（产了也可先不写，调试用；WriteSideband 蕴含 ProduceVolumes）。
        var mode = SurfaceCompositionRoot.Mode;
        if (!mode.ProduceVolumes) return job;

        // 旁带不承载 FaceId（EngineSurfaceVolume 只有 ItemIndex）：这里的 0 只是入参占位，不进带、不参与排序/配对。
        // 整窗表的 FaceId 由整窗组合点按卡赋稠密号（同一 Collect、不同用途），两边本来就不是同一个号。
        var collected = Collect(request, material, faceId: 0);
        if (!mode.WriteSideband) return job;

        // 前提：含厚层的卡（panel_frost / glass_blur，声明厚度 18 DIP）必然 collected ≥ 1。
        // 有厚层声明却 0 条 = 产侧 bug：**不写带**（缺段），交给 volume-band-missing 闸整帧拒绝；
        // 只有「没有任何厚层声明」才是合法空集，此时写 count=0 的带（带在 ≠ 没写）。
        if (collected.Volumes.Length == 0 && DeclaresThickness(material)) return job;

        return SurfaceEngineFramePump.WithVolumes(job, ToWire(collected));
    }

    /// <summary>本卡是否声明了正厚度层（与 <see cref="Collect"/> 同一解析源）。</summary>
    private static bool DeclaresThickness(ResolvedMaterial material)
    {
        var layerSet = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        for (var i = 0; i < layerSet.Specs.Count; i++)
        {
            if (layerSet.Specs[i].Thickness is > 0f) return true;
        }

        return false;
    }

    /// <summary>
    /// 逐层装配（产体积；未声明 ≠ 0，缺一即不产）。<paramref name="faceId"/> 是本卡在同一代次内的稠密面号，
    /// 带旁带不需要它（带内无该字段），但整窗表靠它把像素对回卡，必须由整窗组合点赋号。
    /// </summary>
    internal static CollectedVolumes Collect(
        SurfaceBackendRequest request, ResolvedMaterial material, int faceId)
    {
        var layerSet = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        if (layerSet.Specs.Count == 0)
            return new CollectedVolumes(Array.Empty<VolumeModel>(), Array.Empty<int>());

        var optics = request.Facts?.Glass.Spec?.Optics ?? SurfaceGlassOptics.None;
        var bounds = request.Card.BoundsDip;

        var inputs = new List<SurfaceVolumeLayerInput>(layerSet.Specs.Count);
        for (var i = 0; i < layerSet.Specs.Count; i++)
        {
            var spec = layerSet.Specs[i];
            inputs.Add(new SurfaceVolumeLayerInput
            {
                CardKey = request.Card.Key,
                LayerName = spec.Role,
                MaterialName = material.MaterialId,
                MinXDip = bounds.Left,
                MinYDip = bounds.Top,
                MaxXDip = bounds.Right,
                MaxYDip = bounds.Bottom,
                CornerRadiusDip = spec.CornerRadius(layerSet.MaterialRadius),
                // 声明序秩 = 层栈下标（同深度并列的末位裁决，不是第二套 z）。
                OrderedRank = i,
                FaceId = faceId,
                NearDepthDip = Declare(spec.Depth),
                ThicknessUnits = Declare(spec.Thickness),
                TransmittancePerUnit = Declare(optics.TransmittancePerDepthUnit),
                Ior = Declare(optics.Ior),
                AbsorbColorArgb = Declare(optics.AbsorbColorArgb),
            });
        }

        var assembly = SurfaceVolumeAssembler.Assemble(
            inputs, new SurfaceVolumeAssemblyParameters(DepthUnitDip), OpticsPort.Instance);
        if (assembly.Volumes.Count == 0)
            return new CollectedVolumes(Array.Empty<VolumeModel>(), Array.Empty<int>());

        var volumes = new VolumeModel[assembly.Volumes.Count];
        var tintArgb = new int[assembly.Volumes.Count];
        for (var i = 0; i < volumes.Length; i++)
        {
            volumes[i] = assembly.Volumes[i];
            tintArgb[i] = assembly.DeclaredTintArgb[i];
        }

        return new CollectedVolumes(volumes, tintArgb);
    }

    /// <summary>
    /// 模型体积 → 旁带体积。<b>零程长恒等元不进旁带</b>：内核 <c>PenetrationVolume</c> 要求 <c>Far &gt; Near</c>，
    /// 而零厚薄片（<c>Far == Near</c>）按定义不贡献任何像素；它们在整窗表里照常是候选（FaceId 可对回卡）。
    /// </summary>
    private static EngineSurfaceVolume[] ToWire(CollectedVolumes collected)
    {
        if (collected.Volumes.Length == 0) return Array.Empty<EngineSurfaceVolume>();

        var volumes = new List<EngineSurfaceVolume>(collected.Volumes.Length);
        for (var i = 0; i < collected.Volumes.Length; i++)
        {
            var volume = collected.Volumes[i];
            if (!(volume.FarDepthDip > volume.NearDepthDip)) continue;

            volumes.Add(new EngineSurfaceVolume
            {
                // 归属 = 层在栈里的下标（本卡内第几个绘制项）。
                ItemIndex = volume.OrderedRank,
                MinXDip = volume.MinXDip,
                MinYDip = volume.MinYDip,
                MaxXDip = volume.MaxXDip,
                MaxYDip = volume.MaxYDip,
                NearDepthDip = volume.NearDepthDip,
                FarDepthDip = volume.FarDepthDip,
                ThicknessDip = volume.ThicknessDip,
                CornerRadiusDip = volume.CornerRadiusDip,
                SigmaPerDip = volume.SigmaPerDip,
                Ior = volume.Ior,
                // 声明色原样过线：线性化只在 Host（内核唯一入口）做一次。
                TintArgb = collected.TintArgb[i],
            });
        }

        return volumes.ToArray();
    }

    /// <summary>可空声明 → 三态（null = 未声明，不补 0）。</summary>
    private static Declared<T> Declare<T>(T? value) where T : struct
        => value is { } known ? Declared<T>.Of(known) : Declared<T>.Undeclared;

    /// <summary>
    /// 内核拥有的光学换算的**唯一 Frame 侧实现**（σ=−lnτ、sRGB→线性）：
    /// 跨程序集不可反引 <c>GameEditor.Surface.SurfaceGlassContract</c> / <c>LinearColor</c>，
    /// 公式与值域口径必须与内核两处同步；本类只被 <see cref="Collect"/> 使用，禁再写第二份。
    /// </summary>
    private sealed class OpticsPort : ISurfaceVolumeOpticsPort
    {
        /// <summary>无状态单例。</summary>
        public static readonly OpticsPort Instance = new();

        /// <inheritdoc />
        public float ExtinctionPerUnit(float transmittancePerUnit)
        {
            if (!float.IsFinite(transmittancePerUnit) || transmittancePerUnit <= 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(transmittancePerUnit),
                    $"单位深度透射率必须为有限正数（{transmittancePerUnit}）");
            }

            return transmittancePerUnit >= 1f ? 0f : -MathF.Log(transmittancePerUnit);
        }

        /// <inheritdoc />
        public SurfaceVolumeTint DecodeAbsorbColor(int argb)
            => new(
                SrgbToLinear((argb >> 16) & 0xFF),
                SrgbToLinear((argb >> 8) & 0xFF),
                SrgbToLinear(argb & 0xFF));

        /// <summary>单通道 sRGB → 线性（IEC 61966-2-1 分段式，与内核 <c>LinearColor.SrgbToLinear</c> 同式）。</summary>
        private static float SrgbToLinear(int channel)
        {
            var v = channel / 255f;
            return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        }
    }
}
