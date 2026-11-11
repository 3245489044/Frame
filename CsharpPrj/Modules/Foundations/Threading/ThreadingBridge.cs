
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

        /// <summary>当前装配的线程编排运行时（未装配时为 null）；仅作 legacy 静态入口。</summary>
        public static IThreadingRuntime? Orchestration => _orchestration;

        /// <summary>
        /// 装配编排运行时（组合根调用一次）。桥不承载业务策略：车道/预算/合并全部由运行时实现。
        /// </summary>
        public static void InitializeOrchestration(IThreadingRuntime runtime)
        {
            ArgumentNullException.ThrowIfNull(runtime);

            lock (_lock)
            {
                _orchestration = runtime;
            }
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
                               $" dropped={lane.Value.Dropped} rejected={lane.Value.Rejected}";
                }
            }

            return summary;
        }
    }
}
