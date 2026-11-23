using System;
using System.Collections.Generic;

namespace Modules.KeySpace.Contract;

/// <summary>
/// 按空间分组的键目录：Parse 阶段一次性建索引，判定阶段零分配。
/// <para>构造期做重复 <c>(space, key)</c> 校验并抛（重复键 = 声明面第二真值）。</para>
/// </summary>
public sealed class KeyContractCatalog
{
    private readonly List<KeyDefinition> _definitions;
    private readonly Dictionary<KeySpaceId, Dictionary<string, List<KeyDefinition>>> _index;

    private KeyContractCatalog(string id, List<KeyDefinition> definitions)
    {
        Id = id;
        _definitions = definitions;
        _index = new Dictionary<KeySpaceId, Dictionary<string, List<KeyDefinition>>>();

        foreach (var definition in definitions)
        {
            if (!_index.TryGetValue(definition.Space, out var byKey))
            {
                byKey = new Dictionary<string, List<KeyDefinition>>(StringComparer.Ordinal);
                _index[definition.Space] = byKey;
            }

            if (!byKey.TryGetValue(definition.Key, out var bucket))
            {
                bucket = new List<KeyDefinition>();
                byKey[definition.Key] = bucket;
            }

            bucket.Add(definition);
        }
    }

    public string Id { get; }

    public IReadOnlyList<KeyDefinition> Definitions => _definitions;

    public IReadOnlyCollection<KeySpaceId> Spaces => _index.Keys;

    public static KeyContractCatalog From(IKeyContractDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return From(declaration.Id, declaration.Keys);
    }

    public static KeyContractCatalog From(string? id, IEnumerable<KeyDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<KeyDefinition>();
        foreach (var definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (!seen.Add(definition.Identity))
            {
                throw new InvalidOperationException($"键契约声明重复：{definition.Identity}");
            }

            list.Add(definition);
        }

        return new KeyContractCatalog(string.IsNullOrWhiteSpace(id) ? string.Empty : id.Trim(), list);
    }

    /// <summary>该空间的键集（去重、Ordinal 升序）。</summary>
    public IReadOnlyCollection<string> KeysOf(KeySpaceId space)
    {
        if (!_index.TryGetValue(space, out var byKey))
        {
            return Array.Empty<string>();
        }

        var keys = new List<string>(byKey.Keys);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    /// <summary>按空间 + 键定位定义（同键多定义 = 声明重复，构造期已拒绝，故至多一条）。</summary>
    public IReadOnlyList<KeyDefinition> Lookup(KeySpaceId space, string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Array.Empty<KeyDefinition>();
        if (!_index.TryGetValue(space, out var byKey)) return Array.Empty<KeyDefinition>();
        return byKey.TryGetValue(key.Trim(), out var bucket) ? bucket : Array.Empty<KeyDefinition>();
    }

    public bool Contains(KeySpaceId space, string key) => Lookup(space, key).Count > 0;
}
