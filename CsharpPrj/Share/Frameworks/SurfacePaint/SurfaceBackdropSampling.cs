#nullable enable

using System.Drawing;
using Modules.Frameworks.SurfaceFrame;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace Share.SurfacePaint;

/// <summary>
/// 背板来源「可采样」的唯一判据（E1/E2 收口）：可用 ∧ 载荷是可读位图 ∧ 尺寸有效。
/// <para>为什么放在 SurfacePaint 而不是 FramePlan：判据需要载体类型 <see cref="Image"/>，
/// 而 <c>FramePlan\</c> 目录禁止引用 System.Drawing（<c>FrameCarrierLeak</c> 门禁）。
/// 计划侧只读 <see cref="SurfaceBackdropPlanFact"/>，不再自行判断。</para>
/// <para>判据是**按载体**的：CPU 必须拿到位图（裁片/窗口图），引擎桥可按帧源自身口径采样
/// （分层视图不是 <see cref="Image"/> 也能采）。因此能力集对所有载体都是「能兑现哪些算子」，
/// 来源有无只由本类回答，二者不再互相冒充。</para>
/// </summary>
public static class SurfaceBackdropSampling
{
    /// <summary>CPU 口径：必须可直接读出像素。</summary>
    /// <param name="backdrop">背板来源（可空）。</param>
    public static bool IsSampled(SurfaceTextureFrame? backdrop)
        => backdrop is { Available: true, Content: Image image } && image.Width > 0 && image.Height > 0;

    /// <summary>按后端类别回答「本面是否可采样」（唯一分派点）。</summary>
    /// <param name="backdrop">背板来源（可空）。</param>
    /// <param name="kind">出像素的后端（引擎桥与 CPU 的采样能力不同）。</param>
    public static bool IsSampledFor(SurfaceTextureFrame? backdrop, SurfaceBackendKind kind)
        => kind == SurfaceBackendKind.Engine
            ? backdrop is { Available: true }
            : IsSampled(backdrop);
}
