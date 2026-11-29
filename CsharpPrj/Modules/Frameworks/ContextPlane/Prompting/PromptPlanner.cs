using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.ContextPlane;

/// <summary>提示词计划请求（纯数据；不含执行体依赖）。</summary>
public sealed record PromptPlanRequest(
    string TaskKey,
    int Round,
    string Stage,
    ContextCapsuleV1 Capsule,
    string Policy,
    string StepInstruction,
    string Acceptance,
    IReadOnlyList<string> ToolManifest);

/// <summary>确定性提示词组装器（纯函数：零 LLM、零 IO）。P1 块序 / P2 预算 / P3 类别 / P4 模式 / P5 哈希。</summary>
public sealed class PromptPlanner
{
    private readonly FieldClassifier _classifier;
    private readonly BlockBudget _budget;

    public PromptPlanner(FieldClassifier classifier, BlockBudget budget)
    {
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _budget = budget ?? throw new ArgumentNullException(nameof(budget));
    }

    public PromptPlanV1 Plan(PromptPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Capsule);

        var capsule = request.Capsule;
        var goal = FindValue(capsule, "goal");
        if (string.IsNullOrWhiteSpace(goal))
        {
            throw new InvalidOperationException("prompt-objective-missing");
        }

        var blocks = new List<PromptBlock>(PromptPlanV1.BlockOrder.Length);
        var dropped = new List<PromptDrop>();

        Add(blocks, dropped, "Policy", request.Policy, "skill:policy");
        Add(blocks, dropped, "Objective", goal, "capsule:goal");
        Add(blocks, dropped, "Constraints", JoinValues(capsule, "constraints"), "capsule:constraints");
        Add(blocks, dropped, "Capsule", BuildCapsuleBlock(capsule), "capsule:entries");
        Add(blocks, dropped, "StepInstruction", request.StepInstruction, "skill:step");

        var allowedManifest = _budget.AllowsToolManifest(request.Stage);
        if (request.ToolManifest.Count > 0 && !allowedManifest)
        {
            dropped.Add(new PromptDrop("ToolManifest", "stage=" + request.Stage));
        }

        if (allowedManifest)
        {
            if (request.ToolManifest.Count == 0)
            {
                throw new InvalidOperationException("prompt-tool-manifest-empty");
            }

            Add(blocks, dropped, "ToolManifest", string.Join("\n", request.ToolManifest), "toolface:manifest");
        }

        Add(blocks, dropped, "Acceptance", request.Acceptance, "acceptance");
        Add(blocks, dropped, "Format", FormatReminder, "format:reminder");

        var used = blocks.Sum(b => b.Chars);
        if (used > _budget.MaxChars)
        {
            throw new InvalidOperationException("prompt-budget-exceeded:" + used.ToString(CultureInfo.InvariantCulture));
        }

        var plan = new PromptPlanV1(
            PromptPlanV1.Schema,
            request.TaskKey,
            request.Round,
            request.Stage,
            capsule.CapsuleId,
            blocks,
            dropped,
            new PromptPlanBudget(_budget.MaxChars, used),
            string.Empty,
            new[] { "capsule:" + capsule.CapsuleId, "schema:" + PromptPlanV1.Schema });

        return plan with { Hash = ComputeHash(plan) };
    }

    /// <summary>哈希单点：按固定块序对 (Name, Content) 取 sha256。</summary>
    public static string ComputeHash(PromptPlanV1 plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var builder = new StringBuilder();
        foreach (var block in plan.Blocks)
        {
            builder.Append(block.Name).Append('\u001f').Append(block.Content).Append('\n');
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private const string FormatReminder = "输出必须遵循本步声明契约；缺项必须显式给出原因，禁静默省略。";

    private void Add(List<PromptBlock> blocks, List<PromptDrop> dropped, string name, string content, string source)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            dropped.Add(new PromptDrop(name, "empty"));
            return;
        }

        var klass = _budget.ClassOf(name);
        if (string.Equals(klass, DataClasses.ToolRaw, StringComparison.Ordinal)
            || string.Equals(klass, DataClasses.Audit, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("prompt-class-violation:" + name + ":" + klass);
        }

        if (!_classifier.IsPromptEligible("context-capsule-v1.entries." + klass.ToLowerInvariant()))
        {
            throw new InvalidOperationException("prompt-class-not-eligible:" + name + ":" + klass);
        }

        var budget = _budget.BudgetOf(name);
        if (content.Length > budget)
        {
            content = content[..budget];
            dropped.Add(new PromptDrop(name, "budget-trimmed:" + budget.ToString(CultureInfo.InvariantCulture)));
        }

        blocks.Add(new PromptBlock(name, klass, content.Length, source, content));
    }

    private static string? FindValue(ContextCapsuleV1 capsule, string key)
        => capsule.Entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.Ordinal))?.Value;

    private static string JoinValues(ContextCapsuleV1 capsule, string key)
        => string.Join('\n', capsule.Entries
            .Where(e => string.Equals(e.Key, key, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(e.Value))
            .Select(e => e.Value));

    private static string BuildCapsuleBlock(ContextCapsuleV1 capsule)
    {
        var lines = new List<string>();
        foreach (var entry in capsule.Entries)
        {
            if (string.Equals(entry.Key, "goal", StringComparison.Ordinal)
                || string.Equals(entry.Key, "constraints", StringComparison.Ordinal))
            {
                continue;
            }

            var text = entry.Summary ?? entry.Value;
            if (string.IsNullOrWhiteSpace(text)) continue;
            lines.Add($"[{entry.Class}] {entry.Key}: {text}");
        }

        return string.Join("\n", lines);
    }
}