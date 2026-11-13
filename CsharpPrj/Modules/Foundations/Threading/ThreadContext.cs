
using System;
using System.Threading;

namespace Modules.Threading
{
    /// <summary>
    /// 主线程上下文：主线程亲和 + 回投。
    /// <para><b>亲和改为显式声明</b>：目标线程只来自 <see cref="SetMainThread()"/> / <see cref="SetMainThread(int)"/>
    /// 的显式调用，读取路径（<see cref="IsMainThread"/>）<b>不再在首次访问时隐式把当前线程当主线程</b>
    /// （旧实现在 <c>EnsureInitialized</c> 里自动取 <c>CurrentManagedThreadId</c>，谁先读谁是主线程）。</para>
    /// <para>未声明时 <see cref="IsMainThread"/> 为 false（= 未证明在主线程），不猜。</para>
    /// </summary>
    public static class ThreadContext
    {
        private static ThreadAffinity? _mainThread;

        private static Action<Action>? _customDispatcher;

        private static readonly object _lock = new();

        /// <summary>是否在主线程。<see cref="ThreadAffinityState.Undetermined"/>（未声明）一律为 false。</summary>
        public static bool IsMainThread
        {
            get
            {
                var affinity = Volatile.Read(ref _mainThread);
                return affinity is not null && affinity.IsOnTargetThread;
            }
        }

        /// <summary>主线程亲和是否已被显式声明（供装配期断言「先声明再读」）。</summary>
        public static bool IsDeclared => Volatile.Read(ref _mainThread) is not null;

        /// <summary>显式声明主线程：由使用方给出目标线程 id（组合根已持有 UI 线程号时用此重载）。</summary>
        public static void SetMainThread(int threadId)
        {
            var affinity = new ThreadAffinity(threadId, nameof(ThreadContext));
            lock (_lock)
            {
                // 首声明生效（与旧行为一致：只认第一次），但值来自调用方而非环境。
                _mainThread ??= affinity;
            }
        }

        /// <summary>
        /// 兼容入口：调用点即断言「当前线程是主线程」（组合根显式调用一次）。
        /// 这是<b>显式声明</b>而非读取期隐式捕获——除本方法与 <see cref="SetMainThread(int)"/> 外无其他写入点。
        /// </summary>
        public static void SetMainThread() => SetMainThread(Environment.CurrentManagedThreadId);

        public static void SetDispatcher(Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);
            _customDispatcher = dispatcher;
        }

        public static void Post(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);

            if (IsMainThread)
            {
                action();
                return;
            }

            if (_customDispatcher != null)
            {
                _customDispatcher(action);
                return;
            }

            var syncCtx = SynchronizationContext.Current;
            if (syncCtx != null)
            {
                syncCtx.Post(_ => action(), null);
            }
            else
            {
                System.Threading.ThreadPool.QueueUserWorkItem(_ => action());
            }
        }

        public static Task InvokeAsync(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);

            if (IsMainThread)
            {
                try
                {
                    action();
                    return Task.CompletedTask;
                }
                catch (Exception ex)
                {
                    return Task.FromException(ex);
                }
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            Post(() =>
            {
                try
                {
                    action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            return tcs.Task;
        }

        public static Task<T> InvokeAsync<T>(Func<T> func)
        {
            ArgumentNullException.ThrowIfNull(func);

            if (IsMainThread)
            {
                try
                {
                    return Task.FromResult(func());
                }
                catch (Exception ex)
                {
                    return Task.FromException<T>(ex);
                }
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            Post(() =>
            {
                try
                {
                    var result = func();
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            return tcs.Task;
        }
    }
}
