using Plate.DslMethod.Model;

namespace Usharp.Syntax;

/// <summary>
/// <c>[FactEntity] task: 任务 | owner=… | lifecycle=… | cascade=…</c> 语法视图。
/// <para>与键身份 <c>[Entity]</c> 正交：本声明答「实体可用需要哪些载体」，<c>[Carrier]</c> 逐条给出载体事实。</para>
/// </summary>
public sealed record UsharpFactEntityDecl(
    string Id,
    string? Display,
    string Owner,
    string Lifecycle,
    string Cascade,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{

    /// <summary>投影单条 <c>[FactEntity]</c>（无名 ⇒ null）。</summary>
    public static UsharpFactEntityDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.FactEntityPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        return new UsharpFactEntityDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOwner),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldLifecycle),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldCascade),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber);
    }
}

/// <summary>
/// <c>[Carrier] task.row: 任务行 | entity=task | place=ur_tasks | key=NodeKey | required=required | probe=row.exists | repair=row.upsert</c>
/// 语法视图：载体是「实体可用」的合取项，必要性由 <c>required=</c> 显式声明。
/// </summary>
public sealed record UsharpCarrierDecl(
    string CarrierId,
    string? Display,
    string Entity,
    string Place,
    string Key,
    string Required,
    string Probe,
    string Repair,
    string Producer,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{

    /// <summary>投影单条 <c>[Carrier]</c>（无名 ⇒ null）。</summary>
    public static UsharpCarrierDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.CarrierPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        return new UsharpCarrierDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldEntity),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldPlace),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldKey),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldRequired),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldProbe),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldRepair),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldProducer),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber);
    }
}

/// <summary>
/// <c>[Criterion] task_residue_clean: 同键重跑前残留清零 | carrier=query:nodesByTask | key={task} | expect=count(...)=0 | on_unknown=visible</c>
/// 语法视图：判据必须携带它读取的载体；<c>⊥</c> 不得折算为通过。
/// </summary>
public sealed record UsharpCriterionDecl(
    string CriterionId,
    string? Display,
    string Carrier,
    string Key,
    string Expect,
    string OnMissing,
    string OnUnknown,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{

    /// <summary>投影单条 <c>[Criterion]</c>（无名 ⇒ null）。</summary>
    public static UsharpCriterionDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.CriterionPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        return new UsharpCriterionDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldCarrier),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldKey),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldExpect),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOnMissing),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldOnUnknown),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber);
    }
}

/// <summary>
/// <c>[Scenario] plan_act_verify_local_llm_test: … | script=… | criteria=a,b | recompute=… | root=unique</c>
/// 语法视图：场景 = 判据集 + 复算命令 + 唯一根因策略。
/// </summary>
public sealed record UsharpScenarioDecl(
    string ScenarioId,
    string? Display,
    string Script,
    IReadOnlyList<string> Criteria,
    string Recompute,
    string Root,
    IReadOnlyList<string> UnparsedLines,
    string SourceFile,
    int LineNumber)
{

    /// <summary>投影单条 <c>[Scenario]</c>（无名 ⇒ null）。</summary>
    public static UsharpScenarioDecl? From(DslDeclaration d)
    {
        if (!UsharpLineReader.IsKind(d, UsharpLanguage.ScenarioPrefix)) return null;
        if (string.IsNullOrWhiteSpace(d.Name)) return null;
        return new UsharpScenarioDecl(
            d.Name.Trim(),
            UsharpLineReader.NullIfEmpty(d.Body),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldScript),
            UsharpFieldReader.List(d, UsharpLanguage.FieldCriteria),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldRecompute),
            UsharpFieldReader.OrEmpty(d, UsharpLanguage.FieldRoot),
            UsharpLineReader.UnparsedLines(d),
            d.SourceFile,
            d.LineNumber);
    }
}
