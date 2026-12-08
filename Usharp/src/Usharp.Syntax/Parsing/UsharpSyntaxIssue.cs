namespace Usharp.Syntax;

/// <summary>
/// 语法层坏事实类别（A5 单类型口径）：把既有 4 种结构 / 5 个类型名归一到同一枚举。
/// <para>
/// 与既有 <see cref="UsharpFieldIssueKind"/> 的对应：
/// <see cref="UnparsedSegment"/> ↔ <see cref="UsharpFieldIssueKind.UnparsedSegment"/>；
/// <see cref="DuplicateKey"/> ↔ <see cref="UsharpFieldIssueKind.DuplicateKey"/>；
/// <see cref="InvalidValue"/> ↔ <see cref="UsharpFieldIssueKind.InvalidValue"/>；
/// <see cref="UnrecognizedRow"/> / <see cref="MissingRequired"/> 为坏行形状 / 缺必填的统一码位，
/// 供 B2/B3 投影器收口；B1 阶段既有读取方继续走旧包装类型，行为不变。
/// </para>
/// </summary>
public enum UsharpIssueKind
{
    /// <summary>段/行无法归位（无 <c>=</c>、键空、裸字段名等）。</summary>
    UnparsedSegment,

    /// <summary>同一头字段/续行字段重复声明（winner 既有口径：首个）。</summary>
    DuplicateKey,

    /// <summary>在场但值非法（类型解析失败、受控词越界等）。</summary>
    InvalidValue,

    /// <summary>行形状未被任何已声明行规格识别（B3 行分派表收口）。</summary>
    UnrecognizedRow,

    /// <summary>必填字段缺失（B2 字段规格收口）。</summary>
    MissingRequired,
}

/// <summary>
/// 语法层统一坏事实（A5）：一条不可归位的行 / 一个非法或重复的字段。
/// <para>
/// 公开形状保持最小化：<see cref="Kind"/> 类别、<see cref="Field"/> 字段名（行级坏事实可为 null）、
/// <see cref="Raw"/> 原始行原文、<see cref="Line"/> 行号（缺失回退声明头）。
/// 既有 <see cref="UsharpFieldIssue"/> / <see cref="UsharpLineIssue"/> 保留为兼容包装，
/// 可与本类型互转；B1 不删除任何旧字段，外部消费者零改动。
/// </para>
/// </summary>
/// <param name="Kind">坏事实类别。</param>
/// <param name="Field">归属字段名；行级不可归位为 null。</param>
/// <param name="Raw">原始行/段原文（已 Trim）。</param>
/// <param name="Line">行号（缺失时由调用方回退声明头行号）。</param>
public sealed record UsharpSyntaxIssue(UsharpIssueKind Kind, string? Field, string Raw, int Line)
{
    /// <summary>由既有 <see cref="UsharpFieldIssue"/> 归一（类别映射到 <see cref="UsharpIssueKind"/>）。</summary>
    public static UsharpSyntaxIssue FromField(UsharpFieldIssue issue)
    {
        var kind = issue.Kind switch
        {
            UsharpFieldIssueKind.DuplicateKey => UsharpIssueKind.DuplicateKey,
            UsharpFieldIssueKind.InvalidValue => UsharpIssueKind.InvalidValue,
            _ => UsharpIssueKind.UnparsedSegment,
        };
        return new UsharpSyntaxIssue(kind, issue.Field, issue.Raw ?? string.Empty, issue.LineNumber);
    }

    /// <summary>由既有行级 <see cref="UsharpLineIssue"/> 归一（无字段归属，类别记为 <see cref="UsharpIssueKind.UnparsedSegment"/>）。</summary>
    public static UsharpSyntaxIssue FromLine(UsharpLineIssue issue)
        => new(UsharpIssueKind.UnparsedSegment, null, issue.Text, issue.LineNumber);

    /// <summary>转回既有 <see cref="UsharpFieldIssue"/>（兼容包装；类别枚举映射回 <see cref="UsharpFieldIssueKind"/>）。</summary>
    public UsharpFieldIssue ToFieldIssue()
    {
        var kind = Kind switch
        {
            UsharpIssueKind.DuplicateKey => UsharpFieldIssueKind.DuplicateKey,
            UsharpIssueKind.InvalidValue => UsharpFieldIssueKind.InvalidValue,
            _ => UsharpFieldIssueKind.UnparsedSegment,
        };
        return new UsharpFieldIssue(Field ?? string.Empty, Raw, Line, kind);
    }
}
