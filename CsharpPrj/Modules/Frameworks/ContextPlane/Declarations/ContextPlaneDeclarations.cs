using System.Reflection;
using System.Text.Json;

namespace Modules.Frameworks.ContextPlane;

/// <summary>阶段转移声明 <c>stage-policy-v1</c>：stage 为不透明令牌，合法转移由声明面给出。</summary>
public sealed record StagePolicy(string Schema, IReadOnlyDictionary<string, IReadOnlyList<string>> Stages)
{
    public const string SchemaVersion = "stage-policy-v1";

    /// <summary>是否允许 <paramref name="from"/> → <paramref name="to"/>；未声明阶段 ⇒ 拒绝（deny-by-default）。</summary>
    public bool Allows(string from, string to)
        => Stages.TryGetValue(from, out var allowed) && allowed.Contains(to, StringComparer.Ordinal);
}

/// <summary>提示词块预算声明项。</summary>
public sealed record BlockBudgetItem(string Name, string Class, int Budget);

/// <summary>提示词块预算声明 <c>block-budget-v1</c>（块序 + 每块上限唯一来源）。</summary>
public sealed record BlockBudget(
    string Schema,
    int MaxChars,
    IReadOnlyList<BlockBudgetItem> Blocks,
    IReadOnlyList<string> ToolManifestStages)
{
    public const string SchemaVersion = "block-budget-v1";

    public int BudgetOf(string name)
        => Blocks.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.Ordinal))?.Budget ?? 0;

    /// <summary>块的来源类（P3 类别约束的唯一来源）。</summary>
    public string ClassOf(string name)
        => Blocks.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.Ordinal))?.Class
            ?? DataClasses.ToolRaw;

    /// <summary>该阶段是否允许携带工具清单（P4 模式门控的唯一来源）。</summary>
    public bool AllowsToolManifest(string stage)
        => ToolManifestStages.Contains(stage, StringComparer.Ordinal);
}

/// <summary>
/// 声明面单点装载器：嵌入 JSON（data-classes / stage-policy / block-budget）只在本类解析。
/// <para>缺件或 schema 不符 ⇒ 显式抛错（禁静默取默认）。</para>
/// </summary>
public static class ContextPlaneDeclarations
{
    private const string ResourceRoot = "Modules.Frameworks.ContextPlane.Declarations.";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly Lazy<DataClassManifest> DataClassesLazy = new(() =>
    {
        var manifest = Load<DataClassManifest>("data-classes-v1.json");
        manifest.Validate();
        return manifest;
    });

    private static readonly Lazy<StagePolicy> StagePolicyLazy = new(() =>
    {
        var policy = Load<StagePolicy>("stage-policy-v1.json");
        if (!string.Equals(policy.Schema, StagePolicy.SchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("stage-policy-schema-invalid:" + policy.Schema);
        }

        return policy;
    });

    private static readonly Lazy<BlockBudget> BlockBudgetLazy = new(() =>
    {
        var budget = Load<BlockBudget>("block-budget-v1.json");
        if (!string.Equals(budget.Schema, BlockBudget.SchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("block-budget-schema-invalid:" + budget.Schema);
        }

        foreach (var name in PromptPlanV1.BlockOrder)
        {
            if (budget.BudgetOf(name) <= 0)
            {
                throw new InvalidOperationException("block-budget-missing:" + name);
            }
        }

        return budget;
    });

    public static DataClassManifest DataClasses => DataClassesLazy.Value;

    public static StagePolicy StagePolicy => StagePolicyLazy.Value;

    public static BlockBudget BlockBudget => BlockBudgetLazy.Value;

    private static T Load<T>(string fileName)
    {
        var assembly = typeof(ContextPlaneDeclarations).Assembly;
        var resource = ResourceRoot + fileName;
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("context-plane-declaration-missing:" + resource);
        var value = JsonSerializer.Deserialize<T>(stream, Options);
        return value ?? throw new InvalidOperationException("context-plane-declaration-empty:" + resource);
    }
}
