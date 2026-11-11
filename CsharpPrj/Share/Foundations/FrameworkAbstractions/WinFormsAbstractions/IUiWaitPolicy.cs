#nullable enable

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FrameworkAbstractions.WinFormsAbstractions;

/// <summary>
/// UI 线程等待策略（唯一契约，2026-11-11 A 线）。
/// <para><b>规则</b>：UI 线程禁止同步等待未完成 <see cref="Task"/>；已完成（含成功/失败/取消）可直接取值，
/// 异常按原样回抛。非 UI 线程允许同步等待（同步 API 的既有语义不变）。</para>
/// <para><b>判据</b>：违反规则必须可执行地失败——Warning + 调试断言 + <see cref="InvalidOperationException"/>，
/// 不允许「只写注释 / 只记日志后继续阻塞」。</para>
/// </summary>
public interface IUiWaitPolicy
{
    /// <summary>当前是否处于 WinForms UI 线程（<see cref="SynchronizationContext"/> 为 <see cref="WindowsFormsSynchronizationContext"/>）。</summary>
    bool IsUiThread { get; }

    /// <summary>
    /// 读取任务结果：已完成直接取值；未完成且处于 UI 线程 → 记录 Warning、挂调试器时断言、抛
    /// <see cref="InvalidOperationException"/>；未完成且非 UI 线程 → 同步等待。
    /// </summary>
    T GetResult<T>(Task<T> task, string caller);

    /// <summary>无返回值版本，语义同 <see cref="GetResult{T}(Task{T}, string)"/>。</summary>
    void GetResult(Task task, string caller);
}

/// <summary>WinForms 实现：UI 线程判定 + 违约可见化。注册为单例即可跨模块共享同一判据。</summary>
public sealed class WinFormsUiWaitPolicy : IUiWaitPolicy
{
    public static readonly WinFormsUiWaitPolicy Instance = new();

    public bool IsUiThread =>
        SynchronizationContext.Current is WindowsFormsSynchronizationContext;

    public T GetResult<T>(Task<T> task, string caller)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.IsCompleted)
            return task.GetAwaiter().GetResult();

        if (IsUiThread)
            throw Violation(caller, task);

        return task.GetAwaiter().GetResult();
    }

    public void GetResult(Task task, string caller)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
            return;
        }

        if (IsUiThread)
            throw Violation(caller, task);

        task.GetAwaiter().GetResult();
    }

    private static InvalidOperationException Violation(string caller, Task task)
    {
        var message =
            $"UI 线程禁止同步等待未完成 Task（caller={caller}, status={task.Status}）。" +
            "请改走 async 入口，或用 IUIDispatcher.Post 让出消息循环。";

        Trace.TraceWarning(message);

        // 断言只在挂调试器时触发（避免 CI/测试进程弹断言框挂死）；生产留 Warning + 异常证据。
        if (Debugger.IsAttached)
            Debug.Fail(message);

        return new InvalidOperationException(message);
    }
}
