namespace Modules.Frameworks.ContextPlane;

/// <summary>提示词块（块序固定，见 <see cref="PromptPlanV1.BlockOrder"/>）。</summary>
public sealed record PromptBlock(string Name, string Class, int Chars, string Source, string Content);

/// <summary>被裁剪的块（reason 非空；禁静默丢弃）。</summary>
public sealed record PromptDrop(string Block, string Reason);

/// <summary>提示词体积账（usedChars == Σ blocks.chars）。</summary>
public sealed record PromptPlanBudget(int MaxChars, int UsedChars);

/// <summary>
/// 确定性提示词计划 <c>prompt-plan-v1</c>：同输入必同 hash、块序唯一、超预算先裁剪。
/// </summary>
public sealed record PromptPlanV1(
    string SchemaVersion,
    string TaskKey,
    int Round,
    string Stage,
    string CapsuleId,
    IReadOnlyList<PromptBlock> Blocks,
    IReadOnlyList<PromptDrop> Dropped,
    PromptPlanBudget Budget,
    string Hash,
    IReadOnlyList<string> Provenance)
{
    /// <summary>契约版本哨兵（唯一常量）。</summary>
    public const string Schema = "prompt-plan-v1";

    /// <summary>固定块序（唯一来源；节点只能裁内容，不能换序）。</summary>
    public static readonly string[] BlockOrder =
    {
        "Policy",
        "Objective",
        "Constraints",
        "Capsule",
        "StepInstruction",
        "ToolManifest",
        "Acceptance",
        "Format",
    };
}

/// <summary>渲染结果：<c>system</c> = Policy；<c>l1</c> = 其余长期块；<c>l2</c> = 步骤指令与格式提醒。</summary>
public sealed record PromptSegments(string System, string L1, string L2);
