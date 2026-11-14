#nullable enable

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 帧计划绘制算子（**唯一词表**）：执行器只认这些值，不做「材质名 → 画什么」的判断。
/// <para>载体能力不足必须在 L2 降级为可兑现的算子（如 Blur → Tint）并记原因，执行器不得自行丢弃 step。</para>
/// </summary>
public enum SurfaceDrawOp
{
    /// <summary>填充（纯色/渐变均落此处，色标在参数里）。</summary>
    Fill = 0,

    /// <summary>描边。</summary>
    Stroke = 1,

    /// <summary>内阴影。</summary>
    InnerShadow = 2,

    /// <summary>外阴影。</summary>
    OuterShadow = 3,

    /// <summary>染色叠加（无几何，作用于面矩形）。</summary>
    Tint = 4,

    /// <summary>背景模糊（依赖背板；BackdropKey 为空 ⇒ 计划阶段已降级）。</summary>
    Blur = 5,

    /// <summary>位图/纹理（背板或声明贴图；执行器按 BackdropKey 解析）。</summary>
    Image = 6,

    /// <summary>不透明覆盖（合并/兜底用；不得用来伪造缺失面的正常态）。</summary>
    Overlay = 7,
}
