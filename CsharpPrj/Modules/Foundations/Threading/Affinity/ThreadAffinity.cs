using System;
using System.Threading;

namespace Modules.Threading
{
    /// <summary>
    /// 线程亲和判定状态。<see cref="Undetermined"/> = 判据缺证据（既没有生效的精确判据，也没有声明目标线程/上下文），
    /// 按「未证明在目标线程」处理：守门以独立原因码拒绝，不静默放行。
    /// </summary>
    public enum ThreadAffinityState
    {
        Undetermined = 0,
        OnTarget = 1,
        OffTarget = 2,
    }

    /// <summary>
    /// 判定所采信的证据类别。全仓「是否在目标线程」的判定收敛到
    /// <see cref="ThreadAffinityJudge.Evaluate"/> 一处；本枚举只陈述该处采信了哪一类证据。
    /// </summary>
    public enum ThreadAffinityEvidence
    {
        /// <summary>无生效证据 ⇒ <see cref="ThreadAffinityState.Undetermined"/>。</summary>
        None = 0,

        /// <summary>宿主提供的精确判据且此刻权威（如 WinForms 句柄已创建时的 <c>InvokeRequired</c>）。</summary>
        PreciseProbe = 1,

        /// <summary>使用方显式声明的目标托管线程 id。</summary>
        DeclaredThreadId = 2,

        /// <summary>使用方显式声明的目标 <see cref="SynchronizationContext"/> 实例。</summary>
        DeclaredContext = 3,
    }

    /// <summary>一次亲和判定的完整事实（状态 + 采信证据 + 目标/当前线程 id），用于失败可判读与日志归因。</summary>
    public readonly struct ThreadAffinityVerdict
    {
        public ThreadAffinityVerdict(
            ThreadAffinityState state, ThreadAffinityEvidence evidence, int targetThreadId, int currentThreadId)
        {
            State = state;
            Evidence = evidence;
            TargetThreadId = targetThreadId;
            CurrentThreadId = currentThreadId;
        }

        /// <summary>判定结论。</summary>
        public ThreadAffinityState State { get; }

        /// <summary>本次判定采信的证据。</summary>
        public ThreadAffinityEvidence Evidence { get; }

        /// <summary>声明的目标线程 id；0 = 未以线程 id 声明（上下文/探针形态）。</summary>
        public int TargetThreadId { get; }

        /// <summary>取判定时的当前托管线程 id。</summary>
        public int CurrentThreadId { get; }

        /// <summary>是否已证明在目标线程（<see cref="ThreadAffinityState.Undetermined"/> 一律不是）。</summary>
        public bool IsOnTarget => State == ThreadAffinityState.OnTarget;

        public override string ToString()
            => $"state={State}, evidence={Evidence}, 目标线程={TargetThreadId}, 当前线程={CurrentThreadId}";
    }

    /// <summary>
    /// 「是否在目标线程」的唯一判定实现（TH-12 单一实现）。
    /// <para>
    /// 采信顺序（写死，不接受弹性解释）：
    /// </para>
    /// <list type="number">
    ///   <item>精确判据权威时以其为准（<paramref name="probeAuthoritative"/> = true）：同线程 ⇒ OnTarget，否则 OffTarget；</item>
    ///   <item>否则看声明的线程 id：相等 ⇒ OnTarget；</item>
    ///   <item>否则看声明的 <see cref="SynchronizationContext"/> 实例：<c>ReferenceEquals</c> 相等 ⇒ OnTarget；</item>
    ///   <item>声明了证据但都不成立 ⇒ OffTarget；一条证据都没有 ⇒ Undetermined。</item>
    /// </list>
    /// <para>
    /// 步骤 2/3 是「任一正向证据成立即 OnTarget」的并集语义，与改造前 <c>MainThreadDispatcher</c>
    /// 的 <c>(线程 id 相等) || (上下文实例相等)</c> 完全一致；改造只是把它收成一处。
    /// </para>
    /// <para>
    /// 判据失效面（不假装解决）：托管线程 id 只保证「同一时刻存活线程内唯一」，线程结束后编号可被复用。
    /// 因此「新线程恰好复用旧编号」会在步骤 2 上被误判为 OnTarget。详见
    /// <c>Docs\analysis\2026\11\14\2026-11-14-框架调用链缺陷实施\01-线程亲和框架.md</c> §4。
    /// </para>
    /// </summary>
    public static class ThreadAffinityJudge
    {
        /// <summary>
        /// 唯一判定入口。所有参数均为「使用方已取到的证据原值」：判定函数自身不读
        /// <c>SynchronizationContext.Current</c> 之外的环境（且仅在声明了上下文证据时读一次）。
        /// </summary>
        /// <param name="probeOnTarget">精确判据结论（仅当 <paramref name="probeAuthoritative"/> 为 true 时采信）。</param>
        /// <param name="probeAuthoritative">精确判据此刻是否权威（如控件句柄已创建）。</param>
        /// <param name="declaredThreadId">显式声明的目标线程 id；<c>0</c> = 未声明。</param>
        /// <param name="context">显式声明的目标同步上下文；<c>null</c> = 未声明。</param>
        public static ThreadAffinityVerdict Evaluate(
            bool probeOnTarget, bool probeAuthoritative, int declaredThreadId, SynchronizationContext? context)
        {
            var currentThreadId = Environment.CurrentManagedThreadId;

            if (probeAuthoritative)
            {
                return new ThreadAffinityVerdict(
                    probeOnTarget ? ThreadAffinityState.OnTarget : ThreadAffinityState.OffTarget,
                    ThreadAffinityEvidence.PreciseProbe,
                    declaredThreadId,
                    currentThreadId);
            }

            var hasThreadId = declaredThreadId > 0;
            var hasContext = context is not null;

            if (hasThreadId && currentThreadId == declaredThreadId)
            {
                return new ThreadAffinityVerdict(
                    ThreadAffinityState.OnTarget, ThreadAffinityEvidence.DeclaredThreadId, declaredThreadId, currentThreadId);
            }

            if (hasContext && ReferenceEquals(SynchronizationContext.Current, context))
            {
                return new ThreadAffinityVerdict(
                    ThreadAffinityState.OnTarget, ThreadAffinityEvidence.DeclaredContext, declaredThreadId, currentThreadId);
            }

            if (hasThreadId || hasContext)
            {
                return new ThreadAffinityVerdict(
                    ThreadAffinityState.OffTarget,
                    hasThreadId ? ThreadAffinityEvidence.DeclaredThreadId : ThreadAffinityEvidence.DeclaredContext,
                    declaredThreadId,
                    currentThreadId);
            }

            return new ThreadAffinityVerdict(
                ThreadAffinityState.Undetermined, ThreadAffinityEvidence.None, declaredThreadId, currentThreadId);
        }
    }

    /// <summary>
    /// 显式线程亲和声明：目标线程由使用方给出（线程 id / 同步上下文 / 宿主精确探针），
    /// <b>本类型不在构造时读 <c>Environment.CurrentManagedThreadId</c> 当目标</b>——「谁构造了我」不等于「谁是目标线程」。
    /// <para>三个能力同处一类（避免第三套实现）：</para>
    /// <list type="bullet">
    ///   <item><b>声明</b>：构造即声明证据，判定一律走 <see cref="ThreadAffinityJudge.Evaluate"/>；</item>
    ///   <item><b>守门</b>：<see cref="Enter"/> 在入口即拒（可判定失败，含原因码），不让错误线程一路跑到下游才炸；</item>
    ///   <item><b>投递/封送</b>：<see cref="Post"/>（异步，永不内联）与 <see cref="Invoke"/>（同步，已在目标线程就地执行）
    ///   是「回目标线程」的唯一入口形态；封送通道由使用方在声明时注入，框架不猜。</item>
    /// </list>
    /// </summary>
    public sealed class ThreadAffinity
    {
        private readonly int _targetThreadId;
        private readonly SynchronizationContext? _context;
        private readonly Func<bool>? _probe;
        private readonly Func<bool>? _probeAuthoritative;
        private readonly IThreadDispatcher? _post;
        private readonly Func<Action, bool>? _send;

        /// <summary>以显式目标线程 id 声明亲和（纯队列形态：判定 + 守门；投递通道可选）。</summary>
        /// <param name="targetThreadId">目标托管线程 id，必须 &gt; 0（不接受「用当前线程兜底」）。</param>
        /// <param name="owner">声明者名称（失败文案归因用）。</param>
        /// <param name="post">投递通道（<see cref="Post"/>）；null ⇒ 调用 <see cref="Post"/> 抛可判定失败。</param>
        /// <param name="send">同步封送通道（<see cref="Invoke"/>）；null ⇒ 跨线程调用 <see cref="Invoke"/> 抛可判定失败。</param>
        public ThreadAffinity(int targetThreadId, string owner, IThreadDispatcher? post = null, Func<Action, bool>? send = null)
        {
            if (targetThreadId <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(targetThreadId),
                    "目标线程 id 必须由使用方显式提供（> 0）；本类型不在构造时隐式取当前线程。");
            }

            Owner = ThreadAffinityText.RequireOwner(owner);
            _targetThreadId = targetThreadId;
            _post = post;
            _send = send;
        }

        /// <summary>以显式目标同步上下文声明亲和（上下文实例相等即视为在目标线程）。</summary>
        public ThreadAffinity(SynchronizationContext context, string owner, IThreadDispatcher? post = null, Func<Action, bool>? send = null)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            Owner = ThreadAffinityText.RequireOwner(owner);
            _post = post;
            _send = send;
        }

        private ThreadAffinity(
            string owner, Func<bool> probe, Func<bool>? probeAuthoritative, int fallbackThreadId, SynchronizationContext? fallbackContext)
        {
            Owner = ThreadAffinityText.RequireOwner(owner);
            _probe = probe;
            _probeAuthoritative = probeAuthoritative;
            _targetThreadId = fallbackThreadId > 0 ? fallbackThreadId : 0;
            _context = fallbackContext;
        }

        /// <summary>
        /// 以宿主精确探针声明亲和（如 WinForms 的 <c>!Control.InvokeRequired</c>）。
        /// <para>探针不权威时（如句柄未创建）回退到显式声明的线程 id / 上下文；两者都没声明 ⇒ 判定为
        /// <see cref="ThreadAffinityState.Undetermined"/>（不把「探针没说话」当同线程）。</para>
        /// </summary>
        /// <param name="owner">声明者名称。</param>
        /// <param name="probe">精确判据：true = 当前线程就是目标线程。</param>
        /// <param name="probeAuthoritative">探针此刻是否权威；null ⇒ 视为始终权威。</param>
        /// <param name="fallbackThreadId">探针不权威时的回退目标线程 id；0 = 不设。</param>
        /// <param name="fallbackContext">探针不权威时的回退目标上下文；null = 不设。</param>
        public static ThreadAffinity ForProbe(
            string owner,
            Func<bool> probe,
            Func<bool>? probeAuthoritative = null,
            int fallbackThreadId = 0,
            SynchronizationContext? fallbackContext = null)
        {
            ArgumentNullException.ThrowIfNull(probe);
            return new ThreadAffinity(owner, probe, probeAuthoritative, fallbackThreadId, fallbackContext);
        }

        /// <summary>声明者名称（失败归因/日志用）。</summary>
        public string Owner { get; }

        /// <summary>声明的目标线程 id；<c>0</c> = 未以线程 id 声明。</summary>
        public int TargetThreadId => _targetThreadId;

        /// <summary>取一次完整判定事实。</summary>
        public ThreadAffinityVerdict Evaluate()
        {
            var authoritative = _probe is not null && (_probeAuthoritative?.Invoke() ?? true);
            var onTarget = authoritative && _probe!.Invoke();
            return ThreadAffinityJudge.Evaluate(onTarget, authoritative, _targetThreadId, _context);
        }

        /// <summary>判定状态。</summary>
        public ThreadAffinityState State => Evaluate().State;

        /// <summary>是否已证明在目标线程（<see cref="ThreadAffinityState.Undetermined"/> 为 false）。</summary>
        public bool IsOnTargetThread => Evaluate().IsOnTarget;

        /// <summary>
        /// 入口守门（不抛）：不在目标线程或判据缺证据 ⇒ false，并给出可判定的
        /// <paramref name="violation"/>（含原因码/证据/线程号）。
        /// </summary>
        public bool TryEnter(string entryPoint, out ThreadAffinityViolation violation)
        {
            entryPoint = ThreadAffinityText.RequireEntryPoint(entryPoint);
            var verdict = Evaluate();
            if (verdict.IsOnTarget)
            {
                violation = default;
                return true;
            }

            violation = new ThreadAffinityViolation(
                Owner,
                entryPoint,
                verdict.State == ThreadAffinityState.Undetermined
                    ? ThreadAffinityReason.Undetermined
                    : ThreadAffinityReason.Violation,
                verdict);
            return false;
        }

        /// <summary>入口守门（抛 <see cref="ThreadAffinityViolationException"/>）：违规即拒，失败发生在入口而不是下游。</summary>
        /// <exception cref="ThreadAffinityViolationException">不在目标线程 / 判据缺证据。</exception>
        public void Enter(string entryPoint)
        {
            if (!TryEnter(entryPoint, out var violation)) throw new ThreadAffinityViolationException(in violation);
        }

        /// <summary>
        /// 投递（异步）：把工作排到目标线程，<b>永不在调用线程当场执行</b>（与
        /// <c>MainThreadDispatcher.Post</c> / <c>IUIDispatcher.Post</c> 同一语义）。
        /// <para>任何线程都可投递——投递本身就是「回到目标线程」的通道，故不做亲和守门；
        /// 未声明投递通道时抛可判定失败（不静默在错误线程内联）。</para>
        /// </summary>
        /// <exception cref="ThreadAffinityViolationException">未声明投递通道。</exception>
        public void Post(Action work)
        {
            ArgumentNullException.ThrowIfNull(work);
            var poster = _post
                ?? throw new ThreadAffinityViolationException(
                    ThreadAffinityViolation.MarshalSeamMissing(Owner, nameof(Post), Evaluate()));
            poster.Post(work);
        }

        /// <summary>
        /// 封送（同步）：已在目标线程 ⇒ 就地执行并返回 true；跨线程 ⇒ 经声明的同步封送通道执行，
        /// 返回该通道是否同步完成。
        /// </summary>
        /// <exception cref="ThreadAffinityViolationException">跨线程且未声明同步封送通道。</exception>
        public bool Invoke(Action work)
        {
            ArgumentNullException.ThrowIfNull(work);
            if (IsOnTargetThread)
            {
                work();
                return true;
            }

            var send = _send
                ?? throw new ThreadAffinityViolationException(
                    ThreadAffinityViolation.MarshalSeamMissing(Owner, nameof(Invoke), Evaluate()));
            return send(work);
        }
    }

    internal static class ThreadAffinityText
    {
        internal static string RequireOwner(string owner)
        {
            if (string.IsNullOrWhiteSpace(owner))
            {
                throw new ArgumentException("亲和声明必须给出归属名（失败归因需要）。", nameof(owner));
            }

            return owner;
        }

        internal static string RequireEntryPoint(string entryPoint)
        {
            if (string.IsNullOrWhiteSpace(entryPoint))
            {
                throw new ArgumentException("守门必须给出入口名（失败归因需要）。", nameof(entryPoint));
            }

            return entryPoint;
        }
    }
}
