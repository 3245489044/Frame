
#nullable enable

using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;
using FrontEndDriven.Finder;
using FrontEndDriven.Shared.Utils;
using Modules.Threading;

namespace FrontEndDriven.Utils
{
    [SupportedOSPlatform("windows")]
    public static class UiThreadHelper
    {
        /// <summary>
        /// 写回/值投影链的封送放弃上界（毫秒）。
        /// <para>取值依据：实测 UI 线程最长**合法**阻塞 8141ms（`UiStallProbe_stall` 单次峰值，2026-11-11 启动日志），
        /// 取 2× 告警节拍（5s）= 10s 使合法长阻塞仍能完成；而实测卡死窗口是 70s 无界等待（`UiDispatcher_dispatch_slow`
        /// 同一等待告警 14 次），10s 把"永不返回"压成可归因的放弃。告警节拍保持 5s，判据键不变。</para>
        /// </summary>
        public const int WriteBackMarshalGiveUpMs = 10_000;

        /// <summary>写回/值投影链统一使用的封送上界（唯一来源）。</summary>
        public static WaitBound WriteBackMarshalBound
            => WaitBound.Bounded("ui.writeback.marshal", WriteBackMarshalGiveUpMs, UiDispatcherCore.SyncDispatchWarnAfterMs);

        /// <summary>
        /// 在 UI 线程同步执行委托（任一线程）。
        /// 统一委托 <see cref="DispatchIfNeeded{T}"/>——与 EL-4 修复语义一致：不再使用 control.Invoke（同步阻塞死锁），
        /// 改用 BeginInvoke + TCS（超阈值只告警不截断，宿主释放才失败）；保持同步返回语义，调用方可安全地随后读取控件状态。
        /// 核心实现收敛到 <see cref="UiDispatcherCore"/>（与 WinFormsUIDispatcher.Send 同一权威，消除缺陷漂移）。
        /// </summary>
        public static void ExecuteOnUiThread(Control control, Action action)
        {
            DispatchIfNeeded(control, () => { action(); return true; });
        }

        /// <summary>在 UI 线程同步执行并返回结果（任一线程）；宿主释放抛 <see cref="ObjectDisposedException"/>。</summary>
        public static T ExecuteOnUiThread<T>(Control control, Func<T> func)
        {
            return DispatchIfNeeded(control, func);
        }

        public static TResult DispatchIfNeeded<TResult>(object target, Func<TResult> func)
        {
            if (func == null)
                throw new ArgumentNullException(nameof(func));

            return UiDispatcherCore.DispatchIfNeeded(target as Control, func);
        }

        /// <summary>带上界的同步封送：放弃 = <see cref="TimeoutOutcome.Abandoned"/>（不抛，调用方须显式处理）。</summary>
        public static TimeoutResult<TResult> DispatchIfNeeded<TResult>(
            object target, Func<TResult> func, WaitBound bound, CancellationToken cancellationToken = default)
        {
            if (func == null)
                throw new ArgumentNullException(nameof(func));

            return UiDispatcherCore.DispatchIfNeeded(target as Control, func, bound, cancellationToken);
        }

        /// <summary>带上界的同步封送（无返回值）。</summary>
        public static TimeoutResult<bool> DispatchIfNeeded(
            object target, Action action, WaitBound bound, CancellationToken cancellationToken = default)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            return UiDispatcherCore.DispatchIfNeeded(target as Control, action, bound, cancellationToken);
        }

        /// <summary>
        /// 异步在 UI 线程执行并返回结果（任一线程），不阻塞调用线程。
        /// 与同步版 <see cref="DispatchIfNeeded{TResult}"/> 互补：async 调用链内应使用本方法，避免同步阻塞线程池线程。
        /// </summary>
        public static Task<TResult> DispatchIfNeededAsync<TResult>(object target, Func<TResult> func)
        {
            if (func == null)
                throw new ArgumentNullException(nameof(func));

            return UiDispatcherCore.DispatchIfNeededAsync(target as Control, func);
        }

        /// <summary>
        /// E5 修复：与 <see cref="DispatchIfNeeded{TResult}"/> 统一为同步语义（BeginInvoke + TCS），
        /// 消除「同名操作一个阻塞一个 fire-and-forget」的分裂（原 void 版无超时、UI 线程异常被吞）。
        /// </summary>
        public static void DispatchIfNeeded(object target, Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            UiDispatcherCore.DispatchIfNeeded(target as Control, action);
        }

        public static Form? GetTargetForm()
        {
            Form? fallback = null;
            ControlFinder.ForEachOpenFormSafe(form =>
            {
                if (form.Visible)
                {
                    fallback = form;
                    return true;
                }
                if (fallback == null)
                    fallback = form;
                return false;
            });
            return fallback;
        }
    }
}
