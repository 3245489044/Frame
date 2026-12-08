namespace Usharp.Syntax;

/// <summary>
/// B2 纯 schema 声明的字段规格目录：每个声明把「字段名 + 姿态 + 词表/分隔符」登记一次，
/// 投影器经 <see cref="UsharpFieldReader"/> 统一读取，不再逐字段手写取值样板。
/// <para>目录只服务头字段读取；续行坏行集合仍由各声明既有路径收集（B3 行分派表统一施加）。</para>
/// </summary>
public static class UsharpDeclCatalog
{
    /// <summary>[Segment] 字段规格（group/target 双兼容键由投影器兜底；order/band/allow_empty 为三态字段）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Segment = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldGroup, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldTarget, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldOrder, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldBand, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldWhen, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldRequirement, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldAllowEmpty, UsharpFieldType.Bool, UsharpBoolLexicon.OnOff),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldAliases, UsharpFieldType.List, Separators: new[] { ',', ' ' }),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldToggle, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldProvider, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldExpand, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldField, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.SegmentFieldType, UsharpFieldType.Enum, Allowed: UsharpLanguage.SegmentTypes),
    };

    /// <summary>[ReadModel] 字段规格（ttl 非正整数由投影器判 Invalid；source 逗号或 <c>+</c> 分隔）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> ReadModel = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldSource, UsharpFieldType.List, Separators: new[] { ',', '+' }),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldVersion, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldTtl, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldProjector, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldArgs, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ReadModelFieldFields, UsharpFieldType.List),
    };

    /// <summary>[NameSpace] 字段规格（prefix 空串可合法，故为 Text 而非 TextOrNull）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> NameSpace = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldPrefix, UsharpFieldType.Text),
    };

    /// <summary>[Config] 字段规格（value 为叶标量；续行条目由 <see cref="UsharpContinuation"/> 收集）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Config = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldValue, UsharpFieldType.TextOrNull),
    };

    /// <summary>[Const] 字段规格（kind/modifier/valueType 缺省回退到既有默认值）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Const = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.ConstFieldKind, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ConstFieldModifier, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ConstFieldValueType, UsharpFieldType.Text),
    };

    /// <summary>[Product] 字段规格（version 非法回退 1；stage/derive/derives 可空）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Product = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.ProductFieldLevel, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldRole, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldIn, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldOut, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldIdempotency, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldVersion, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldStage, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldDependsOn, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldAccepts, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldDerive, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.ProductFieldDerives, UsharpFieldType.Text),
    };

    /// <summary>[Face] 字段规格（产品可见性白名单：owner/channel/fields 列表）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Face = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FaceFieldProduct, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FaceFieldOwner, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FaceFieldChannel, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FaceFieldFields, UsharpFieldType.List),
    };

    /// <summary>[Relation] 字段规格（作用域轴 <c>container/on_mismatch/provision</c> 亦入表）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Relation = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldEdge, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldSrc, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldTgt, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldFlow, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldNamespace, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldExists, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FieldDuplicate, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOnMissing, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldArity, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldIntent, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldEmit, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldContainer, UsharpFieldType.Text),
        new UsharpFieldSpec("on_mismatch", UsharpFieldType.Text),
        new UsharpFieldSpec("provision", UsharpFieldType.Text),
    };

    /// <summary>[Invariant] 字段规格（<c>guard.pre/guard.post</c> 为 <c>,</c>+<c>;</c> 列表）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Invariant = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldKind, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldEdge, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOnViolation, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldScope, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldGuardPre, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FieldGuardPost, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FieldPosture, UsharpFieldType.Text),
    };

    /// <summary>[Derive] 字段规格（<c>via</c> 声明序 = 路径序）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Derive = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldFrom, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldTo, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldVia, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FieldOp, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldNormalize, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOrder, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldEmpty, UsharpFieldType.List),
    };

    /// <summary>[Mount] 字段规格（edge/src/tgt/container/scope 为禁写字段，不入读取表）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Mount = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldRelation, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldTrigger, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FieldStage, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOrder, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.FieldFamily, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldCoalesce, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldPosture, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldProjection, UsharpFieldType.Text),
    };

    /// <summary>[FactEntity] 字段规格。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> FactEntity = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldOwner, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldLifecycle, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldCascade, UsharpFieldType.Text),
    };

    /// <summary>[Carrier] 字段规格（<c>required=</c> 为受控词：required/derived/optional）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Carrier = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldEntity, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldPlace, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldKey, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldRequired, UsharpFieldType.Enum, Allowed: UsharpLanguage.CarrierRequirements),
        new UsharpFieldSpec(UsharpLanguage.FieldProbe, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldRepair, UsharpFieldType.Text),
    };

    /// <summary>[Criterion] 字段规格（<c>expect</c> 文法由 R2 解析器裁决，本表只登记姿态）。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Criterion = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldCarrier, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldKey, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldExpect, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOnMissing, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOnUnknown, UsharpFieldType.Text),
    };

    /// <summary>[Scenario] 字段规格。</summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> Scenario = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldScript, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldCriteria, UsharpFieldType.List),
        new UsharpFieldSpec(UsharpLanguage.FieldRecompute, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldRoot, UsharpFieldType.Text),
    };

    /// <summary>
    /// 控制流 6 类（Branch/Switch/Call/Region/When/Guard）的超集字段表（A10）：
    /// 字段名共用、语义归闸A；<c>in/out/routes</c> 为 <c>k=v;…</c> 绑定段（值面由 <see cref="UsharpControlFlowFields"/> 解析）。
    /// </summary>
    public static readonly IReadOnlyList<UsharpFieldSpec> ControlFlow = new[]
    {
        new UsharpFieldSpec(UsharpLanguage.FieldFlow, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldNode, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldJudge, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldThen, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldElse, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldSelector, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldRoutes, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldDefault, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldChildFlow, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldCallee, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldInBindings, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldOutBindings, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldIteration, UsharpFieldType.Text),
        new UsharpFieldSpec(UsharpLanguage.FieldMaxIterations, UsharpFieldType.Int),
        new UsharpFieldSpec(UsharpLanguage.FieldNodes, UsharpFieldType.List),
    };

    private static int _validated;

    /// <summary>
    /// 字段表自检（**全表消费点**）：空表 / 空键 / Enum 无词表 / Bool 词表越界一律抛。
    /// <para>本方法是 catalog 15+ 张表的唯一读取面：表不再是「声明后零消费」的死数据。</para>
    /// </summary>
    public static void EnsureValid()
    {
        if (System.Threading.Volatile.Read(ref _validated) == 1) return;

        var tables = new[]
        {
            Segment, ReadModel, NameSpace, Config, Const, Product, Face,
            Relation, Invariant, Derive, Mount, FactEntity, Carrier, Criterion, Scenario, ControlFlow,
        };

        foreach (var table in tables)
        {
            if (table.Count == 0)
                throw new InvalidOperationException("UsharpDeclCatalog：字段表为空（声明面不可用）");
            foreach (var spec in table)
            {
                if (string.IsNullOrWhiteSpace(spec.Key))
                    throw new InvalidOperationException("UsharpDeclCatalog：字段名为空");
                if (spec.Type == UsharpFieldType.Enum && (spec.Allowed is null || spec.Allowed.Count == 0))
                    throw new InvalidOperationException(
                        $"UsharpDeclCatalog：受控词字段 '{spec.Key}' 未声明 Allowed");
                if (spec.Type == UsharpFieldType.Bool && !Enum.IsDefined(spec.BoolLexicon))
                    throw new InvalidOperationException(
                        $"UsharpDeclCatalog：布尔字段 '{spec.Key}' 词表越界");
            }
        }

        System.Threading.Volatile.Write(ref _validated, 1);
    }
}
