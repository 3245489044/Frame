namespace WorkflowExecution.Iteration;

/// <summary>
/// 工作流节点声明的 Iteration 属性（设计 §7.2 / 附录 A）：<c>effect= / idempotent= / tier=</c>。
/// <para>
/// 纪律：① 取值只认封闭词表（<see cref="IterationEffectClasses"/> / <see cref="IterationIdempotencyModes"/> / <see cref="IterationTiers"/>）；
/// ② 未声明 = null（不推断、不给默认值）；③ 校验为纯函数，装配期调用。
/// </para>
/// </summary>
public sealed record IterationNodeAttributes(
    string? Effect = null,
    string? Idempotent = null,
    string? Tier = null)
{
    /// <summary>全未声明。</summary>
    public static IterationNodeAttributes Empty { get; } = new();

    /// <summary>
    /// 从节点属性表解析（只取三个已知键；其余键属其它语义，原样忽略）。
    /// </summary>
    public static IterationNodeAttributes FromAttributes(IReadOnlyDictionary<string, string>? attributes)
    {
        if (attributes is null || attributes.Count == 0)
        {
            return Empty;
        }

        return new IterationNodeAttributes(
            Effect: Read(attributes, "effect"),
            Idempotent: Read(attributes, "idempotent"),
            Tier: Read(attributes, "tier"));
    }

    /// <summary>结构校验（空 = 合格）。</summary>
    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();

        if (Effect is not null && !IterationEffectClasses.IsValid(Effect))
        {
            issues.Add($"[A1] effect 非法：'{Effect}'（∈ {string.Join("|", IterationEffectClasses.All)}）");
        }

        if (Idempotent is not null && !IterationIdempotencyModes.IsValid(Idempotent))
        {
            issues.Add($"[A2] idempotent 非法：'{Idempotent}'（∈ {string.Join("|", IterationIdempotencyModes.All)}）");
        }

        if (Tier is not null && !IterationTiers.IsValid(Tier))
        {
            issues.Add($"[A3] tier 非法：'{Tier}'（∈ {string.Join("|", IterationTiers.All)}）");
        }

        // 写面节点必须声明幂等口径（否则复用永不命中 / 重复写入无法判定）。
        if (Effect is IterationEffectClasses.WriteLocal or IterationEffectClasses.WriteShared
            && Idempotent is null)
        {
            issues.Add($"[A4] effect='{Effect}' 必须同时声明 idempotent（write-* 需幂等口径）");
        }

        // 语义调用必须归属频率档（否则预算与缓存无法按 tier 归因）。
        if (Effect == IterationEffectClasses.Llm && Tier is null)
        {
            issues.Add("[A5] effect='llm' 必须同时声明 tier（预算/缓存按 tier 归因）");
        }

        return issues;
    }

    private static string? Read(IReadOnlyDictionary<string, string> attributes, string key)
    {
        if (!attributes.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }
}
