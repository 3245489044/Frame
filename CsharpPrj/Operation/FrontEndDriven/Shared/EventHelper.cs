using TConfig;
using UniversalMiddleware;

namespace FrontEndDriven.Shared;

public static class EventHelper
{

    public const string EventsFieldName = "events";

    public static readonly string[] CommonOptionalFieldsWithEvents =
        { "layout", "style", EventsFieldName, "toolTip", "enabled", "visible" };


    private static readonly (string LowerName, string PascalName)[] StandardEventEntries = ControlEventVocabulary.Entries;

    public static readonly HashSet<string> StandardEventTypes = new(
        StandardEventEntries.Select(e => e.LowerName),
        StringComparer.OrdinalIgnoreCase);

    public static string ToPascalCase(string name)
        => ControlEventVocabulary.ToPascalCase(name);


    public static Dictionary<string, object> BuildEvent(
        Dictionary<string, object>? events,
        string eventName,
        string functionName)
    {
        events ??= new Dictionary<string, object>();
        events[eventName] = functionName;
        return events;
    }


    public static bool IsValidEventType(string? eventType)
    {
        return !string.IsNullOrEmpty(eventType) && StandardEventTypes.Contains(eventType);
    }

    public static bool HasEvents(ControlConfig config)
    {
        return config?.Events != null;
    }

    private static UniversalMiddleware.EventMapping.IEventMappingService MappingService =>
        UniversalMiddlewareEntry.Instance.EventMapping;

    public static List<string>? GetEventFunctions(EventConfig events, string eventType)
    {
        if (events == null) return null;
        return MappingService.GetEventFunctions(events, eventType);
    }
}