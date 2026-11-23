using System;
using System.Collections.Generic;

namespace Modules.Declaration;

/// <summary>
/// 一次实现登记：作用域（flow/node/控件）+ 产出键集 + 实现体指纹（用于同签名判定）。
/// <para>Produced 在构造期归一（去空白、去重、Ordinal 升序）：签名判定与书写顺序无关。</para>
/// </summary>
public sealed class ImplementationSignature
{
    public ImplementationSignature(string scope, IReadOnlyList<string> produced, string? bodyFingerprint = null)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            throw new ArgumentException("作用域不得为空白", nameof(scope));
        }

        Scope = scope.Trim();
        BodyFingerprint = string.IsNullOrWhiteSpace(bodyFingerprint) ? string.Empty : bodyFingerprint.Trim();

        var copy = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (produced != null)
        {
            foreach (var key in produced)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var name = key.Trim();
                if (seen.Add(name)) copy.Add(name);
            }
        }

        copy.Sort(StringComparer.Ordinal);
        Produced = copy.AsReadOnly();
    }

    public string Scope { get; }

    public IReadOnlyList<string> Produced { get; }

    public string BodyFingerprint { get; }

    /// <summary>签名身份（产出键集 + 指纹）：作用域是位置，不是签名本身；同名同身份 = 合法复用。</summary>
    public string Identity => string.Join("\u0002", Produced) + "\u0001" + BodyFingerprint;

    /// <summary>登记身份（作用域 + 签名身份）：仅用于重复登记的幂等判定。</summary>
    internal string EntryIdentity => Scope + "\u0001" + Identity;
}

/// <summary>
/// 多维实现索引：Key = 函数名，Value = 各作用域的签名清单。
/// <para>同名同签名多作用域 = 合法复用；同名不同签名 = R4 冲突（登记事实，不覆盖、不静默丢弃）。</para>
/// </summary>
public sealed class ImplementationKeyIndex
{
    /// <summary>由旧「函数名 → 产出键集」构造时的缺省作用域名。</summary>
    public const string DefaultScope = "default";

    private readonly Dictionary<string, List<ImplementationSignature>> _byFunction =
        new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Functions => _byFunction.Keys;

    public static ImplementationKeyIndex From(IReadOnlyDictionary<string, IReadOnlyList<string>>? producedPorts)
    {
        var index = new ImplementationKeyIndex();
        if (producedPorts != null)
        {
            foreach (var pair in producedPorts)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                index.Add(pair.Key, new ImplementationSignature(DefaultScope, pair.Value));
            }
        }

        return index;
    }

    /// <summary>登记签名；不抛冲突（冲突由 R4 判出）。同身份重复登记幂等。</summary>
    public void Add(string function, ImplementationSignature signature)
    {
        if (string.IsNullOrWhiteSpace(function))
        {
            throw new ArgumentException("函数名不得为空白", nameof(function));
        }

        ArgumentNullException.ThrowIfNull(signature);

        var name = function.Trim();
        if (!_byFunction.TryGetValue(name, out var list))
        {
            list = new List<ImplementationSignature>();
            _byFunction[name] = list;
        }

        foreach (var existing in list)
        {
            if (string.Equals(existing.EntryIdentity, signature.EntryIdentity, StringComparison.Ordinal)) return;
        }

        list.Add(signature);
    }

    public IReadOnlyList<ImplementationSignature> Signatures(string function)
    {
        if (string.IsNullOrWhiteSpace(function)) return Array.Empty<ImplementationSignature>();
        return _byFunction.TryGetValue(function.Trim(), out var list)
            ? list.AsReadOnly()
            : Array.Empty<ImplementationSignature>();
    }

    /// <summary>精确作用域取值（无该作用域 ⇒ 空集）。</summary>
    public IReadOnlyList<string> ProducedFor(string function, string scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return Array.Empty<string>();
        foreach (var signature in Signatures(function))
        {
            if (string.Equals(signature.Scope, scope.Trim(), StringComparison.Ordinal))
            {
                return signature.Produced;
            }
        }

        return Array.Empty<string>();
    }

    /// <summary>唯一签名或零签名 ⇒ false；≥2 个不同签名 ⇒ true（distinct = 身份清单）。</summary>
    public bool HasConflict(string function, out IReadOnlyList<string> distinctSignatures)
    {
        distinctSignatures = Array.Empty<string>();

        var signatures = Signatures(function);
        if (signatures.Count <= 1) return false;

        var identities = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var signature in signatures)
        {
            if (seen.Add(signature.Identity)) identities.Add(signature.Identity);
        }

        if (identities.Count <= 1) return false;

        identities.Sort(StringComparer.Ordinal);
        distinctSignatures = identities.AsReadOnly();
        return true;
    }
}
