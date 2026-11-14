
using Modules.Threading.Orchestration;

namespace Modules.Threading
{
    public static class ThreadingBridge
    {
        private static bool _initialized;

        private static IThreadingRuntime? _orchestration;

        private static readonly object _lock = new();

        private static AsyncOperationScheduler? _aefScheduler;

        private static WatchdogService? _aefWatchdog;

        public static void Initialize()
        {
            lock (_lock)
            {
                if (_initialized) return;
                _initialized = true;
            }

            ThreadContext.SetMainThread();
        }

        /// <summary>当前装配的 AEF 调度器（未装配时为 null）。</summary>
        public static AsyncOperationScheduler? AefScheduler => _aefScheduler;

        /// <summary>当前装配的 AEF 空闲看门狗（未装配时为 null）。</summary>
        public static WatchdogService? AefWatchdog => _aefWatchdog;

        /// <summary>AEF 装配：绑定调度器与其空闲看门狗。</summary>
        public static void InitializeAEF(AsyncOperationScheduler scheduler, WatchdogService watchdog)
        {
            ArgumentNullException.ThrowIfNull(scheduler);
            ArgumentNullException.ThrowIfNull(watchdog);

            lock (_lock)
            {
                _aefScheduler = scheduler;
                _aefWatchdog = watchdog;
                _aefScheduler.AttachWatchdog(watchdog);
            }
        }

        /// <summary>当前装配的线程编排运行时（未装配时为 null）；仅作 legacy 静态入口（进程级单例）。</summary>
        public static IThreadingRuntime? Orchestration => _orchestration;

        /// <summary>
        /// 装配编排运行时（组合根调用一次）。桥不承载业务策略：车道/预算/合并全部由运行时实现。
        /// <para>本入口<b>不会</b>释放先前装配的运行时：替换即孤立旧运行时（worker 线程仍在）。
        /// 第二个宿主/测试夹具须先调用 <see cref="DisposeOrchestration"/>。</para>
        /// </summary>
        public static void InitializeOrchestration(IThreadingRuntime runtime)
        {
            ArgumentNullException.ThrowIfNull(runtime);

            lock (_lock)
            {
                _orchestration = runtime;
            }
        }

        /// <summary>释放并清空<b>进程级</b>编排运行时（幂等；未装配时为空操作）。</summary>
        /// <remarks>
        /// 生命周期契约（写死，不作弹性解释）：
        /// <list type="bullet">
        /// <item>本桥持有的是<b>进程级静态单例</b>，只允许<b>一个</b>宿主组合根持有；它不是按容器实例化的运行时。</item>
        /// <item>测试（第二个宿主、多窗口夹具）必须在<b>下一次 <see cref="InitializeOrchestration"/></b> 之前显式调用本方法，
        /// 否则会沿用上一个运行时的车道 worker、<c>UiThreadId</c> 与 <c>TraceSink</c>，且旧运行时不会被回收。</item>
        /// <item>调用时机：UI 线程、组合根释放尾部（AppShutdown/Detach），<b>不是热路径</b>。</item>
        /// </list>
        /// </remarks>
        public static void DisposeOrchestration()
        {
            IThreadingRuntime? runtime;
            lock (_lock)
            {
                runtime = _orchestration;
                _orchestration = null;
            }

            if (runtime is null) return;

            // 现行 ThreadingRuntime.DisposeAsync 同步完成（各车道 Dispose 带 2s 有界 join）。
            // 非同步实现走一次显式等待，避免「释放未完成就装配下一个」。
            var pending = runtime.DisposeAsync();
            if (!pending.IsCompleted) pending.GetAwaiter().GetResult();
        }

        public static string GetVersion()
            => "1.0.0";

        public static string GetStatusSummary()
        {
            var activeEntries = ReentryGuard.GetActiveEntries();
            var summary = $"ThreadingBridge v{GetVersion()}\n" +
                          $"  Initialized: {_initialized}\n" +
                          $"  MainThreadId: {(ThreadContext.IsMainThread ? Environment.CurrentManagedThreadId.ToString() : "N/A")}\n" +
                          $"  Active Reentries: {activeEntries.Count}\n" +
                          $"  IsMainThread: {ThreadContext.IsMainThread}";

            var scheduler = _aefScheduler;
            if (scheduler != null)
            {
                summary += "\n  AEF ActiveOps: " + scheduler.ActiveOpCount +
                           "\n  AEF Running: " + scheduler.RunningCount +
                           "\n  AEF Queued: " + scheduler.QueuedCount +
                           "\n  AEF IdleHung: " + scheduler.IdleHungCount +
                           "\n  AEF Concurrency: " + scheduler.RunningCount + "/" + scheduler.MaxConcurrency;
            }

            var orchestration = _orchestration;
            if (orchestration != null)
            {
                summary += "\n  Orchestration Mode: " + orchestration.Mode +
                           "\n  Orchestration UiThreadId: " + orchestration.UiThreadId;

                foreach (var lane in orchestration.Snapshot().Lanes.OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal))
                {
                    summary += $"\n  Lane {lane.Key}: queued={lane.Value.Queued} running={lane.Value.Running}" +
                               $" completed={lane.Value.Completed} superseded={lane.Value.Superseded}" +
                               $" dropped={lane.Value.Dropped} rejected={lane.Value.Rejected}" +
                               $" cancelled={lane.Value.Cancelled}";
                }
            }

            return summary;
        }
    }
}
