#nullable enable

using System;
using Strategy.SurfaceHosting.Posting;

namespace Strategy.SurfaceHosting.Carrier;

/// <summary>
/// 载体目标端口（L1 → L2 的唯一通道）：存活检查、线程亲和、投递、空闲钩子、唤醒事件。
/// <para>L1 不出现 <c>System.Windows.Forms</c>/<c>Control</c>/<c>Form</c>/<c>Application</c>；
/// 窗口能力全部经本端口注入（<c>AX.LayerLeak</c> 的结构性防线）。</para>
/// </summary>
/// <typeparam name="TTarget">目标载体类型（L2 实例化为窗体）。</typeparam>
public interface ICarrierTargetPort<in TTarget> where TTarget : class
{
    /// <summary>目标是否仍可用（已释放/正在释放 ⇒ false）。</summary>
    bool IsAlive(TTarget target);

    /// <summary>当前线程是否是目标所属的 UI 线程。</summary>
    bool IsOnUiThread(TTarget target);

    /// <summary>异步投递（失败必须给原因码）。</summary>
    PostResult Post(TTarget target, Action action, string reason);

    /// <summary>挂空闲钩子（幂等）。</summary>
    void HookIdle(Action callback);

    /// <summary>摘空闲钩子（幂等）。</summary>
    void UnhookIdle(Action callback);

    /// <summary>订阅唤醒事件（几何/尺寸/DPI 变化）。</summary>
    void SubscribeWakeup(TTarget target, Action callback);

    /// <summary>退订唤醒事件（与 <see cref="SubscribeWakeup"/> 成对，Detach 必须清零）。</summary>
    void UnsubscribeWakeup(TTarget target, Action callback);
}
