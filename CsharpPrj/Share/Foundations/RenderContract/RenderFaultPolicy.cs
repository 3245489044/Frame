#nullable enable

using System;
using System.IO;
using System.Reflection;

namespace Share.RenderContract;

/// <summary>
/// 渲染失败分级（L3 的唯一分级）：可降级 / 结构错误 / 致命。
/// <para>分级不是「严重程度排序」，而是「出口选择」：<see cref="Degradable"/> 走区域空态 + 原因码，
/// <see cref="Structural"/> 与 <see cref="Fatal"/> 一律硬失败。取消不是失败分级的一档（见
/// <see cref="RenderFaultPolicy.IsCancellation"/>），调用点必须先原样重抛。</para>
/// </summary>
public enum RenderFaultGrade
{
    /// <summary>读面不可用/单区 producer 失败：可降级且必须携带原因码。</summary>
    Degradable = 0,

    /// <summary>声明/容器身份/模型计划结构非法：硬失败，重渲染不可修。</summary>
    Structural = 1,

    /// <summary>进程级致命错误：硬失败，不做任何降级。</summary>
    Fatal = 2,
}

/// <summary>
/// 失败出口（**只有两个**）：硬失败 / 降级。
/// <para>三条历史策略（初始化 fail-fast 重抛、刷新 <c>RenderOutput.Failed</c>、场景发布 <c>LogOnce+false</c>）
/// 收敛到这里：Structural/Fatal → <see cref="HardFail"/>；Degradable → <see cref="Degrade"/>。</para>
/// </summary>
public enum RenderFaultDisposition
{
    /// <summary>硬失败：原样上抛，由相位边界终止本拍。</summary>
    HardFail = 0,

    /// <summary>降级：产出空态/保持上一帧/不写回，原因码必须可见。</summary>
    Degrade = 1,
}

/// <summary>一次失败裁决（分级 + 出口 + 原因码 + 可见性）。</summary>
/// <param name="Grade">失败分级。</param>
/// <param name="Disposition">出口（硬失败 / 降级）。</param>
/// <param name="ReasonCode">稳定原因码（降级必填；硬失败为诊断码）。</param>
/// <param name="MustBeVisible">是否必须可见化（本策略恒为 true：禁静默）。</param>
public readonly record struct RenderFaultDecision(
    RenderFaultGrade Grade,
    RenderFaultDisposition Disposition,
    string ReasonCode,
    bool MustBeVisible)
{
    /// <summary>是否可继续（仅降级态）。</summary>
    public bool IsDegradable => Disposition == RenderFaultDisposition.Degrade;

    /// <summary>是否必须上抛（结构/致命/取消）。</summary>
    public bool MustPropagate => Disposition == RenderFaultDisposition.HardFail;
}

/// <summary>
/// 相位级原因码前缀（L3）。
/// <para>共享码一律别名 L0 <see cref="RenderReason"/> 的常量，不复制字面量；本类只补 L0 尚未冻结的
/// 失败前缀（P6/P7 与硬失败诊断码）。L0 冻结对应词后，调用点继续读本类别名即可，无需改调用点。</para>
/// </summary>
public static class RenderPhaseReason
{
    /// <summary><c>assembly-mismatch:&lt;符号&gt;</c>：程序集/成员错配（读面不可用，不是渲染缺陷）。</summary>
    public const string AssemblyMismatch = RenderReason.AssemblyMismatch;

    /// <summary><c>read-unavailable:&lt;细节&gt;</c>：数据域/IO 不可用（P2 逐域降级）。</summary>
    public const string ReadUnavailable = RenderReason.ReadUnavailable;

    /// <summary><c>producer-failed:&lt;producer&gt;:&lt;异常类型&gt;</c>：单区 producer 失败（P5 逐区降级）。</summary>
    public const string ProducerFailed = RenderReason.ProducerFailed;

    /// <summary><c>time-stall</c>：时间轴停滞（给了上屏机会但长时间无成功合成）。</summary>
    public const string TimeStall = RenderReason.TimeStall;

    /// <summary><c>delivery-miss</c>：交付缺失（本拍缺少应交付的上屏结果）。</summary>
    public const string DeliveryMiss = RenderReason.DeliveryMiss;

    /// <summary><c>compose-failed:&lt;主体&gt;:&lt;异常类型&gt;</c>：合成本拍无产出（P6 保持上一帧）。</summary>
    public const string ComposeFailed = "compose-failed";

    /// <summary><c>writeback-failed:&lt;主体&gt;:&lt;异常类型&gt;</c>：写回失败（P7 降级为 Failed）。</summary>
    public const string WritebackFailed = "writeback-failed";

    /// <summary><c>structural-fault:&lt;异常类型&gt;</c>：结构错误（硬失败诊断码）。</summary>
    public const string StructuralFault = "structural-fault";

    /// <summary><c>fatal:&lt;异常类型&gt;</c>：进程级致命错误（硬失败诊断码）。</summary>
    public const string Fatal = "fatal";

    /// <summary><c>cancelled</c>：取消（不是失败；必须原样重抛）。</summary>
    public const string Cancelled = "cancelled";
}

/// <summary>
/// 渲染失败分类器（L3 的**唯一失败分级出口**）。
/// <para>
/// 三条历史策略（初始化命令 fail-fast 重抛、刷新路径 <c>RenderOutput.Failed</c>、场景发布 <c>LogOnce+false</c>）
/// 不再各自决定「抛 or 吞」：调用点一律先问本策略——
/// <see cref="RenderFaultDisposition.HardFail"/> 原样上抛，<see cref="RenderFaultDisposition.Degrade"/> 用
/// <see cref="RenderFaultDecision.ReasonCode"/> 产出空态/保持上一帧/不写回。
/// </para>
/// <para>
/// 分类规则（与设计 §6 / 03a §4.2 对齐）：
/// <list type="bullet">
/// <item>程序集错配（<see cref="TypeLoadException"/> / <see cref="MissingMemberException"/> /
/// <see cref="FileNotFoundException"/> / <see cref="FileLoadException"/> / <see cref="BadImageFormatException"/>）
/// ⇒ <see cref="RenderFaultGrade.Degradable"/>，原因码 <c>assembly-mismatch:&lt;符号&gt;</c>；</item>
/// <item>读面 IO（<see cref="IOException"/> / <see cref="UnauthorizedAccessException"/> /
/// <see cref="TimeoutException"/> / <see cref="System.Security.SecurityException"/>）
/// ⇒ <see cref="RenderFaultGrade.Degradable"/>；</item>
/// <item><see cref="InvalidOperationException"/> / <see cref="ArgumentException"/> /
/// <see cref="NotSupportedException"/> 等声明/容器/模型结构错误 ⇒ <see cref="RenderFaultGrade.Structural"/>；</item>
/// <item><see cref="OutOfMemoryException"/> / <see cref="AccessViolationException"/> /
/// <see cref="StackOverflowException"/> / <see cref="InsufficientExecutionStackException"/>
/// ⇒ <see cref="RenderFaultGrade.Fatal"/>；</item>
/// <item>其余异常按相位默认出口：P2/P5/P6/P7 降级，P0/P1/P3/P4 硬失败（见
/// <see cref="RenderPhaseCatalog.DefaultDisposition"/>）。</item>
/// </list>
/// </para>
/// </summary>
public static class RenderFaultPolicy
{
    /// <summary>取消语义（含被包装的取消异常）：必须先于分类判断并原样重抛。</summary>
    public static bool IsCancellation(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException or TaskCanceledException)
                return true;
        }

        return false;
    }

    /// <summary>按相位对异常分级（唯一分级入口）。</summary>
    public static RenderFaultGrade Classify(Exception exception, RenderPhase phase)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var ex = Unwrap(exception);

        // 取消不是失败分级的一档：归结构错误只用于保证出口为硬失败；调用点仍应先经 IsCancellation 重抛。
        if (IsCancellation(ex))
            return RenderFaultGrade.Structural;

        if (ex is OutOfMemoryException
            or AccessViolationException
            or StackOverflowException
            or InsufficientExecutionStackException)
        {
            return RenderFaultGrade.Fatal;
        }

        if (IsAssemblyMismatch(ex))
            return RenderFaultGrade.Degradable;

        if (IsReadSurfaceFault(ex))
            return RenderFaultGrade.Degradable;

        if (IsStructural(ex))
            return RenderFaultGrade.Structural;

        return RenderPhaseCatalog.DefaultDisposition(phase) == RenderFaultDisposition.Degrade
            ? RenderFaultGrade.Degradable
            : RenderFaultGrade.Structural;
    }

    /// <summary>是否可降级（03a §4.2 的 <c>catch (...) when (RenderFaultPolicy.IsDegradable(ex, phase))</c>）。</summary>
    public static bool IsDegradable(Exception exception, RenderPhase phase)
        => Classify(exception, phase) == RenderFaultGrade.Degradable;

    /// <summary>裁决一次失败（分级 + 出口 + 原因码）。</summary>
    /// <param name="exception">捕获到的异常（不得为 null）。</param>
    /// <param name="phase">发生失败的相位。</param>
    /// <param name="subject">失败主体（区域键/端口/通道；可空，空记 <c>-</c>）。</param>
    public static RenderFaultDecision Decide(Exception exception, RenderPhase phase, string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var ex = Unwrap(exception);
        var grade = Classify(ex, phase);
        var disposition = grade == RenderFaultGrade.Degradable
            ? RenderFaultDisposition.Degrade
            : RenderFaultDisposition.HardFail;

        return new RenderFaultDecision(grade, disposition, BuildReason(ex, phase, grade, subject), MustBeVisible: true);
    }

    /// <summary>可降级 ⇒ 返回 true 并给出裁决；否则 false（调用方应原样上抛）。</summary>
    public static bool TryDegrade(
        Exception exception,
        RenderPhase phase,
        string? subject,
        out RenderFaultDecision decision)
    {
        decision = Decide(exception, phase, subject);
        return decision.IsDegradable;
    }

    /// <summary>稳定原因码单点格式化（走 L0 <see cref="RenderReason.Format"/>，禁调用点自拼分隔符）。</summary>
    public static string Code(string prefix, string? subject = null)
        => string.IsNullOrWhiteSpace(subject)
            ? prefix
            : RenderReason.Format(prefix, Sanitize(subject));

    private static string BuildReason(
        Exception ex,
        RenderPhase phase,
        RenderFaultGrade grade,
        string? subject)
    {
        if (IsCancellation(ex))
            return RenderPhaseReason.Cancelled;

        var exceptionType = ex.GetType().Name;

        if (grade == RenderFaultGrade.Fatal)
            return RenderReason.Format(RenderPhaseReason.Fatal, exceptionType);

        if (IsAssemblyMismatch(ex))
            return RenderReason.Format(RenderPhaseReason.AssemblyMismatch, SymbolOf(ex));

        if (grade == RenderFaultGrade.Structural)
            return RenderReason.Format(RenderPhaseReason.StructuralFault, exceptionType);

        if (IsReadSurfaceFault(ex))
            return RenderReason.Format(RenderPhaseReason.ReadUnavailable, exceptionType);

        return phase switch
        {
            RenderPhase.Gather => RenderReason.Format(RenderPhaseReason.ReadUnavailable, exceptionType),
            RenderPhase.Project => RenderReason.Format(
                RenderPhaseReason.ProducerFailed,
                Sanitize(subject) + RenderReason.Separator + exceptionType),
            RenderPhase.ComposePresent => RenderReason.Format(
                RenderPhaseReason.ComposeFailed,
                Sanitize(subject) + RenderReason.Separator + exceptionType),
            RenderPhase.Writeback => RenderReason.Format(
                RenderPhaseReason.WritebackFailed,
                Sanitize(subject) + RenderReason.Separator + exceptionType),
            _ => RenderReason.Format(RenderPhaseReason.StructuralFault, exceptionType),
        };
    }

    private static Exception Unwrap(Exception exception)
    {
        var current = exception;
        while (true)
        {
            switch (current)
            {
                case TargetInvocationException { InnerException: { } invocationInner } when !ReferenceEquals(invocationInner, current):
                    current = invocationInner;
                    continue;
                case TypeInitializationException { InnerException: { } typeInitInner } when !ReferenceEquals(typeInitInner, current):
                    current = typeInitInner;
                    continue;
                case AggregateException { InnerExceptions.Count: 1 } aggregate:
                    current = aggregate.InnerExceptions[0];
                    continue;
                default:
                    return current;
            }
        }
    }

    private static bool IsAssemblyMismatch(Exception ex)
        => ex is TypeLoadException
            or MissingMemberException
            or FileNotFoundException
            or FileLoadException
            or BadImageFormatException;

    private static bool IsReadSurfaceFault(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or TimeoutException
            or System.Security.SecurityException;

    private static bool IsStructural(Exception ex)
        => ex is InvalidOperationException
            or ArgumentException
            or NotSupportedException
            or FormatException
            or InvalidDataException
            or InvalidCastException
            or KeyNotFoundException;

    private static string SymbolOf(Exception ex) => ex switch
    {
        TypeLoadException { TypeName: { Length: > 0 } typeName } => typeName,
        // MissingMemberException.ClassName/MemberName 在 .NET 是 protected ⇒ 不可读；
        // 原因码只需要稳定符号，落回 _ 分支的 ex.GetType().Name（MissingMethodException/MissingFieldException）。
        FileNotFoundException { FileName: { Length: > 0 } fileName } => fileName,
        FileLoadException { FileName: { Length: > 0 } fileName } => fileName,
        BadImageFormatException { FileName: { Length: > 0 } fileName } => fileName,
        _ => ex.GetType().Name,
    };

    private static string Sanitize(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject))
            return "-";

        return subject.Trim().Replace(RenderReason.Separator, '/');
    }
}
