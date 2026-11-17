namespace WorkflowExecution.Iteration;

/// <summary>效果类受控词表（设计 §7.2；声明面 <c>effect=</c> 的唯一取值域）。</summary>
public static class IterationEffectClasses
{
    /// <summary>纯函数：无外部读取、无写入。</summary>
    public const string Pure = "pure";

    /// <summary>只读：可全并行，按内容版本缓存。</summary>
    public const string Read = "read";

    /// <summary>实例内写：实例内串行，不缓存。</summary>
    public const string WriteLocal = "write-local";

    /// <summary>共享面写：按分区串行 + 乐观指纹，不缓存。</summary>
    public const string WriteShared = "write-shared";

    /// <summary>语义调用：预算门控，按提案键缓存。</summary>
    public const string Llm = "llm";

    /// <summary>封闭取值域（声明面校验的唯一来源）。</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Pure, Read, WriteLocal, WriteShared, Llm,
    };

    /// <summary>合法性判定（null / 未登记 ⇒ false）。</summary>
    public static bool IsValid(string? effectClass)
    {
        if (string.IsNullOrWhiteSpace(effectClass))
        {
            return false;
        }

        foreach (var known in All)
        {
            if (string.Equals(known, effectClass, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 效果类的并发 / 缓存策略（**唯一策略表**；声明面不写策略，策略只由效果类推导）。
/// </summary>
public sealed record IterationEffectPolicy(
    bool RunsInParallel,
    bool RequiresInstanceSerial,
    bool RequiresPartitionSerial,
    bool BudgetGated,
    bool Cacheable);

/// <summary>效果类 → 策略（表驱动，未命中即抛：禁静默默认）。</summary>
public static class IterationEffectPolicies
{
    /// <summary>取策略。</summary>
    public static IterationEffectPolicy For(string effectClass)
    {
        return effectClass switch
        {
            IterationEffectClasses.Pure
                => new IterationEffectPolicy(true, false, false, false, true),
            IterationEffectClasses.Read
                => new IterationEffectPolicy(true, false, false, false, true),
            IterationEffectClasses.WriteLocal
                => new IterationEffectPolicy(false, true, false, false, false),
            IterationEffectClasses.WriteShared
                => new IterationEffectPolicy(false, false, true, false, false),
            IterationEffectClasses.Llm
                => new IterationEffectPolicy(false, false, false, true, true),
            _ => throw new InvalidOperationException(
                $"未登记的效果类 '{effectClass}'（合法值: {string.Join(",", IterationEffectClasses.All)}）"),
        };
    }
}

/// <summary>幂等模式受控词表（设计 §7.2；声明面 <c>idempotent=</c>）。</summary>
public static class IterationIdempotencyModes
{
    /// <summary>非幂等：不复用历史结果。</summary>
    public const string None = "none";

    /// <summary>按键幂等：命中 <c>iteration.step</c> 即复用（不执行、不计费）。</summary>
    public const string Keyed = "keyed";

    /// <summary>封闭取值域。</summary>
    public static readonly IReadOnlyList<string> All = new[] { None, Keyed };

    /// <summary>合法性判定。</summary>
    public static bool IsValid(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return false;
        }

        foreach (var known in All)
        {
            if (string.Equals(known, mode, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>频率档受控词表（设计 §8；Gather 视图属性 <c>tier</c> 的唯一取值域）。</summary>
public static class IterationTiers
{
    /// <summary>骨架：常开、全仓复用。</summary>
    public const string Base = "base";

    /// <summary>模板：常开、跨工作流复用。</summary>
    public const string Template = "template";

    /// <summary>变体：可门控关闭、单项目/单目标复用。</summary>
    public const string Variant = "variant";

    /// <summary>实例：不登记、单实例。</summary>
    public const string Instance = "instance";

    /// <summary>封闭取值域。</summary>
    public static readonly IReadOnlyList<string> All = new[] { Base, Template, Variant, Instance };

    /// <summary>合法性判定。</summary>
    public static bool IsValid(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier))
        {
            return false;
        }

        foreach (var known in All)
        {
            if (string.Equals(known, tier, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>稳定度序（base 最稳定 = 0，instance 最不稳定 = 3）。</summary>
    public static int Rank(string tier)
    {
        return tier switch
        {
            Base => 0,
            Template => 1,
            Variant => 2,
            Instance => 3,
            _ => throw new InvalidOperationException(
                $"未登记的频率档 '{tier}'（合法值: {string.Join(",", All)}）"),
        };
    }

    /// <summary>
    /// 依赖方向判据（设计 §8.2 / K10）：依赖只允许指向更稳定方向，<c>base</c> 不得依赖 <c>variant</c> 的产出。
    /// </summary>
    public static bool CanDependOn(string dependentTier, string dependencyTier)
        => Rank(dependencyTier) <= Rank(dependentTier);
}
