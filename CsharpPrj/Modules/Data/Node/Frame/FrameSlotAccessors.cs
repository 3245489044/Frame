using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;

namespace Modules.Node.Frame;

/// <summary>
/// 帧成员读取（唯一实现）：声明给出属性名 → 反射取值，按 (类型, 属性) 缓存 <see cref="PropertyInfo"/>。
/// <para>零领域词：属性名来自声明；属性不存在 ⇒ false（调用方给可见原因，禁静默空串）。</para>
/// </summary>
public static class FrameSlotAccessors
{
    private static readonly ConcurrentDictionary<(Type Type, string Property), PropertyInfo?> Cache = new();

    /// <summary>按属性名读取字符串值；属性不存在 / 实例为 null ⇒ false。</summary>
    public static bool TryReadMember(object? instance, string? property, out string? value)
    {
        value = null;
        if (instance is null || string.IsNullOrWhiteSpace(property)) return false;

        var info = Cache.GetOrAdd(
            (instance.GetType(), property!),
            static key => key.Type.GetProperty(key.Property, BindingFlags.Public | BindingFlags.Instance));
        if (info is null) return false;

        var raw = info.GetValue(instance);
        value = raw switch
        {
            null => null,
            string text => text,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => raw.ToString(),
        };
        return true;
    }
}
