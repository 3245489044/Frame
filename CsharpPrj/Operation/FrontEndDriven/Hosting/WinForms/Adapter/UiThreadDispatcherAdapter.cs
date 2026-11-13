
using System;
using System.Windows.Forms;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.Utils;
using TConfig.Abstractions;

namespace FrontEndDriven.WinForms.Adapter;

/// <summary>
/// <see cref="IUiThreadDispatcher"/> 的宿主适配：同步封送统一走 <see cref="UiThreadHelper"/> 的写回上界（10s）。
/// <para>放弃 ⇒ 抛 <see cref="TimeoutException"/>（不再沿用 UiDispatcherCore 的无界重载，避免 UI 失活时调用线程永挂）。</para>
/// </summary>
public sealed class UiThreadDispatcherAdapter : IUiThreadDispatcher
{
    public TResult DispatchIfNeeded<TResult>(object target, Func<TResult> func)
        => UiThreadHelper.DispatchIfNeeded(target, func);

    public void DispatchIfNeeded(object target, Action action)
        => UiThreadHelper.DispatchIfNeeded(target, action);

    public Form? GetTargetForm()
        => UiThreadHelper.GetTargetForm();
}

/// <summary>
/// T2·编排框架的 UI 交付适配：<see cref="Modules.Threading.IThreadDispatcher"/> → <see cref="IUIDispatcher"/>。
/// <para>本类与 <see cref="UiThreadDispatcherAdapter"/> 是两个不同契约（前者是编排车道的 Post 面，后者是控件封送面），
/// 不能互相转换：类型转换不会实现缺失的接口方法。</para>
/// </summary>
internal sealed class WorkLaneUiDispatcher : Modules.Threading.IThreadDispatcher
{
    private readonly Func<IUIDispatcher?> _resolver;

    /// <param name="resolver">UI 调度器解析（装配期可能晚于本适配器构造，故延迟到调用期解析）。</param>
    internal WorkLaneUiDispatcher(Func<IUIDispatcher?> resolver)
        => _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    public void Post(Action delivery)
    {
        if (delivery is null) throw new ArgumentNullException(nameof(delivery));

        var ui = _resolver();
        // 宿主不可投递 ⇒ 抛出：UiWorkLane 据此把工作项收敛为 Rejected（静默丢弃会让等待者永挂）。
        if (ui is null || !ui.TryPost(delivery))
            throw new InvalidOperationException("IUIDispatcher 不可用（未注册或宿主窗口已关闭），UI 车道无法封送。");
    }
}
