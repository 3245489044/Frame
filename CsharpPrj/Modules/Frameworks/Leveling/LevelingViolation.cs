#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Leveling;

/// <summary>违规种类（闭集）：新增种类须同时登记 <see cref="LevelingCodes"/> 与处置动作。</summary>
public enum LevelingViolationKind
{
    /// <summary>文件未命中任何级别声明（默认即为错误）。</summary>
    UnclassifiedFile,

    /// <summary>声明冲突：同一文件被同特异度的多条规则判成不同级别。</summary>
    DeclarationConflict,

    /// <summary>反向依赖：高级别代码依赖了低级别代码。</summary>
    ReverseDependency,

    /// <summary>跨级引用：方向合法但跳过中间级别（默认告警）。</summary>
    LevelSkipReference,

    /// <summary>调用越权：调用方级别低于被调用面要求级别。</summary>
    UnauthorizedCall,

    /// <summary>状态/资源被低于其最低级别的调用方触碰。</summary>
    UnauthorizedStateAccess,

    /// <summary>资源未登记最低级别（无法判定 ⇒ 拒绝）。</summary>
    UnregisteredResource,

    /// <summary>运行期无级别上下文（调用方未声明级别）。</summary>
    CallerUnclassified,

    /// <summary>按边豁免生效（计数用途，默认告警）。</summary>
    WaiverApplied,

    /// <summary>全局逃生阀生效（计数用途，默认告警；不允许静默放行）。</summary>
    EscapeHatchApplied,

    /// <summary>声明指向的目录在磁盘上不存在（规则腐烂）。</summary>
    DeclarationTargetMissing,
}

/// <summary>严重度：<see cref="Error"/> 可拦截；<see cref="Warning"/> 只记录。</summary>
public enum LevelingSeverity
{
    /// <summary>违约，必须修复。</summary>
    Error,

    /// <summary>可见性告警，不拦截。</summary>
    Warning,
}

/// <summary>违规结构码（单一真源，门禁与运行期共用）。</summary>
public static class LevelingCodes
{
    public const string UnclassifiedFile = "G-001";
    public const string DeclarationConflict = "G-002";
    public const string ReverseDependency = "G-003";
    public const string LevelSkipReference = "G-004";
    public const string UnauthorizedCall = "G-005";
    public const string UnauthorizedStateAccess = "G-006";
    public const string UnregisteredResource = "G-007";
    public const string CallerUnclassified = "G-008";
    public const string WaiverApplied = "G-009";
    public const string EscapeHatchApplied = "G-010";
    public const string DeclarationTargetMissing = "G-011";

    /// <summary>结构码 → 种类（诊断侧反查；新增种类须同步）。</summary>
    public static LevelingViolationKind KindOf(string code) => code switch
    {
        UnclassifiedFile => LevelingViolationKind.UnclassifiedFile,
        DeclarationConflict => LevelingViolationKind.DeclarationConflict,
        ReverseDependency => LevelingViolationKind.ReverseDependency,
        LevelSkipReference => LevelingViolationKind.LevelSkipReference,
        UnauthorizedCall => LevelingViolationKind.UnauthorizedCall,
        UnauthorizedStateAccess => LevelingViolationKind.UnauthorizedStateAccess,
        UnregisteredResource => LevelingViolationKind.UnregisteredResource,
        CallerUnclassified => LevelingViolationKind.CallerUnclassified,
        WaiverApplied => LevelingViolationKind.WaiverApplied,
        EscapeHatchApplied => LevelingViolationKind.EscapeHatchApplied,
        DeclarationTargetMissing => LevelingViolationKind.DeclarationTargetMissing,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "未登记的违规码"),
    };
}

/// <summary>
/// 一条分级违规（判据载体 = 结构事实）：<see cref="RuleId"/> 指出**哪条规则**，
/// <see cref="File"/> + <see cref="Line"/> 给出**可跳转坐标**（运行期违规 <see cref="Line"/>=0）。
/// <para>纪律：<see cref="Detail"/> 只承载可复算事实（级别、规则、差值），禁止动机/收益叙述。</para>
/// </summary>
public sealed record LevelingViolation(
    string Code,
    LevelingViolationKind Kind,
    LevelingSeverity Severity,
    string RuleId,
    string? File,
    int Line,
    string Detail,
    Level? Level = null)
{
    /// <summary>坐标文本：<c>file:line</c>；无行号时退化为文件；无文件时给占位。</summary>
    public string Location => string.IsNullOrEmpty(File)
        ? "(no-file)"
        : Line > 0 ? $"{File}:{Line}" : File;

    /// <summary>单行文本（日志/门禁输出统一格式）。</summary>
    public override string ToString()
        => $"{Code} [{RuleId}] {Location} {Detail}";
}

/// <summary>分级违规异常（携带全部违规，供上层一次性呈现）。</summary>
public sealed class LevelingViolationException : InvalidOperationException
{
    /// <summary>本次判定的全部违规（至少一条）。</summary>
    public IReadOnlyList<LevelingViolation> Violations { get; }

    /// <summary>由单条违规构造。</summary>
    public LevelingViolationException(LevelingViolation violation)
        : this(new[] { violation })
    {
    }

    /// <summary>由违规集合构造；<paramref name="message"/> 为空时自动汇总。</summary>
    public LevelingViolationException(IReadOnlyList<LevelingViolation> violations, string? message = null)
        : base(message ?? Compose(violations))
    {
        Violations = violations ?? throw new ArgumentNullException(nameof(violations));
    }

    private static string Compose(IReadOnlyList<LevelingViolation> violations)
        => violations.Count == 0
            ? "分级违规"
            : string.Join("；", violations.Select(static v => v.ToString()));
}
