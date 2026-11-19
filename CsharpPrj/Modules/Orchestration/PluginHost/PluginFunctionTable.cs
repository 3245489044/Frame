using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace PluginHostContract;

/// <summary>
/// 插件级函数表（name → delegate）。换代只原子替换本表，旧代委托随旧 ALC 弃引用；
/// 全局 FunctionRegistry 只保留稳定路由器，不再按 <c>FullName</c> 排斥新代同名库。
/// </summary>
public sealed class PluginFunctionTable
{
    private readonly ConcurrentDictionary<string, Delegate> _functions =
        new(StringComparer.OrdinalIgnoreCase);

    public int Count => _functions.Count;

    public void Set(string name, Delegate handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        _functions[name] = handler;
    }

    public bool Remove(string name) => _functions.TryRemove(name, out _);

    public bool TryGet(string name, out Delegate? handler)
        => _functions.TryGetValue(name, out handler);

    public IReadOnlyDictionary<string, Delegate> Snapshot()
        => new Dictionary<string, Delegate>(_functions, StringComparer.OrdinalIgnoreCase);

    public void ReplaceAll(IReadOnlyDictionary<string, Delegate> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        _functions.Clear();
        foreach (var pair in replacements)
            _functions[pair.Key] = pair.Value;
    }
}

/// <summary>稳定路由器：全局注册 <c>PluginId::FunctionName</c>，换代只换 table。</summary>
public static class PluginFunctionRouter
{
    private static readonly ConcurrentDictionary<string, PluginFunctionTable> Tables =
        new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string pluginId, PluginFunctionTable table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(table);
        Tables[pluginId] = table;
    }

    public static bool Unregister(string pluginId) => Tables.TryRemove(pluginId, out _);

    public static Delegate? Resolve(string pluginId, string functionName)
        => Tables.TryGetValue(pluginId, out var table)
           && table.TryGet(functionName, out var handler)
            ? handler
            : null;

    public static PluginFunctionTable? GetTable(string pluginId)
        => Tables.TryGetValue(pluginId, out var table) ? table : null;

    private static string? _bareCollision;

    /// <summary>最近一次 bare 名歧义（<c>函数|插件A|插件B</c>；null = 无）。诊断口径，不参与解析。</summary>
    public static string? LastBareCollision => Volatile.Read(ref _bareCollision);

    /// <summary>
    /// bare 名 → 唯一插件委托（A-4 派发的唯一解析口）。
    /// <para>同名函数被两个插件导出 ⇒ 记为歧义并**拒绝解析**（不静默择一：那会让同名函数随插件激活顺序改变行为）。</para>
    /// <para>只读本表快照，不触碰全局注册表；宿主侧的全局兜底由调用方（函数执行器）负责。</para>
    /// </summary>
    public static bool TryResolveBare(string functionName, out Delegate? handler, out string? pluginId)
    {
        handler = null;
        pluginId = null;
        if (string.IsNullOrWhiteSpace(functionName))
            return false;

        foreach (var pair in Tables)
        {
            if (!pair.Value.TryGet(functionName, out var candidate) || candidate is null)
                continue;

            if (handler is not null)
            {
                Volatile.Write(ref _bareCollision, $"{functionName}|{pluginId}|{pair.Key}");
                handler = null;
                pluginId = null;
                return false;
            }

            handler = candidate;
            pluginId = pair.Key;
        }

        return handler is not null;
    }

    /// <summary>窄签名（供执行器注入，避免执行框架直接依赖本契约类型）：未命中/歧义 ⇒ null。</summary>
    public static Delegate? TryResolveBareHandler(string functionName)
        => TryResolveBare(functionName, out var handler, out _) ? handler : null;
}
