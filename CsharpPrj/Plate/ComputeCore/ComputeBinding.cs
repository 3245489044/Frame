namespace Plate.ComputeCore;

/// <summary>绑定拒绝原因（受控词；对外可见，禁静默回退默认）。</summary>
public enum ComputeBindingReason
{
    /// <summary>K1：calcId 不是程序根单元（无程序可执行）。</summary>
    ProgramMissing,

    /// <summary>K2：绑定键集 ≠ 形参名集（缺键/多键/重复键）。</summary>
    ArgumentSetMismatch,

    /// <summary>K3：绑定值类型不匹配形参类型。</summary>
    TypeMismatch,

    /// <summary>K4：请求效果超出程序声明或宿主授予。</summary>
    EffectDenied,

    /// <summary>K5：预算/深度无界或超出租约预算。</summary>
    BudgetUnbounded
}

/// <summary>一条绑定拒绝（原因 + 定位键 + 可读细节）。</summary>
public sealed record ComputeBindingRejection(ComputeBindingReason Reason, string Key, string Detail);

/// <summary>绑定裁决：放行或带原因拒绝。</summary>
public sealed record ComputeBindingDecision(bool Admitted, ComputeBindingRejection? Rejection)
{
    public static readonly ComputeBindingDecision Admit = new(true, null);

    public static ComputeBindingDecision Reject(ComputeBindingReason reason, string key, string detail)
        => new(false, new ComputeBindingRejection(reason, key, detail));
}

/// <summary>
/// 装配期绑定校验（K1–K5，02 §8）：纯函数，不执行程序、不碰端口。
/// <para>
/// 判据载体 = 结构事实（程序 IR 的 args/effects/budget + 绑定键值集），不含执行者叙述；
/// 失败一律返回带键名的拒绝（键名即「LLM 写错一个键 = 编译错误」的定位面）。
/// </para>
/// </summary>
public static class ComputeBindingValidator
{
    /// <summary>校验一个绑定请求。</summary>
    public static ComputeBindingDecision Validate(
        ComputeProgram? program,
        string calcId,
        IReadOnlyList<KeyValuePair<string, ComputeValue>> bindings,
        long leaseBudget,
        IReadOnlyList<ComputeEffect> grantedEffects)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(grantedEffects);

        // K1 程序存在：calcId == 根单元。
        if (program is null)
            return ComputeBindingDecision.Reject(ComputeBindingReason.ProgramMissing, calcId, "程序为空（未装载）");
        if (!string.Equals(program.RootId, calcId, StringComparison.Ordinal))
            return ComputeBindingDecision.Reject(ComputeBindingReason.ProgramMissing, calcId,
                $"calcId 不是程序根单元（root={program.RootId}）");

        var unit = program.Units.FirstOrDefault(u => string.Equals(u.CalcId, calcId, StringComparison.Ordinal));
        if (unit is null)
            return ComputeBindingDecision.Reject(ComputeBindingReason.ProgramMissing, calcId, "根单元不在 units 中");

        // K2 参数闭包：键集相等（禁缺键/多键/重复键）。
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (!seen.Add(binding.Key))
                return ComputeBindingDecision.Reject(ComputeBindingReason.ArgumentSetMismatch, binding.Key, "重复绑定键");
            if (!unit.Arguments.Any(a => string.Equals(a.Name, binding.Key, StringComparison.Ordinal)))
                return ComputeBindingDecision.Reject(ComputeBindingReason.ArgumentSetMismatch, binding.Key, "多余绑定键（不在 args）");
        }

        foreach (var argument in unit.Arguments)
        {
            if (!seen.Contains(argument.Name))
                return ComputeBindingDecision.Reject(ComputeBindingReason.ArgumentSetMismatch, argument.Name, "缺失绑定键");
        }

        // K3 类型匹配：值类型 ⊑ 形参类型（不做隐式数值提升）。
        foreach (var binding in bindings)
        {
            var argument = unit.Arguments.First(a => string.Equals(a.Name, binding.Key, StringComparison.Ordinal));
            if (!Matches(binding.Value, argument.Type))
                return ComputeBindingDecision.Reject(ComputeBindingReason.TypeMismatch, binding.Key,
                    $"期望 {argument.Type.Display}，实际 {binding.Value.Kind}");
        }

        // K4 效果子集：宿主授予 ⊇ 程序声明。
        foreach (var effect in unit.Effects)
        {
            if (!grantedEffects.Contains(effect))
                return ComputeBindingDecision.Reject(ComputeBindingReason.EffectDenied, calcId,
                    $"宿主未授予效果 {effect}");
        }

        // K5 预算有界：禁 unbounded；租约预算必须覆盖程序预算；slice/depth 必须为正。
        if (unit.Budget is null)
            return ComputeBindingDecision.Reject(ComputeBindingReason.BudgetUnbounded, calcId, "budget=unbounded（不允许无界）");
        if (unit.Budget.Value <= 0 || unit.Budget.Value > leaseBudget)
            return ComputeBindingDecision.Reject(ComputeBindingReason.BudgetUnbounded, calcId,
                $"budget={unit.Budget.Value} 超出租约 {leaseBudget}");
        if (unit.Slice <= 0)
            return ComputeBindingDecision.Reject(ComputeBindingReason.BudgetUnbounded, calcId, $"slice={unit.Slice}");
        if (unit.Depth is null || unit.Depth.Value <= 0)
            return ComputeBindingDecision.Reject(ComputeBindingReason.BudgetUnbounded, calcId, "depth 无界");

        return ComputeBindingDecision.Admit;
    }

    private static bool Matches(ComputeValue value, ComputeType type) => type.Kind switch
    {
        ComputeTypeKind.Int => value.Kind == ComputeValueKind.Int,
        ComputeTypeKind.Decimal => value.Kind == ComputeValueKind.Decimal,
        ComputeTypeKind.Bool => value.Kind == ComputeValueKind.Bool,
        ComputeTypeKind.String => value.Kind == ComputeValueKind.String,
        ComputeTypeKind.Unit => value.Kind == ComputeValueKind.Unit,
        ComputeTypeKind.Host => value.Kind == ComputeValueKind.Host,
        ComputeTypeKind.List => value.Kind == ComputeValueKind.List,
        ComputeTypeKind.Map => value.Kind == ComputeValueKind.Map,
        _ => false
    };
}
