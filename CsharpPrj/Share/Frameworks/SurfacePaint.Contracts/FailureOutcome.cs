#nullable enable

namespace SurfacePaint.Contracts;

/// <summary>判定 → 三态动作（U-4）：ExitOutcome 的唯一动作域。</summary>
public enum OutletAction
{
    /// <summary>中止（启动失败/整单元不可继续）。</summary>
    Abort,

    /// <summary>跳过本单元（其余继续）。</summary>
    SkipUnit,

    /// <summary>降级继续（必须有用户可见降级）。</summary>
    Degrade,

    /// <summary>无失败，继续。</summary>
    Continue,
}

/// <summary>
/// 失败出口（U-4）：契约/门/落笔的失败必须携带动作，禁止只返回 <c>string reason</c>。
/// <para>规则：<see cref="OutletAction.Abort"/> ⇒ 启动失败；<see cref="OutletAction.Degrade"/> ⇒ 可见降级；禁止无动作出口。</para>
/// </summary>
/// <param name="Code">原因码（稳定字符串）。</param>
/// <param name="Action">动作（Abort/SkipUnit/Degrade/Continue）。</param>
/// <param name="Subject">主体（控件/窗口/单元）。</param>
/// <param name="Detail">附加事实（可空）。</param>
public readonly record struct FailureOutcome(string Code, OutletAction Action, string Subject, string? Detail = null)
{
    /// <summary>是否必须中止。</summary>
    public bool IsAbort => Action == OutletAction.Abort;

    /// <summary>是否带用户可见降级。</summary>
    public bool IsDegrade => Action == OutletAction.Degrade;

    /// <summary>中止。</summary>
    public static FailureOutcome Abort(string code, string subject, string? detail = null)
        => new(code, OutletAction.Abort, subject, detail);

    /// <summary>跳过单元。</summary>
    public static FailureOutcome SkipUnit(string code, string subject, string? detail = null)
        => new(code, OutletAction.SkipUnit, subject, detail);

    /// <summary>降级继续。</summary>
    public static FailureOutcome Degrade(string code, string subject, string? detail = null)
        => new(code, OutletAction.Degrade, subject, detail);

    /// <summary>单行证据。</summary>
    public override string ToString()
        => string.IsNullOrEmpty(Detail)
            ? $"{Code}:{Action}:{Subject}"
            : $"{Code}:{Action}:{Subject}:{Detail}";
}
