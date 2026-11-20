namespace Plate.ComputeCore;

/// <summary>一次调用的裁决结果（拒绝可见；放行时附运行结果）。</summary>
public sealed record ComputeInvocation(ComputeBindingRejection? Rejection, ComputeResult? Result)
{
    public bool Admitted => Rejection is null;
}

/// <summary>
/// 计算宿主唯一门面：宿主只调本类，**禁按 calcId 分支**（02 §I-4）。
/// <para>职责边界：绑定校验（<see cref="ComputeBindingValidator"/>）→ VM 执行；不做 IO、不做效果落地。</para>
/// </summary>
public static class ComputeInvoker
{
    /// <summary>校验并执行一个程序（根单元）。</summary>
    /// <param name="program">已解码程序。</param>
    /// <param name="calcId">目标单元（必须为根单元）。</param>
    /// <param name="bindings">绑定数据（名 → 值；执行前按 args 声明序重排）。</param>
    /// <param name="host">端口宿主（键空间/能力/发射）；null = 无端口。</param>
    /// <param name="leaseBudget">租约预算（步数上限）。</param>
    /// <param name="grantedEffects">宿主授予效果集。</param>
    /// <param name="slice">每步片额。</param>
    public static ComputeInvocation Run(
        ComputeProgram? program,
        string calcId,
        IReadOnlyList<KeyValuePair<string, ComputeValue>> bindings,
        IComputeHost? host,
        long leaseBudget,
        IReadOnlyList<ComputeEffect> grantedEffects,
        int slice = 1000)
    {
        var decision = ComputeBindingValidator.Validate(program, calcId, bindings, leaseBudget, grantedEffects);
        if (!decision.Admitted) return new ComputeInvocation(decision.Rejection, null);

        var unit = program!.Units.First(u => string.Equals(u.CalcId, calcId, StringComparison.Ordinal));
        var ordered = unit.Arguments
            .Select(argument => bindings.First(b => string.Equals(b.Key, argument.Name, StringComparison.Ordinal)).Value)
            .ToList();

        var vm = new ComputeVm(program, host, ordered);
        return new ComputeInvocation(null, vm.Run(slice));
    }
}
