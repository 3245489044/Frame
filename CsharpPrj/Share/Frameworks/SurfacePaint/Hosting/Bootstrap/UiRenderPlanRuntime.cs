#nullable enable

using System;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 进程内**唯一**渲染计划载体（声明 × 宿主事实的裁决结果）。
/// <para>为什么需要：计划此前只在 <see cref="UiPipelineBootstrap"/> 内翻译成四道闸后即丢，
/// 于是「本窗口申请 composed 还是 legacy」在宿主、会话、心跳三处各读一份（DUP-2 / U-7）。
/// 本类把该事实收口为一个只读载体：写入点唯一，读取方只读结果。</para>
/// <para>写入语义与 <c>SurfaceCompositionRoot.ConfigureIfUnset</c> 对齐：首个成功解析即定稿，
/// 后续解析不覆盖（避免「计划已换、四道闸未换」的两个事实）。</para>
/// </summary>
public static class UiRenderPlanRuntime
{
    private static readonly object Gate = new();

    private static UiRenderPlan _current = UiRenderPlan.Empty;
    private static bool _published;

    /// <summary>当前计划（未装载声明 ⇒ <see cref="UiRenderPlan.Empty"/>，其 <c>IsComposed</c> 恒 false）。</summary>
    public static UiRenderPlan Current => Volatile.Read(ref _current);

    /// <summary>是否已发布过计划（false ⇒ 任何非 Legacy 判断都无依据）。</summary>
    public static bool IsPublished
    {
        get { lock (Gate) return _published; }
    }

    /// <summary>
    /// 发布计划（**唯一写入 API**，调用方只能是 <see cref="UiPipelineBootstrap"/>）。
    /// </summary>
    /// <param name="plan">已裁决的计划（null ⇒ 抛）。</param>
    /// <returns>本次是否真的写入（已发布过 ⇒ false，原计划保持不变）。</returns>
    internal static bool Publish(UiRenderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (Gate)
        {
            if (_published) return false;
            Volatile.Write(ref _current, plan);
            _published = true;
            return true;
        }
    }
}
