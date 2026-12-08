using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>一条命令 op：<c>op &lt;name&gt; | intent=… | handler=… | projector=… | resolver=… | ports=a,b</c>。</summary>
public sealed record UsharpCommandOpDecl(
    string Action, string Op, string? Intent, string? Handler, string? Projector,
    string? Resolver, IReadOnlyList<string> Ports, string? Model = null)
{
    /// <summary>op 所在原始续行行号（0 = 未映射）。</summary>
    public int LineNumber { get; init; }
}

/// <summary>一条键配方：<c>key op=&lt;op&gt; | name=… | family=… | surface=… | required=true | chain=a,b</c>。</summary>
public sealed record UsharpCommandKeyDecl(
    string Action, string Op, string Name, string Family, string Surface,
    bool Required, IReadOnlyList<string> Chain)
{
    /// <summary>required= 缺省/合法/非法；缺省为 true，非法时 <see cref="Required"/> 为 false（不得把垃圾当 true），Gate 同时报错。</summary>
    public UsharpFieldState RequiredState { get; init; } = UsharpFieldState.Valid;

    /// <summary>required= 原文。</summary>
    public string? RequiredRaw { get; init; }

    /// <summary>key 行原始行号（0 = 未映射）。</summary>
    public int LineNumber { get; init; }
}

/// <summary>
/// <c>[Command] &lt;action&gt;: channel=… | default=… | fallback=… | ports=a,b</c> 语法视图。
/// 续行：<c>op &lt;name&gt; | …</c> / <c>key op=&lt;op&gt; | …</c>（扁平，一行一事实）。
/// </summary>
public sealed record UsharpCommandDecl(
    string Action, string? Channel, string? DefaultOp, string? FallbackOp,
    IReadOnlyList<string> Ports, IReadOnlyList<UsharpCommandOpDecl> Ops,
    IReadOnlyList<UsharpCommandKeyDecl> Keys,
    IReadOnlyList<string> UnparsedLines, string SourceFile, int LineNumber)
{
    /// <summary>字段袋坏段/重复键及头字段重复（不改变既有后写/首个 winner）。</summary>
    public IReadOnlyList<UsharpFieldIssue> FieldIssues { get; init; } = Array.Empty<UsharpFieldIssue>();

    /// <summary>无法解析整行的原始行号（与 <see cref="UsharpCommandDecl.UnparsedLines"/> 同序）。</summary>
    public IReadOnlyList<int> UnparsedLineNumbers { get; init; } = Array.Empty<int>();

    /// <summary>投影单条 <c>[Command]</c>（无名 ⇒ null）。</summary>
    public static UsharpCommandDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.CommandPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        var ops = new List<UsharpCommandOpDecl>();
        var keys = new List<UsharpCommandKeyDecl>();
        var unparsed = new List<string>();
        var unparsedNumbers = new List<int>();
        var issues = UsharpLineReader.DuplicateHeaderFields(d).ToList();
        var action = d.Name.Trim();

        for (var index = 0; index < d.Continuation.Count; index++)
        {
            var lineNumber = d.ContinuationLineAt(index);
            var line = (d.Continuation[index] ?? string.Empty).Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            var parts = UsharpLineReader.SplitParts(line);
            var head = parts[0];
            var bag = UsharpLineReader.ParseFieldBagStrict(parts, 1, StringComparer.OrdinalIgnoreCase);
            var fields = bag.Fields;

            if (UsharpLineReader.TryHead(head, "op", out var opName))
            {
                UsharpLineReader.CollectBagIssues(bag, lineNumber, issues);
                ops.Add(new UsharpCommandOpDecl(
                    action, opName,
                    UsharpLineReader.Get(fields, "intent"),
                    UsharpLineReader.Get(fields, "handler"),
                    UsharpLineReader.Get(fields, "projector"),
                    UsharpLineReader.Get(fields, "resolver"),
                    UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "ports")),
                    UsharpLineReader.NullIfEmpty(UsharpLineReader.Get(fields, "model")))
                { LineNumber = lineNumber });
                continue;
            }

            if (UsharpLineReader.TryHead(head, "key", out var keyHead))
            {
                var keyHeadBag = UsharpLineReader.ParseFieldBagStrict(new[] { keyHead }, 0, StringComparer.OrdinalIgnoreCase);
                var keyHeadFields = keyHeadBag.Fields;
                UsharpLineReader.CollectBagIssues(bag, lineNumber, issues);
                // keyHead 本身是 `key <name>` 而非字段段；只收集其中可能内嵌的重复 op=，勿把 key 头误报坏段。
                foreach (var duplicate in keyHeadBag.DuplicateKeys)
                    issues.Add(new UsharpFieldIssue(duplicate, null, lineNumber,
                        UsharpFieldIssueKind.DuplicateKey));
                var op = UsharpLineReader.Get(keyHeadFields, "op")
                         ?? UsharpLineReader.Get(fields, "op") ?? string.Empty;
                var name = UsharpLineReader.Get(fields, "name") ?? string.Empty;
                var family = UsharpLineReader.Get(fields, "family") ?? string.Empty;
                var surface = UsharpLineReader.Get(fields, "surface") ?? "Storage";
                if (name.Length == 0 || family.Length == 0)
                {
                    unparsed.Add(line);
                    unparsedNumbers.Add(lineNumber);
                    continue;
                }
                var requiredRaw = fields.TryGetValue("required", out var rawRequired) ? rawRequired : null;
                var required = UsharpLineReader.ParseBoolField(requiredRaw, UsharpBoolLexicon.NumericYes);
                if (required.IsInvalid)
                    issues.Add(new UsharpFieldIssue("required", requiredRaw, lineNumber,
                        UsharpFieldIssueKind.InvalidValue));
                keys.Add(new UsharpCommandKeyDecl(
                    action, op, name, family, surface,
                    required.Value ?? required.IsMissing,
                    UsharpLineReader.SplitList(UsharpLineReader.Get(fields, "chain")))
                {
                    RequiredState = required.State,
                    RequiredRaw = requiredRaw,
                    LineNumber = lineNumber,
                });
                continue;
            }

            unparsed.Add(line);
            unparsedNumbers.Add(lineNumber);
        }

        return new UsharpCommandDecl(
            action,
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, "channel")),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, "default")),
            UsharpLineReader.NullIfEmpty(UsharpFieldReader.Field(d, "fallback")),
            UsharpLineReader.SplitList(UsharpFieldReader.Field(d, "ports")),
            ops, keys, unparsed, d.SourceFile, d.LineNumber)
        {
            FieldIssues = issues,
            UnparsedLineNumbers = unparsedNumbers,
        };
    }
}
