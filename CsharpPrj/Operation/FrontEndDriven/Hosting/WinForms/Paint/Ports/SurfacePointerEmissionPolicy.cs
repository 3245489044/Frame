#nullable enable

namespace FrontEndDriven.WinForms.Paint.Ports;

/// <summary>
/// 指针通知节流策略（**唯一定义处**）。
/// <para>背景：活动期（拖拽/飞行）里 <c>CarrierActivityClock</c> 在跑，旧口径是「整段不发」
/// （<c>WinFormsPointerSource.NotifyChanged</c> 第一行直接 return）——指针光斑因此冻在原地，
/// 直到活动结束的下一拍才跳过去。这不是节流，是断链。</para>
/// <para>新口径：活动期**照发**，但按固定节拍发。<see cref="DragIntervalMs"/> = 50ms（20Hz）的取值依据：
/// ① 明显高于指针合并窗 16ms（否则等于没节流）；② 低于活动时钟 16ms 的 tick 率（不必逐 tick 发）；
/// ③ 刷新层单飞 + 尾随合并已保证「一次合成周期最多交付一个指针位置」，
/// 所以节流只削减 UI 线程上的发布次数，不会把合成次数抬高到与消息同频。</para>
/// <para>活动结束（<c>IsActive=false</c>）⇒ 基线归零，下一次活动期的第一条位移立即放行（不冻在旧位置）。</para>
/// <para>线程：只在 UI 线程（消息过滤器 / 拖拽会话）读写，故不设锁。</para>
/// </summary>
internal static class SurfacePointerEmissionPolicy
{
    /// <summary>活动期通知节拍（毫秒）：同一活动期内两次通知的最小间隔。</summary>
    internal const int DragIntervalMs = 50;

    private static long _lastActiveNotifyMs;

    /// <summary>
    /// 本拍是否允许发出指针通知。
    /// </summary>
    /// <param name="nowMs">当前时刻（<see cref="System.Environment.TickCount64"/>）。</param>
    /// <param name="activityActive">是否处于活动期（拖拽/飞行）。</param>
    /// <param name="force">结构性事件（按下/抬起/离开窗口/强制结束拖拽）⇒ 不受节拍限制，并重置基线。</param>
    /// <returns>true = 允许通知。</returns>
    internal static bool Allows(long nowMs, bool activityActive, bool force)
    {
        if (!activityActive)
        {
            // 活动期结束：基线归零，下一次活动期的首条位移立即放行。
            _lastActiveNotifyMs = 0;
            return true;
        }

        if (force)
        {
            _lastActiveNotifyMs = nowMs;
            return true;
        }

        if (_lastActiveNotifyMs != 0 && nowMs - _lastActiveNotifyMs < DragIntervalMs) return false;
        _lastActiveNotifyMs = nowMs;
        return true;
    }
}
