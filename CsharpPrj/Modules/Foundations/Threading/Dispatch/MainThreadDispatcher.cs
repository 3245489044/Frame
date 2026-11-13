using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Modules.Threading
{
    /// <summary>
    /// 主线程/UI 封送派发器：把工作排入目标线程的队列，由目标线程显式排空（<see cref="Pump"/>）。
    /// <para>
    /// 投递契约（与 <c>WinFormsUIDispatcher</c> 的 <c>TryPost</c>/<c>PostInline</c> 同一套语义）：
    /// </para>
    /// <list type="bullet">
    ///   <item><see cref="Post"/> <b>只入队，永不在调用线程当场执行</b>——调用方已在目标线程时同样排队
    ///   （否则「看起来没封送」会被内联掩盖，调用方的相位让点与 <c>await</c> 顺序全部失效）。</item>
    ///   <item>目标线程以 <see cref="Pump"/> 排空；或有外部消息泵（<see cref="SynchronizationContext"/> /
    ///   自定义 Post 形态）时由该泵回调排空。</item>
    ///   <item>确需同步完成时显式调用 <see cref="PostInline"/>，并在调用点写明理由。</item>
    ///   <item>在非目标线程调用 <see cref="Pump"/> 抛 <see cref="InvalidOperationException"/>：
    ///   把「错线程交付」从静默执行变成显式失败（含自定义投递被写成内联 <c>delivery =&gt; delivery()</c> 的情形）。</item>
    /// </list>
    /// </summary>
    public sealed class MainThreadDispatcher : IThreadDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        private readonly SynchronizationContext? _context;
        private readonly Action<Action>? _custom;
        private readonly ThreadAffinity _affinity;

        private int _queuedTotal;
        private int _executedTotal;
        private int _inlineExecutions;
        private int _drainScheduled;

        /// <summary>以既有 SynchronizationContext（如 WindowsFormsSynchronizationContext）回投。</summary>
        public MainThreadDispatcher(SynchronizationContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _affinity = new ThreadAffinity(_context, nameof(MainThreadDispatcher));
        }

        /// <summary>以自定义 main-thread dispatcher（形如 WinForms 的 Post/BeginInvoke）回投；affinityThreadId=主线程 id。</summary>
        public MainThreadDispatcher(Action<Action> dispatcher, int affinityThreadId)
        {
            _custom = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _affinity = new ThreadAffinity(affinityThreadId, nameof(MainThreadDispatcher));
        }

        /// <summary>
        /// 纯队列形态：不接外部消息泵，由宿主在目标线程（<paramref name="affinityThreadId"/>）显式调用
        /// <see cref="Pump"/> 排空。
        /// </summary>
        public MainThreadDispatcher(int affinityThreadId)
        {
            _affinity = new ThreadAffinity(affinityThreadId, nameof(MainThreadDispatcher));
        }

        /// <summary>
        /// 是否处于该派发器所属线程（可内联）。判定唯一实现 = <see cref="ThreadAffinityJudge.Evaluate"/>，
        /// 本类型只提供「声明的目标线程 id / 同步上下文」两类证据，不再另立判据。
        /// </summary>
        public bool IsOnTargetThread => _affinity.IsOnTargetThread;

        /// <summary>累计入队数（只增不减；用于契约取证）。</summary>
        public int QueuedTotal => Volatile.Read(ref _queuedTotal);

        /// <summary>累计由 <see cref="Pump"/> 执行数（只增不减）。</summary>
        public int ExecutedTotal => Volatile.Read(ref _executedTotal);

        /// <summary>当前尚未执行的排队数（UI 线程自身投递同样计入，可观测）。</summary>
        public int PendingCount => Volatile.Read(ref _queuedTotal) - Volatile.Read(ref _executedTotal);

        /// <summary>累计经 <see cref="PostInline"/> 同步执行数（应为显式调用点，不是默认路径）。</summary>
        public int InlineExecutionCount => Volatile.Read(ref _inlineExecutions);

        public void Post(Action delivery)
        {
            ArgumentNullException.ThrowIfNull(delivery);
            _queue.Enqueue(delivery);
            Interlocked.Increment(ref _queuedTotal);
            ScheduleDrain();
        }

        /// <summary>
        /// 显式内联投递：仅当调用方已在目标线程且回调必须同步完成时使用；非目标线程退化为排队。
        /// </summary>
        public void PostInline(Action delivery)
        {
            ArgumentNullException.ThrowIfNull(delivery);
            if (!IsOnTargetThread)
            {
                Post(delivery);
                return;
            }

            Interlocked.Increment(ref _inlineExecutions);
            delivery();
        }

        /// <summary>
        /// 目标线程排空入口：按入队顺序执行至多 <paramref name="maxItems"/> 项。
        /// </summary>
        /// <returns>本次实际执行数。</returns>
        /// <exception cref="InvalidOperationException">在非目标线程调用（拒绝错线程交付）。</exception>
        public int Pump(int maxItems = int.MaxValue)
        {
            // 入口守门走统一亲和判定：失败在这里（第一跳）而不是在下游投递内容里。
            // 异常类型保持 InvalidOperationException（既有捕获面与契约测试依赖该类型）。
            if (!_affinity.TryEnter(nameof(Pump), out var violation))
            {
                throw new InvalidOperationException(
                    violation.Describe() + "在其它线程排空会把投递执行到错误线程。");
            }

            if (maxItems <= 0) return 0;

            int executed = 0;
            while (executed < maxItems && _queue.TryDequeue(out Action? delivery))
            {
                Interlocked.Increment(ref _executedTotal);
                executed++;
                delivery();
            }

            return executed;
        }

        private void ScheduleDrain()
        {
            if (Interlocked.Exchange(ref _drainScheduled, 1) != 0) return;

            if (_context is not null)
            {
                _context.Post(static state => ((MainThreadDispatcher)state!).RunScheduledDrain(), this);
                return;
            }

            if (_custom is not null)
            {
                // 自定义投递形态（BeginInvoke 类）应把回调排到目标线程消息泵；若实现是内联 lambda，
                // RunScheduledDrain 会在调用线程触发 Pump 的错线程异常——即「静默内联」被显式拒绝。
                _custom(RunScheduledDrain);
                return;
            }

            // 无外部泵：队列保留，等待宿主在目标线程显式 Pump（不丢投递）。
            Interlocked.Exchange(ref _drainScheduled, 0);
        }

        private void RunScheduledDrain()
        {
            // 先复位再排空：排空期间的新投递会重新安排一次排空，不会丢唤醒。
            Interlocked.Exchange(ref _drainScheduled, 0);
            Pump();
        }
    }
}
