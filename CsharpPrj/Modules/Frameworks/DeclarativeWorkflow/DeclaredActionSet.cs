#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.DeclarativeWorkflow;

/// <summary>声明式动作集合：按声明词表归一化校验动作名是否合法；声明集合为空时默认放行。</summary>
public sealed class DeclaredActionSet
{
    private readonly HashSet<string> _declared;

    private DeclaredActionSet(IEnumerable<string> declared)
    {
        _declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in declared)
        {
            var normalized = Normalize(key);
            if (!string.IsNullOrEmpty(normalized)) _declared.Add(normalized);
        }
    }

    public static DeclaredActionSet Create(IEnumerable<string>? declared)
        => new(declared ?? Array.Empty<string>());

    public bool IsAllowed(string? action)
        => _declared.Count == 0 || _declared.Contains(Normalize(action));

    public static string Normalize(string? action)
        => (action ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_');
}
