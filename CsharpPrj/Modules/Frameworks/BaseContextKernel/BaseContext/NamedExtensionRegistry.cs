namespace Modules.Frameworks.BaseContextKernel;

/// <summary>按名称注册的可替换扩展表：同名后注册覆盖先注册，调用方取快照执行以获得稳定并发语义。</summary>
public sealed class NamedExtensionRegistry<TExtension> where TExtension : Delegate
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TExtension> _items = new(StringComparer.Ordinal);

    public void Register(string name, TExtension extension)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("extension name empty", nameof(name));
        ArgumentNullException.ThrowIfNull(extension);
        lock (_gate)
        {
            _items[name.Trim()] = extension;
        }
    }

    public IReadOnlyList<KeyValuePair<string, TExtension>> Snapshot()
    {
        lock (_gate) return _items.ToArray();
    }
}
