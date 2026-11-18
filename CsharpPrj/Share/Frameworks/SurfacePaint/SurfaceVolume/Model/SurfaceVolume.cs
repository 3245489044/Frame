using System;

namespace Share.SurfaceVolume.Model;

/// <summary>
/// 体积染色（线性光）：<b>只承载已解码值</b>。
/// sRGB↔线性的唯一换算在穿透内核（<c>GameEditor.VirtualMatrix.Contracts.LinearColor</c>），本层不解码不编码。
/// </summary>
public readonly record struct SurfaceVolumeTint(float LinearR, float LinearG, float LinearB)
{
    /// <summary>无染色（纯吸收）。</summary>
    public static readonly SurfaceVolumeTint Black = new(0f, 0f, 0f);

    /// <summary>三分量均为有限值。</summary>
    public bool IsFinite => float.IsFinite(LinearR) && float.IsFinite(LinearG) && float.IsFinite(LinearB);
}

/// <summary>体积通行策略（装配期按声明写入，求值层只读）：层叠 = 复用已烘卡面；穿透 = 必须真求值。</summary>
public enum SurfaceVolumePolicy
{
    /// <summary>层叠：不参与光学积分，像素来自已烘卡面。</summary>
    Stack = 0,

    /// <summary>穿透：贡献透明/折射，像素必须由求值端口产出。</summary>
    Penetrate = 1,
}

/// <summary>
/// 屏幕空间的一块介质体积（模型层数据，无求值）。
/// <para><b>单位域显式</b>：几何/板厚/深度一律 DIP，<see cref="SigmaPerDip"/> 为 1/DIP，
/// <see cref="Ior"/> 无量纲，<see cref="Tint"/> 为线性光。本类型不做 cm↔DIP 换算。</para>
/// <para>字段与内核 <c>PenetrationVolume</c> 一一对应；Frame 不引用内核，映射由同时引用两者的装配方完成。
/// <see cref="FarDepthDip"/> 不得用作「第二个厚度真值」——程长真值只有一个：<see cref="ThicknessDip"/>（沿视线折算后）。</para>
/// </summary>
public readonly record struct SurfaceVolume
{
    /// <summary>屏幕矩形左界（DIP，含边界）。</summary>
    public float MinXDip { get; init; }

    /// <summary>屏幕矩形上界（DIP，含边界）。</summary>
    public float MinYDip { get; init; }

    /// <summary>屏幕矩形右界（DIP，含边界）。</summary>
    public float MaxXDip { get; init; }

    /// <summary>屏幕矩形下界（DIP，含边界）。</summary>
    public float MaxYDip { get; init; }

    /// <summary>圆角半径（DIP；≤0 = 直角，板厚不随边距变化）。</summary>
    public float CornerRadiusDip { get; init; }

    /// <summary>沿视线的板厚（DIP；0 = 零厚度薄片，不参与积分）。斜视的 1/cosθ 由装配方折算进本字段。</summary>
    public float ThicknessDip { get; init; }

    /// <summary>沿视线近端深度（DIP，值小）。</summary>
    public float NearDepthDip { get; init; }

    /// <summary>沿视线远端深度（DIP；≥ <see cref="NearDepthDip"/>，相等即零程长，仅恒等元允许）。</summary>
    public float FarDepthDip { get; init; }

    /// <summary>消光系数（1/DIP；0 = 全透，常由声明透射率换算 σ=−ln τ）。</summary>
    public float SigmaPerDip { get; init; }

    /// <summary>折射率（无量纲；1 = 空气）。不参与消光。</summary>
    public float Ior { get; init; }

    /// <summary>介质色（线性光）：被吸收后的染色，不是面漆色。</summary>
    public SurfaceVolumeTint Tint { get; init; }

    /// <summary>本卡模糊 σ（DIP；0 = 未声明，按全局深度系数推导）。与消光正交。</summary>
    public float BlurSigmaDip { get; init; }

    /// <summary>色散强度（无量纲 0..1；0 = 无色散）。</summary>
    public float DispersionStrength { get; init; }

    /// <summary>声明序秩（无量纲，来自 OrderedKeys 下标）：仅作同深度并列时的末位裁决，不是第二套 z 真值。</summary>
    public int OrderedRank { get; init; }

    /// <summary>
    /// 体积标识（无单位）：由 <c>SurfaceVolumeTable.Build</c> <b>盖章</b>为全局下标（输出，不是输入）。
    /// 只在代次内有效——表一变即失效；持久身份是 <c>(Signature, VolumeId)</c> 二元组，且不得进签名。
    /// </summary>
    public int VolumeId { get; init; }

    /// <summary>
    /// 所属卡的内容面标识（无单位；<b>卡身份段</b>）：同一代次内稳定、与卡一一对应（0 = 未赋号）。
    /// 既是全局序第四段（<see cref="OrderedRank"/> 是卡内层秩，换卡从 0 重来），也是 D=1 复用已烘面、
    /// D≥2 取各卡内容面的键；缺本段则跨卡同层同深度无法定序。
    /// </summary>
    public int FaceId { get; init; }

    /// <summary>未赋卡号（0）：旁带等非像素路径的**显式缺省**，不是「第 0 张卡」。</summary>
    public const int UnassignedFaceId = 0;

    /// <summary>通行策略（装配期写入，求值层只读）。</summary>
    public SurfaceVolumePolicy Policy { get; init; }

    /// <summary>
    /// 恒等元：零厚或零消光。<b>覆盖候选仍须返回它</b>（D=0 档依赖「有卡即有候选」），但它不参与合成。
    /// </summary>
    public bool IsIdentity => !(ThicknessDip > 0f) || !(SigmaPerDip > 0f);

    public float WidthDip => MaxXDip - MinXDip;

    public float HeightDip => MaxYDip - MinYDip;

    public float PathLengthDip => FarDepthDip - NearDepthDip;

    /// <summary>屏幕矩形内（含边界）。覆盖判定的第一步，唯一实现。</summary>
    public bool ContainsDip(float xDip, float yDip)
        => xDip >= MinXDip && xDip <= MaxXDip && yDip >= MinYDip && yDip <= MaxYDip;

    /// <summary>结构校验（区间逆序/负消光/负板厚/ior&lt;1/退化矩形 ⇒ 抛，禁静默夹取）。</summary>
    public void Validate(string origin)
    {
        if (!(FarDepthDip >= NearDepthDip))
            throw new ArgumentException($"{origin}: 深度区间逆序（near={NearDepthDip}, far={FarDepthDip}）");
        if (!float.IsFinite(NearDepthDip) || !float.IsFinite(FarDepthDip))
            throw new ArgumentException($"{origin}: 深度必须为有限值（near={NearDepthDip}, far={FarDepthDip}）");
        // 零程长只允许恒等元（零厚薄片）；正板厚配零程长是自相矛盾的区间。
        if (FarDepthDip == NearDepthDip && ThicknessDip > 0f)
            throw new ArgumentException(
                $"{origin}: 程长为 0 却有正板厚（near={NearDepthDip}, far={FarDepthDip}, thickness={ThicknessDip}）");
        if (!(SigmaPerDip >= 0f) || !float.IsFinite(SigmaPerDip))
            throw new ArgumentException($"{origin}: 消光必须为有限非负数（{SigmaPerDip}）");
        if (!(ThicknessDip >= 0f) || !float.IsFinite(ThicknessDip))
            throw new ArgumentException($"{origin}: 板厚必须为有限非负数（{ThicknessDip}）");
        if (!(CornerRadiusDip >= 0f) || !float.IsFinite(CornerRadiusDip))
            throw new ArgumentException($"{origin}: 圆角半径必须为有限非负数（{CornerRadiusDip}）");
        if (!(Ior >= 1f) || !float.IsFinite(Ior))
            throw new ArgumentException($"{origin}: 折射率必须 ≥1（{Ior}）");
        if (!(BlurSigmaDip >= 0f) || !float.IsFinite(BlurSigmaDip))
            throw new ArgumentException($"{origin}: 模糊 σ 必须为有限非负数（{BlurSigmaDip}）");
        if (!(DispersionStrength >= 0f) || DispersionStrength > 1f || !float.IsFinite(DispersionStrength))
            throw new ArgumentException($"{origin}: 色散强度须在 [0,1]（{DispersionStrength}）");
        if (!Tint.IsFinite)
            throw new ArgumentException($"{origin}: 染色必须为有限值（{Tint.LinearR},{Tint.LinearG},{Tint.LinearB}）");
        if (!(WidthDip > 0f) || !(HeightDip > 0f))
            throw new ArgumentException($"{origin}: 矩形退化（{WidthDip}×{HeightDip}）");
    }
}
