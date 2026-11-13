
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

        /// <summary>跨线程投递的唯一封送通道；投递时才解析，允许 <see cref="SetDispatcher"/> 后置。</summary>
        private static readonly PostSeam Seam = new();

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

        /// <summary>已声明的主线程 id；<c>0</c> = 未声明（只读声明，不按「谁在读」产生第二来源）。</summary>
        public static int MainThreadId => Volatile.Read(ref _mainThread)?.TargetThreadId ?? 0;

        /// <summary>显式声明主线程：由使用方给出目标线程 id（组合根已持有 UI 线程号时用此重载）。</summary>
        public static void SetMainThread(int threadId)
        {
            var affinity = new ThreadAffinity(threadId, nameof(ThreadContext), post: Seam);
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

        /// <summary>
        /// 装配主线程消息泵（跨线程投递的唯一通道）。未装配时跨线程投递显式失败，不在池线程上静默代跑。
        /// </summary>
        public static void SetDispatcher(Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);
            _customDispatcher = dispatcher;
        }

        /// <summary>
        /// 回主线程：已在主线程 ⇒ 就地执行（Invoke 语义）；跨线程 ⇒ 经 <see cref="ThreadAffinity.Post"/>
        /// 的唯一封送入口排队。未声明主线程 / 未装配通道 ⇒ 可判定失败（不静默回退线程池或调用方上下文）。
        /// </summary>
        public static void Post(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);

            var affinity = Volatile.Read(ref _mainThread)
                ?? throw new ThreadAffinityViolationException(new ThreadAffinityViolation(
                    nameof(ThreadContext),
                    nameof(Post),
                    ThreadAffinityReason.Undetermined,
                    ThreadAffinityJudge.Evaluate(false, false, 0, null)));

            if (affinity.IsOnTargetThread)
            {
                action();
                return;
            }

            affinity.Post(action);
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

        /// <summary>唯一封送通道：装配值在投递时解析；未装配即抛（不静默内联）。</summary>
        private sealed class PostSeam : IThreadDispatcher
        {
            public void Post(Action delivery)
            {
                var dispatcher = Volatile.Read(ref _customDispatcher)
                    ?? throw new ThreadAffinityViolationException(
                        ThreadAffinityViolation.MarshalSeamMissing(
                            nameof(ThreadContext),
                            nameof(ThreadContext.Post),
                            ThreadAffinityJudge.Evaluate(false, false, MainThreadId, null)));

                dispatcher(delivery);
            }
        }
    }
}
