
#nullable enable

using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Share.EventBindingOrchestrator.Abstractions;

namespace Share.EventBindingOrchestrator.Adapters;

public sealed class WinFormsEventSubscriptionInspector : IEventSubscriptionInspector
{
    private readonly ConcurrentDictionary<(Type, string), FieldInfo?> _fieldCache = new();

    private static readonly PropertyInfo s_eventsProperty = typeof(Control).GetProperty(
        "Events",
        BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("Control.Events 属性未找到（WinForms 运行时异常）。");

    public bool? HasSubscribers(Control control, string eventName)
    {
        if (control == null || string.IsNullOrWhiteSpace(eventName))
            return false;

        var pascal = Normalize(eventName);
        var key = (control.GetType(), pascal);
        var field = _fieldCache.GetOrAdd(key, _ => ProbeEventField(control.GetType(), pascal));

        if (field == null)
            return null;

        var events = s_eventsProperty.GetValue(control) as EventHandlerList;
        var keyObj = field.GetValue(null);
        return events?[keyObj] is Delegate d && d.GetInvocationList().Length > 0;
    }

    /// <summary>
    /// 事件键字段探测：沿控件类型 → 基类链查找（事件可能声明在派生类，如
    /// <c>ComboBox.SelectedIndexChanged</c> 的键字段定义在 ComboBox 而非 Control）。
    /// <para>字段名兼容两种 WinForms 约定：<c>s_xxxEvent</c> 与 <c>EVENT_XXX</c>；
    /// 只认「静态 object 字段 + 名称含事件名」，避免误取同类型其它静态键。</para>
    /// </summary>
    private static FieldInfo? ProbeEventField(Type controlType, string pascalEvent)
    {
        for (var type = controlType; type is not null && typeof(Control).IsAssignableFrom(type); type = type.BaseType)
        {
            var field = type
                .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(f =>
                    f.FieldType == typeof(object) &&
                    f.IsStatic &&
                    f.Name.Contains(pascalEvent, StringComparison.OrdinalIgnoreCase) &&
                    (f.Name.EndsWith("Event", StringComparison.OrdinalIgnoreCase)
                     || f.Name.StartsWith("s_", StringComparison.OrdinalIgnoreCase)
                     || f.Name.StartsWith("EVENT_", StringComparison.OrdinalIgnoreCase)));
            if (field != null)
                return field;
        }

        return null;
    }

    private static string Normalize(string eventName)
        => eventName.Length == 0
            ? eventName
            : char.ToUpperInvariant(eventName[0]) + eventName.Substring(1);
}