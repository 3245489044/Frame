using System;
using System.Collections.Generic;
using Plate.DslMethod.Model;
using Plate.DslMethod.Parsing;

namespace Usharp.Syntax;


/// <summary>
/// <c>[Fragment] &lt;id&gt;: kind=… | in=… | out=… [| machine=…] [| effect=…] [| read=…] [| write=…]</c>
/// 的语法视图：node / task / history / turn 的**声明式基础片段**。
/// <para>
/// 组合算子（串联 <c>∘</c> / 条件 / 分派 / 迭代 / 状态 / 决策 / 映射）落在既有语言单元上：
/// <c>[Flow] step|~subflow|connects|in|out</c>、<c>[Branch]/[Switch]/[Region]</c>、<c>[Machine]</c>、<c>[Matrix]</c>、<c>[Call] in/out</c>。
/// 本记录只装片段自身事实；组合合法性与端口闭合由闸A 校验（<c>US1301–US1304</c>）。
/// </para>
/// </summary>
public sealed record UsharpFragmentDecl(
    string FragmentId,
    string Kind,
    IReadOnlyList<string> InPorts,
    IReadOnlyList<string> OutPorts,
    string? MachineId,
    string? Effect,
    string? Read,
    string? Write,
    string? Component,
    string? ExpectedRaw,
    int? Expected,
    IReadOnlyList<string> UnparsedLines,
    IReadOnlyList<string> UnknownFields,
    string SourceFile,
    int LineNumber)
{
    /// <summary>头字段合法集（<c>kind/in/out/machine/effect/read/write/component/expected</c>）。</summary>
    public static readonly IReadOnlyList<string> HeaderFields = new[]
    {
        UsharpLanguage.FragmentFieldKind,
        UsharpLanguage.FieldInBindings,
        UsharpLanguage.FieldOutBindings,
        UsharpLanguage.FragmentFieldMachine,
        UsharpLanguage.FragmentFieldEffect,
        UsharpLanguage.FragmentFieldRead,
        UsharpLanguage.FragmentFieldWrite,
        UsharpLanguage.FragmentFieldComponent,
        UsharpLanguage.FragmentFieldExpected,
    };

    /// <summary>实例字段禁集（片段只允许类型级事实；实例状态归状态内核）。</summary>
    public static readonly IReadOnlyList<string> ForbiddenFields = new[]
    {
        "current", "currentstate", "currentstep", "taskkey", "turnid", "conversationid", "completedsteps",
    };

    /// <summary>投影单条 <c>[Fragment]</c>（无名 ⇒ null）。</summary>
    public static UsharpFragmentDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.FragmentPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var unparsed = new List<string>();
        foreach (var raw in d.Continuation)
        {
            var line = (raw ?? string.Empty).Trim();
            if (line.Length > 0 && line[0] != '#') unparsed.Add(line);
        }

        // 未知头字段（结构事实）：闸A 据此判「形态非法」与「实例字段禁则」。
        var unknown = new List<string>();
        foreach (var field in d.Fields)
        {
            var key = (field.Key ?? string.Empty).Trim();
            if (key.Length == 0) continue;
            if (HeaderFields.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            unknown.Add(key);
        }

        var expectedRaw = UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldExpected));
        int? expected = null;
        if (expectedRaw is not null && int.TryParse(expectedRaw, out var parsedExpected)) expected = parsedExpected;

        return new UsharpFragmentDecl(
            d.Name.Trim(),
            (UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldKind) ?? string.Empty).Trim(),
            UsharpLineReader.SplitList(UsharpFieldReader.Field(d, UsharpLanguage.FieldInBindings)),
            UsharpLineReader.SplitList(UsharpFieldReader.Field(d, UsharpLanguage.FieldOutBindings)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldMachine)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldEffect)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldRead)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldWrite)),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.FragmentFieldComponent)),
            expectedRaw,
            expected,
            unparsed,
            unknown.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            d.SourceFile,
            d.LineNumber);
    }
}