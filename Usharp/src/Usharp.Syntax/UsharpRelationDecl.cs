using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// <c>[Relation] &lt;operationId&gt;: &lt;显示名&gt; | edge=… | src=… | tgt=… | flow=… | namespace=…</c> 语法视图。
/// <para>只装声明事实：边类型/端点/编排流/作用域轴的合法性由闸A（<c>UsharpRelationGate</c>）裁决；
/// 运行期由 <c>RelationPlanCatalog</c> 解析，禁调用方传裸 <c>refType</c>。</para>
/// </summary>
public sealed record UsharpRelationDecl(
    string OperationId,
    string? Display,
    string Edge,
    string Source,
    string Target,
    string Flow,
    string Namespace,
    IReadOnlyList<string> Exists,
    string Duplicate,
    string OnMissing,
    string Arity,
    string Intent,
    string? Emit,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber,
    string Container = "",
    string OnMismatch = "",
    string Provision = "")
{

    /// <summary>投影单条 <c>[Relation]</c>（无名 ⇒ null；未知续行进 <see cref="UnparsedLines"/>）。</summary>
    public static UsharpRelationDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.RelationPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        return new UsharpRelationDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldEdge),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldSrc),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldTgt),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldFlow),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldNamespace),
            UsharpFieldReader.List(d, UsharpLanguage.FieldExists),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldDuplicate),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOnMissing),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldArity),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldIntent),
            UsharpFieldReader.Text(d, UsharpLanguage.FieldEmit),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber,
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldContainer),
            UsharpFieldReader.OrEmpty(d, "on_mismatch"),
            UsharpFieldReader.OrEmpty(d, "provision"));
    }
}

/// <summary>
/// <c>[Invariant] &lt;id&gt;: &lt;显示名&gt; | kind=… | edge=… | on_violation=… | scope=…</c> 语法视图。
/// </summary>
public sealed record UsharpInvariantDecl(
    string InvariantId,
    string? Display,
    string Kind,
    string Edge,
    string OnViolation,
    string? Scope,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber,
    IReadOnlyList<string>? Pre = null,
    IReadOnlyList<string>? Post = null,
    string Posture = "")
{

    /// <summary>投影单条 <c>[Invariant]</c>（无名 ⇒ null）。</summary>
    public static UsharpInvariantDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.InvariantPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        return new UsharpInvariantDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldKind),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldEdge),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOnViolation),
            UsharpFieldReader.Text(d, UsharpLanguage.FieldScope),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber,
            UsharpFieldReader.List(d, UsharpLanguage.FieldGuardPre, ',', ';'),
            UsharpFieldReader.List(d, UsharpLanguage.FieldGuardPost, ',', ';'),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldPosture));
    }
}

/// <summary>
/// <c>[Derive] &lt;id&gt;: &lt;显示名&gt; | from=… | to=… | via=e1,e2 | op=chain | normalize=… | order=… | empty=…</c> 语法视图。
/// </summary>
public sealed record UsharpDeriveDecl(
    string DeriveId,
    string? Display,
    string From,
    string To,
    IReadOnlyList<string> Via,
    string Op,
    string Normalize,
    string Order,
    IReadOnlyList<string> Empty,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{

    /// <summary>投影单条 <c>[Derive]</c>（无名 ⇒ null；<c>via</c> 保声明序 = 路径序）。</summary>
    /// <remarks>方法名用 <c>FromDeclaration</c>：记录已有 <c>From</c> 属性（派生起点），二者不得同名。</remarks>
    public static UsharpDeriveDecl? FromDeclaration(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.DerivePrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;

        return new UsharpDeriveDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldFrom),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldTo),
            UsharpFieldReader.List(d, UsharpLanguage.FieldVia),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOp),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldNormalize),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOrder),
            UsharpFieldReader.List(d, UsharpLanguage.FieldEmpty),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber);
    }
}
