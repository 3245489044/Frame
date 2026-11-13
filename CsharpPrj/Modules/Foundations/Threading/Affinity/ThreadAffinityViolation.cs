using System;

namespace Modules.Threading
{
    /// <summary>亲和失败原因码（写死字符串，供日志/断言按码判定，不靠文案匹配）。</summary>
    public static class ThreadAffinityReason
    {
        /// <summary>已证明不在目标线程（证据成立且为否）。</summary>
        public const string Violation = "thread-affinity-violation";

        /// <summary>判据缺证据：无法证明在目标线程（与「已证明不在」区分）。</summary>
        public const string Undetermined = "thread-affinity-undetermined";

        /// <summary>需要跨线程投递/封送，但声明时未注入对应通道。</summary>
        public const string MarshalSeamMissing = "thread-affinity-marshal-seam-missing";
    }

    /// <summary>
    /// 一次亲和违约的结构事实：谁（owner）在哪个入口（entryPoint）、按什么原因码、采信了什么证据被拒。
    /// </summary>
    public readonly struct ThreadAffinityViolation
    {
        public ThreadAffinityViolation(
            string owner, string entryPoint, string reasonCode, ThreadAffinityVerdict verdict)
        {
            Owner = owner;
            EntryPoint = entryPoint;
            ReasonCode = reasonCode;
            Verdict = verdict;
        }

        /// <summary>声明者名称。</summary>
        public string Owner { get; }

        /// <summary>被拒的入口名。</summary>
        public string EntryPoint { get; }

        /// <summary>原因码，取值见 <see cref="ThreadAffinityReason"/>。</summary>
        public string ReasonCode { get; }

        /// <summary>本次判定事实。</summary>
        public ThreadAffinityVerdict Verdict { get; }

        /// <summary>可判定的失败文案（原因码 + 归属 + 入口 + 目标/当前线程 + 证据）。</summary>
        public string Describe()
        {
            var target = Verdict.TargetThreadId > 0 ? Verdict.TargetThreadId.ToString() : "未声明";
            return ReasonCode switch
            {
                ThreadAffinityReason.Undetermined =>
                    $"[{ReasonCode}] {Owner}.{EntryPoint} 无法判定是否在目标线程：未声明生效证据" +
                    $"（目标线程 id / 同步上下文 / 精确探针均不可用），当前线程 {Verdict.CurrentThreadId}；" +
                    "按「未证明在目标线程」拒绝。",
                ThreadAffinityReason.MarshalSeamMissing =>
                    $"[{ReasonCode}] {Owner}.{EntryPoint} 未声明封送通道：调用线程 {Verdict.CurrentThreadId}，" +
                    $"目标线程 {target}；跨线程投递/封送须在声明亲和时注入 post/send 通道。",
                _ =>
                    $"[{ReasonCode}] {Owner}.{EntryPoint} 未在目标线程执行：必须在目标线程 {target} 调用" +
                    $"（当前线程 {Verdict.CurrentThreadId}，证据={Verdict.Evidence}）。",
            };
        }

        internal static ThreadAffinityViolation MarshalSeamMissing(
            string owner, string entryPoint, in ThreadAffinityVerdict verdict)
            => new(owner, entryPoint, ThreadAffinityReason.MarshalSeamMissing, verdict);

        public override string ToString() => Describe();
    }

    /// <summary>
    /// 亲和违约异常。<b>派生自 <see cref="InvalidOperationException"/></b>：既有调用方（含按
    /// <c>InvalidOperationException</c> 捕获/断言的契约测试）不需要改捕获面就能把它当「非法状态」处理；
    /// 需要按码分支的调用方读 <see cref="Violation"/>.ReasonCode。
    /// </summary>
    public sealed class ThreadAffinityViolationException : InvalidOperationException
    {
        public ThreadAffinityViolationException(in ThreadAffinityViolation violation)
            : base(violation.Describe())
        {
            Violation = violation;
        }

        /// <summary>结构化的违约事实（原因码/归属/入口/判定证据）。</summary>
        public ThreadAffinityViolation Violation { get; }
    }
}
