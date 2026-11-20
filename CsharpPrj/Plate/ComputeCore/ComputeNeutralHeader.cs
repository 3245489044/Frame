namespace Plate.ComputeCore;

/// <summary>计算单元种类（头声明 <c>kind=</c> 的唯一值域）。</summary>
public enum ComputeUnitKind
{
    Expr,
    Fn,
    Proc
}

/// <summary>纯度策略（<c>pure=</c> 的唯一值域）。</summary>
public enum ComputePurityPolicy
{
    Strict,
    Scoped,
    Impure
}

/// <summary>效果闭集（<c>effects=</c> 的唯一值域；宿主据此授予端口）。</summary>
public enum ComputeEffect
{
    KeyRead,
    KeyWrite,
    Emit,
    Clock,
    Random
}

/// <summary>形参（名 + 类型）；装配期按名集与类型逐项校验（02 §K2/K3）。</summary>
public sealed record ComputeArgument(string Name, ComputeType Type);

/// <summary>
/// 计算单元头（中性形态）：只承载已解析结果，不承载声明解析逻辑。
/// <para>解析器在编译侧（<c>Usharp.Compute.ComputeHeaderParser</c>）；本记录是编译器与宿主的共同契约。</para>
/// </summary>
public sealed record ComputeUnitHeader(
    string CalcId,
    ComputeUnitKind Kind,
    IReadOnlyList<ComputeArgument> Arguments,
    ComputeType ReturnType,
    bool HasReturn,
    ComputePurityPolicy Purity,
    IReadOnlyList<ComputeEffect> Effects,
    long? Budget,
    long Slice,
    long Heap,
    long? Depth,
    decimal? ShareMax,
    string SourceFile,
    int LineNumber,
    bool BudgetUnbounded = false,
    bool DepthUnbounded = false)
{
    public const long DefaultSlice = 1000;
    public const long DefaultHeap = 1000;
    public const long DefaultDepth = 256;
    public const long DefaultBudget = 1_000_000;

    /// <summary>显式 <c>budget=unbounded</c> 时不受隐含预算约束（attest 风险项）。</summary>
    public long? EffectiveBudget => BudgetUnbounded ? null : Budget ?? DefaultBudget;

    /// <summary>显式 <c>depth=unbounded</c> 时不受调用帧上限约束（attest 风险项）。</summary>
    public long? EffectiveDepth => DepthUnbounded ? null : Depth ?? DefaultDepth;
}
