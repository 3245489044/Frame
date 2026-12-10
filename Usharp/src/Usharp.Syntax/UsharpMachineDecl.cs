using System;
using System.Collections.Generic;
using System.Linq;
using Plate.DslMethod.Model;
using Plate.DslMethod.Parsing;

namespace Usharp.Syntax;

/// <summary>
/// 一条状态机迁移（<c>transition from=… | event=… | to=… [| step=…] [| guard=…] [| priority=…] [| internal=…]</c>）。
/// <para>只承载**类型级**事实：不出现实例键 / 当前态 / 已完成步骤。</para>
/// </summary>
public sealed record UsharpMachineTransition(
    string From,
    string Event,
    string To,
    string? Step,
    string? Guard,
    int Priority,
    bool Internal,
    int LineNumber);

/// <summary>
/// <c>[Machine] &lt;id&gt;: over=&lt;SpaceId&gt; | version=&lt;n&gt; | initial=&lt;State&gt; | terminal=&lt;S1,S2&gt;</c>
/// 的语法视图（类型级状态机定义；实例状态不进声明）。
/// </summary>
public sealed record UsharpMachineDecl(
    string MachineId,
    string? OverSpaceId,
    int? Version,
    string Initial,
    string Authority,
    string Impl,
    IReadOnlyList<string> Terminal,
    IReadOnlyList<UsharpMachineTransition> Transitions,
    IReadOnlyList<string> UnknownFieldKeys,
    IReadOnlyList<UsharpLineIssue> UnparsedLineIssues,
    string SourceFile,
    int LineNumber)
{
    /// <summary>头字段合法集（<c>over/version/initial/terminal/authority/impl</c>）。</summary>
    public static readonly IReadOnlyList<string> HeaderFields =
        new[]
        {
            UsharpLanguage.FieldOver, UsharpLanguage.FieldVersion, UsharpLanguage.FieldInitial, UsharpLanguage.FieldTerminal,
            UsharpLanguage.MachineFieldAuthority, UsharpLanguage.MachineFieldImpl,
        };

    /// <summary>外部权威机（拓扑不在声明面：只登记可解析引用，禁复制第二拓扑）。</summary>
    public bool IsExternal => string.Equals(Authority, "external", StringComparison.OrdinalIgnoreCase);

    /// <summary>迁移行合法字段集。</summary>
    public static readonly IReadOnlyList<string> TransitionFields = new[]
    {
        UsharpLanguage.FieldFrom,
        UsharpLanguage.FieldEvent,
        UsharpLanguage.FieldTo,
        UsharpLanguage.FieldStep,
        UsharpLanguage.FieldTransitionGuard,
        UsharpLanguage.FieldPriority,
        UsharpLanguage.FieldInternal,
    };

    /// <summary>
    /// 实例字段禁集（出现在头字段或迁移行字段即视为「把实例状态塞进定义」）。
    /// <para>载体 = 结构事实（字段名），不读执行者叙述。</para>
    /// </summary>
    public static readonly IReadOnlyList<string> ForbiddenFields = new[]
    {
        "current", "currentstate", "currentstep", "currentstatus", "statevalue",
        "taskkey", "turnid", "conversationid", "completedsteps", "retrycount", "instanceversion",
    };

    public static UsharpMachineDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.MachinePrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var over = UsharpFieldReader.Field(d, UsharpLanguage.FieldOver);
        var versionRaw = UsharpFieldReader.Field(d, UsharpLanguage.FieldVersion);
        var initial = UsharpFieldReader.Field(d, UsharpLanguage.FieldInitial);
        var authority = (UsharpFieldReader.Field(d, UsharpLanguage.MachineFieldAuthority) ?? "declared").Trim();
        var impl = UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, UsharpLanguage.MachineFieldImpl)) ?? string.Empty;
        var terminal = UsharpLineReader.SplitList(UsharpFieldReader.Field(d, UsharpLanguage.FieldTerminal), ',');

        int? version = null;
        if (!string.IsNullOrWhiteSpace(versionRaw) && int.TryParse(versionRaw.Trim(), out var parsed))
            version = parsed;

        var unknown = new List<string>();
        foreach (var field in d.Fields)
        {
            if (HeaderFields.Contains(field.Key, StringComparer.OrdinalIgnoreCase)) continue;
            // DslParser 会把缩进续行的 k=v 也合并进 Fields（如 "transition from" 与 event/to）——
            // 迁移行字段归 Transitions（由 Continuation 解析），此处只判真正的头字段污染。
            if (TransitionFields.Contains(field.Key, StringComparer.OrdinalIgnoreCase)) continue;
            if (field.Key.StartsWith(UsharpLanguage.MachineRowMarker, StringComparison.OrdinalIgnoreCase)) continue;
            unknown.Add(field.Key);
        }

        var transitions = new List<UsharpMachineTransition>();
        var unparsed = new List<UsharpLineIssue>();
        foreach (var (text, lineNumber) in UsharpRowScanner.Scan(d))
        {
            if (!UsharpLanguage.TryReadMachineRowMarker(text, out var rest))
            {
                unparsed.Add(new UsharpLineIssue(text, lineNumber));
                continue;
            }

            string? from = null, evt = null, to = null, step = null, guard = null;
            var priority = 0;
            var @internal = false;
            var shapeOk = true;

            foreach (var segment in UsharpLineReader.SplitParts(rest))
            {
                if (segment.Length == 0) continue;
                var pair = FieldParser.TryParsePart(segment);
                if (pair is null)
                {
                    shapeOk = false;
                    continue;
                }

                var key = pair.Value.Key;
                var value = pair.Value.Value;
                if (!TransitionFields.Contains(key, StringComparer.OrdinalIgnoreCase))
                {
                    unknown.Add(key);
                    continue;
                }

                switch (key.ToLowerInvariant())
                {
                    case "from": from = UsharpLineReader.NullIfEmpty(value); break;
                    case "event": evt = UsharpLineReader.NullIfEmpty(value); break;
                    case "to": to = UsharpLineReader.NullIfEmpty(value); break;
                    case "step": step = UsharpLineReader.NullIfEmpty(value); break;
                    case "guard": guard = UsharpLineReader.NullIfEmpty(value); break;
                    case "priority":
                        if (!int.TryParse(value, out priority)) shapeOk = false;
                        break;
                    case "internal":
                        if (!bool.TryParse(value, out @internal)) shapeOk = false;
                        break;
                }
            }

            if (!shapeOk || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(evt) || string.IsNullOrWhiteSpace(to))
            {
                unparsed.Add(new UsharpLineIssue(text, lineNumber));
                continue;
            }

            transitions.Add(new UsharpMachineTransition(from!, evt!, to!, step, guard, priority, @internal, lineNumber));
        }

        return new UsharpMachineDecl(
            d.Name,
            UsharpLineReader.NullIfEmpty(over),
            version,
            (initial ?? string.Empty).Trim(),
            authority,
            impl,
            terminal,
            transitions,
            unknown.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            unparsed,
            d.SourceFile,
            d.LineNumber);
    }
}
