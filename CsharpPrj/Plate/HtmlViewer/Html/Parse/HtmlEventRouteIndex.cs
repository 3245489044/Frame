#nullable enable
using TConfig;

namespace UiBackend.Html;

/// <summary>路由解析状态（三态：缺目标/唯一/歧义，禁以命令 id 冒充目标键）。</summary>
public enum EventRouteResolution
{
    Unknown,
    Resolved,
    Ambiguous,
}

/// <summary>一次解析结果：仅 <see cref="EventRouteResolution.Resolved"/> 才给目标键。</summary>
public readonly record struct EventRouteMatch(EventRouteResolution Resolution, string? TargetKey)
{
    public bool IsResolved => Resolution == EventRouteResolution.Resolved;

    public static EventRouteMatch Unknown { get; } = new(EventRouteResolution.Unknown, null);
}

/// <summary>
/// 命令 id → 页面事件目标键的索引（唯一来源 = <see cref="HtmlPageDeclaration.EventTargets"/> 的 click 声明）。
/// <para>渲染侧只问本索引，不再维护第二份「命令词表 → 路由键」映射。</para>
/// </summary>
public sealed class HtmlEventRouteIndex
{
    public const string ClickEvent = "click";

    private readonly Dictionary<string, string> _byCommand;
    private readonly HashSet<string> _ambiguous;

    private HtmlEventRouteIndex(
        Dictionary<string, string> byCommand,
        HashSet<string> ambiguous,
        IReadOnlyCollection<string> targetKeys)
    {
        _byCommand = byCommand;
        _ambiguous = ambiguous;
        TargetKeys = targetKeys;
    }

    public static HtmlEventRouteIndex Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal),
        Array.Empty<string>());

    /// <summary>已声明的目标键全集（Ordinal 升序）。</summary>
    public IReadOnlyCollection<string> TargetKeys { get; }

    public static HtmlEventRouteIndex From(HtmlPageDeclaration? page)
    {
        var targets = page?.EventTargets;
        if (targets is not { Count: > 0 })
        {
            return Empty;
        }

        var byCommand = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var keys = new List<string>();

        foreach (var pair in targets)
        {
            if (string.IsNullOrWhiteSpace(pair.Key)) continue;
            keys.Add(pair.Key);

            var events = pair.Value?.Events?.EventsDictionary;
            if (events is null || !events.TryGetValue(ClickEvent, out var handlers) || handlers is null) continue;

            foreach (var handler in handlers)
            {
                if (string.IsNullOrWhiteSpace(handler)) continue;
                var commandId = handler.Trim();
                if (byCommand.TryGetValue(commandId, out var existing))
                {
                    if (!string.Equals(existing, pair.Key, StringComparison.Ordinal))
                    {
                        ambiguous.Add(commandId);
                    }

                    continue;
                }

                byCommand[commandId] = pair.Key;
            }
        }

        keys.Sort(StringComparer.Ordinal);
        return new HtmlEventRouteIndex(byCommand, ambiguous, keys);
    }

    /// <summary>按命令 id 解析目标键；重复声明同一命令且目标不同 ⇒ Ambiguous（不取其一）。</summary>
    public EventRouteMatch Resolve(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return EventRouteMatch.Unknown;

        var id = commandId.Trim();
        if (_ambiguous.Contains(id)) return new EventRouteMatch(EventRouteResolution.Ambiguous, null);

        return _byCommand.TryGetValue(id, out var target)
            ? new EventRouteMatch(EventRouteResolution.Resolved, target)
            : EventRouteMatch.Unknown;
    }
}
