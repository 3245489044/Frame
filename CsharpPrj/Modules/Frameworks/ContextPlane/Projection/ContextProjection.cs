namespace Modules.Frameworks.ContextPlane;

/// <summary>投影字段（只读视图：ContextId → 通用字段集；Agent 侧再映射 StandardContext）。</summary>
public sealed record ProjectedContextField(string Name, string Value, string Class);

/// <summary>
/// 只读投影（零写）：把胶囊投影为 <c>(字段, 值, 类)</c> 列表。
/// <para>投影只减少表示自由度：原始胶囊、引用与丢弃项不减少。</para>
/// </summary>
public static class ContextProjection
{
    public static IReadOnlyList<ProjectedContextField> Project(ContextCapsuleV1 capsule)
    {
        ArgumentNullException.ThrowIfNull(capsule);
        var fields = new List<ProjectedContextField>(capsule.Entries.Count);
        foreach (var entry in capsule.Entries)
        {
            var value = entry.Value ?? entry.Summary ?? entry.Ref;
            if (string.IsNullOrWhiteSpace(value)) continue;
            fields.Add(new ProjectedContextField(entry.Key, value, entry.Class));
        }

        return fields;
    }
}
