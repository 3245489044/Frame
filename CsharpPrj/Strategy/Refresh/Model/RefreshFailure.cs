using System;
using System.IO;

namespace Strategy.Refresh.Model
{
    /// <summary>
    /// 失败能否重排（L0 契约）：取值与引擎自报 <c>meta.engine.retryClass</c> 同名，不新增分类维度。
    /// </summary>
    public enum RefreshRetryClass
    {
        /// <summary>未分类（沿用旧 bool 语义：允许有界重试）。</summary>
        None = 0,

        /// <summary>确定性失败：同样输入必然再失败，禁止进入重排循环。</summary>
        Deterministic,

        /// <summary>瞬态失败：允许有界重排。</summary>
        Transient,

        /// <summary>无法判定：允许有界重排。</summary>
        Indeterminate,
    }

    /// <summary>
    /// 一次失败的身份（L0 契约，零领域）：原因码 / 阶段 / 范围 / 主体 / 重试分类 / 设备级致命 / 引擎状态。
    /// <para>七段与引擎自报 <c>meta.engine{state,kind,stage,scope,retryClass,fatalToDevice}</c> 及
    /// <c>SurfaceDegradation</c> 的「码 + 主体 + 细节」一一对应；域侧只做一次投影
    /// （<c>Strategy.SurfaceHosting</c>：SurfaceDegradation → 本类型），**不另造并行分类**。</para>
    /// <para>目的：失败穿越调度层时不再被压成常量 <c>Failed</c> —— 上层可按 <see cref="RetryClass"/> 终止重排、
    /// 按 <see cref="Stage"/>/<see cref="Subject"/> 定位到具体环节与主体。</para>
    /// </summary>
    /// <param name="Kind">受控原因码（域词表文本；与 <c>SurfaceDegradation.Code.Text</c> 同源）。</param>
    /// <param name="Stage">发生阶段（Gather / Compose / Publish / Render / Commit ...）。</param>
    /// <param name="Scope">影响范围（Window / Frame / Card / Layer / Slot ...）。</param>
    /// <param name="Subject">主体（窗口 id / 卡 key / 层 key / 槽键；可空，允许含分隔符）。</param>
    /// <param name="RetryClass">重试分类。</param>
    /// <param name="FatalToDevice">设备级致命（不再重排，等下一次显式标脏）。</param>
    /// <param name="State">引擎自报状态（warm / ready / recovering / degraded；非引擎失败为空）。</param>
    /// <param name="Detail">细节（异常类型名 / 原始原因；可空）。</param>
    public sealed record RefreshFailure(
        string Kind,
        string Stage,
        string Scope,
        string Subject = "",
        RefreshRetryClass RetryClass = RefreshRetryClass.Indeterminate,
        bool FatalToDevice = false,
        string State = "",
        string Detail = "")
    {
        /// <summary>是否允许进入重排循环：确定性失败与设备级致命一律不重排。</summary>
        public bool Retryable
            => !FatalToDevice && RetryClass != RefreshRetryClass.Deterministic;

        /// <summary>
        /// 按异常**类型**给重试分类（唯一分类点；禁止各层按异常消息文本猜瞬态）。
        /// </summary>
        /// <param name="exception">异常（可空 ⇒ <see cref="RefreshRetryClass.Indeterminate"/>）。</param>
        public static RefreshRetryClass Classify(Exception? exception) => exception switch
        {
            null => RefreshRetryClass.Indeterminate,
            OutOfMemoryException => RefreshRetryClass.Deterministic,
            ArgumentException => RefreshRetryClass.Deterministic,
            NotSupportedException => RefreshRetryClass.Deterministic,
            InvalidOperationException => RefreshRetryClass.Deterministic,
            TimeoutException => RefreshRetryClass.Transient,
            IOException => RefreshRetryClass.Transient,
            _ => RefreshRetryClass.Indeterminate,
        };

        /// <summary>设备级致命：进程/设备状态已不可信，重排只会放大问题。</summary>
        /// <param name="exception">异常（可空）。</param>
        public static bool IsFatalToDevice(Exception? exception)
            => exception is OutOfMemoryException;

        /// <summary>
        /// 由异常构造失败身份：原因码/阶段/范围由调用方给（其语义只有调用方知道），
        /// 重试分类由 <see cref="Classify"/> 单点决定。
        /// </summary>
        /// <param name="exception">异常。</param>
        /// <param name="kind">受控原因码。</param>
        /// <param name="stage">发生阶段。</param>
        /// <param name="scope">影响范围。</param>
        /// <param name="subject">主体（可空）。</param>
        public static RefreshFailure FromException(
            Exception exception,
            string kind,
            string stage,
            string scope,
            string subject = "")
        {
            ArgumentNullException.ThrowIfNull(exception);
            return new RefreshFailure(
                kind,
                stage,
                scope,
                subject,
                Classify(exception),
                IsFatalToDevice(exception),
                State: string.Empty,
                Detail: Describe(exception));
        }

        /// <summary>
        /// 失败细节的唯一文本化：**类型 + 消息摘要**。
        /// <para>只留类型名会把定位信息丢掉——渲染器抛的是
        /// <c>surface-card-face-missing: card=… slot=… backend=…</c>，卡键与槽键都在消息里；
        /// 日志因此只能看到 <c>InvalidOperationException</c>，无法归因到具体卡。</para>
        /// <para>截断 240 字符：按行可读性优先；完整消息仍由异常自身携带。</para>
        /// </summary>
        private static string Describe(Exception exception)
        {
            var type = exception.GetType().Name;
            var message = exception.Message;
            if (string.IsNullOrWhiteSpace(message)) return type;
            const int max = 240;
            var text = message.Length <= max ? message : message[..max] + "…";
            return type + ": " + text;
        }

        /// <summary>诊断投影（唯一文本化入口；字段不拼串，消费方读结构）。</summary>
        public object ToDiagnostic() => new
        {
            kind = Kind,
            stage = Stage,
            scope = Scope,
            subject = Subject,
            retryClass = RetryClass.ToString(),
            fatalToDevice = FatalToDevice,
            state = State,
            detail = Detail,
        };
    }
}
