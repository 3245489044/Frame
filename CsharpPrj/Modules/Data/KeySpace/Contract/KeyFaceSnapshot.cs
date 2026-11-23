using System;
using System.Collections.Generic;

namespace Modules.KeySpace.Contract;

/// <summary>
/// 某面的实测集合（由调用方喂入：声明解析结果 / 注册表快照 / 渲染产物抽取 / 判据登记）。
/// <para>面缺失 = 不可判定（⊥），不得以空集冒充「零违规」。</para>
/// </summary>
public sealed class KeyFaceSnapshot
{
    private readonly Dictionary<KeySpaceId, IReadOnlyCollection<string>> _keys;

    public KeyFaceSnapshot(ClosureFace face, IReadOnlyDictionary<KeySpaceId, IReadOnlyCollection<string>> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        Face = face;
        _keys = new Dictionary<KeySpaceId, IReadOnlyCollection<string>>();
        foreach (var pair in keys)
        {
            var set = new List<string>();
            if (pair.Value != null)
            {
                foreach (var key in pair.Value)
                {
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    set.Add(key.Trim());
                }
            }

            _keys[pair.Key] = set.AsReadOnly();
        }
    }

    public ClosureFace Face { get; }

    public IReadOnlyCollection<KeySpaceId> Spaces => _keys.Keys;

    public IReadOnlyCollection<string> KeysOf(KeySpaceId space)
        => _keys.TryGetValue(space, out var found) ? found : Array.Empty<string>();
}
