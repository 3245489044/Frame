using System.Text;

namespace Modules.Frameworks.ContextPlane;

/// <summary>
/// 提示词渲染器（纯映射）：<c>Policy → system</c>；其余长期块 → <c>l1</c>；
/// <c>StepInstruction/Format → l2</c>。现有 IPromptComposer 可作为本类一个实现。
/// </summary>
public static class PromptRenderer
{
    public static PromptSegments Render(PromptPlanV1 plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var system = Content(plan, "Policy");
        var l2 = Combine(plan, new[] { "StepInstruction", "Format" });

        var l1Builder = new StringBuilder();
        foreach (var block in plan.Blocks)
        {
            if (string.Equals(block.Name, "Policy", StringComparison.Ordinal)
                || string.Equals(block.Name, "StepInstruction", StringComparison.Ordinal)
                || string.Equals(block.Name, "Format", StringComparison.Ordinal))
            {
                continue;
            }

            if (l1Builder.Length > 0) l1Builder.Append("\n\n");
            l1Builder.Append('【').Append(block.Name).Append("】\n").Append(block.Content);
        }

        return new PromptSegments(system, l1Builder.ToString(), l2);
    }

    private static string Content(PromptPlanV1 plan, string name)
        => plan.Blocks.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.Ordinal))?.Content ?? string.Empty;

    private static string Combine(PromptPlanV1 plan, IReadOnlyList<string> names)
    {
        var builder = new StringBuilder();
        foreach (var name in names)
        {
            var content = Content(plan, name);
            if (string.IsNullOrEmpty(content)) continue;
            if (builder.Length > 0) builder.Append("\n\n");
            builder.Append(content);
        }

        return builder.ToString();
    }
}
