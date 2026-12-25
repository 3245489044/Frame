using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.ToolPlatform;

public sealed record CandidateResolution<T>(string Requested, T? Selected, IReadOnlyList<T> Candidates) where T : class;

/// <summary>候选评估与选择内核：auto 取首个就绪候选，显式请求只选同名候选，失败时可将备选纳入诊断。</summary>
public static class CandidateSelector
{
    public static CandidateResolution<T> Resolve<T>(
        string requested,
        IReadOnlyList<string> autoOrder,
        Func<string, T> evaluate,
        Func<T, string> nameOf,
        Func<T, bool> readyOf,
        bool allowFallback = false,
        string? fallbackName = null,
        bool includeAlternatives = true) where T : class
    {
        ArgumentNullException.ThrowIfNull(autoOrder);
        ArgumentNullException.ThrowIfNull(evaluate);
        ArgumentNullException.ThrowIfNull(nameOf);
        ArgumentNullException.ThrowIfNull(readyOf);

        var ordered = new List<string>();
        if (requested == "auto") ordered.AddRange(autoOrder);
        else ordered.Add(requested);
        if (allowFallback && !string.IsNullOrWhiteSpace(fallbackName)
            && !ordered.Contains(fallbackName!, StringComparer.OrdinalIgnoreCase))
            ordered.Add(fallbackName!);

        var candidates = EvaluateAll(ordered);
        T? selected = requested == "auto"
            ? candidates.FirstOrDefault(readyOf)
            : candidates.FirstOrDefault(c => readyOf(c) && string.Equals(nameOf(c), requested, StringComparison.OrdinalIgnoreCase));

        if (selected is null && requested != "auto" && includeAlternatives)
        {
            var alternatives = autoOrder
                .Where(b => !string.Equals(b, requested, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (allowFallback && !string.IsNullOrWhiteSpace(fallbackName)
                && !string.Equals(requested, fallbackName, StringComparison.OrdinalIgnoreCase))
                alternatives.Add(fallbackName!);
            if (alternatives.Count > 0)
                candidates = candidates.Concat(EvaluateAll(alternatives)).ToList();
        }
        return new CandidateResolution<T>(requested, selected, candidates);

        List<T> EvaluateAll(IEnumerable<string> names)
        {
            var list = new List<T>();
            foreach (var name in names) list.Add(evaluate(name));
            return list;
        }
    }
}
