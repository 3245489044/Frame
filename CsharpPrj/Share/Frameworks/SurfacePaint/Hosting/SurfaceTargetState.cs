#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 载体目标状态（帧调度的可见性事实）。
/// <para>核心只消费本结构，不直接读取任何载体窗口对象；载体差异只体现为
/// <see cref="CarrierId"/> 与各字段取值，不体现为调度分支。</para>
/// <para><see cref="Occluded"/> 是可选事实：未知即 <c>null</c>，不得默认 <c>false</c>。</para>
/// </summary>
/// <param name="HandleCreated">载体句柄/宿主是否已创建。</param>
/// <param name="Visible">目标是否可见。</param>
/// <param name="Minimized">目标是否最小化（可见但不可呈现）。</param>
/// <param name="ClientWidthPx">客户区宽（像素；≤0 表示无像素）。</param>
/// <param name="ClientHeightPx">客户区高（像素；≤0 表示无像素）。</param>
/// <param name="Dpi">目标 DPI。</param>
/// <param name="Occluded">是否被遮挡（未知 ⇒ null）。</param>
/// <param name="CarrierId">载体标识（winforms/html/engine）。</param>
public readonly record struct SurfaceTargetState(
    bool HandleCreated,
    bool Visible,
    bool Minimized,
    int ClientWidthPx,
    int ClientHeightPx,
    float Dpi,
    bool? Occluded,
    string CarrierId);

/// <summary>可见性门结论（三态；未命中一律显式，不由调用方猜）。</summary>
public enum FrameVisibilityDecision
{
    /// <summary>可造拍、可提交、可上屏。</summary>
    Allow = 0,

    /// <summary>隐藏/最小化/宿主未创建：不造拍、不提交、不上屏。</summary>
    Suppress = 1,

    /// <summary>客户区为 0：没有可落笔的像素，不进入就绪超时判据。</summary>
    NoPixels = 2,
}

/// <summary>
/// 可见性门（**载体无关的纯判据**）：把 <see cref="SurfaceTargetState"/> 映射为三态结论。
/// <para>只有载体适配器读取窗口可见性与句柄状态；本类不依赖任何载体类型。</para>
/// </summary>
public static class FrameVisibilityGate
{
    /// <summary>判定一次（判据顺序固定：先挂起，再判无像素）。</summary>
    /// <param name="state">本拍目标状态。</param>
    public static FrameVisibilityDecision Evaluate(in SurfaceTargetState state)
    {
        if (!state.HandleCreated || !state.Visible || state.Minimized)
        {
            return FrameVisibilityDecision.Suppress;
        }

        if (state.ClientWidthPx <= 0 || state.ClientHeightPx <= 0)
        {
            return FrameVisibilityDecision.NoPixels;
        }

        return FrameVisibilityDecision.Allow;
    }

    /// <summary>日志/账本口径的受控码（allow / hidden / no-pixels / unknown）。</summary>
    /// <param name="decision">门结论。</param>
    public static string Code(FrameVisibilityDecision decision) => decision switch
    {
        FrameVisibilityDecision.Allow => "allow",
        FrameVisibilityDecision.Suppress => "hidden",
        FrameVisibilityDecision.NoPixels => "no-pixels",
        _ => "unknown",
    };
}
