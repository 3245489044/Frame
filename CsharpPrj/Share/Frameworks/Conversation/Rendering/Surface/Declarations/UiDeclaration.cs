#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// UI 个性化声明（生成物 <c>ui.generated.json</c>，真源 = <c>Config\ui\ui.ushar</c>）。
/// <para>
/// 单一程序四类记录（token / slot / skin / part）→ 单一产物 → 单一解析对象；
/// 换肤、换载体元素、改状态外观都只改声明，不改代码。
/// </para>
/// <para>纪律：本类零载体字面量（载体 id 全部来自声明）；不可解析 ⇒ 可见诊断 + Empty（禁静默）。</para>
/// </summary>
public sealed partial class UiDeclaration
{
    /// <summary>产物哨兵。</summary>
    public const string Schema = "ui-v1";

    /// <summary>空声明（未装配）：一切单元缺失（可见降级，不伪造）。</summary>
    public static readonly UiDeclaration Empty = new(
        new Dictionary<string, UiSlotSpec>(StringComparer.Ordinal),
        new Dictionary<string, UiTokenSpec>(StringComparer.Ordinal),
        new Dictionary<string, UiSkinSpec>(StringComparer.Ordinal),
        new Dictionary<string, UiPartSpec>(StringComparer.Ordinal),
        Array.Empty<UiAliasSpec>(),
        Array.Empty<string>(),
        "unavailable",
        declared: false,
        Array.Empty<string>());

    private readonly IReadOnlyDictionary<string, UiSlotSpec> _slots;
    private readonly IReadOnlyDictionary<string, UiTokenSpec> _tokens;
    private readonly IReadOnlyDictionary<string, UiSkinSpec> _skins;
    private readonly IReadOnlyDictionary<string, UiPartSpec> _parts;
    private readonly IReadOnlyList<UiAliasSpec> _aliases;
    private readonly IReadOnlyList<string> _carriers;

    private UiDeclaration(
        IReadOnlyDictionary<string, UiSlotSpec> slots,
        IReadOnlyDictionary<string, UiTokenSpec> tokens,
        IReadOnlyDictionary<string, UiSkinSpec> skins,
        IReadOnlyDictionary<string, UiPartSpec> parts,
        IReadOnlyList<UiAliasSpec> aliases,
        IReadOnlyList<string> carriers,
        string fingerprint,
        bool declared,
        IReadOnlyList<string> diagnostics)
    {
        _slots = slots;
        _tokens = tokens;
        _skins = skins;
        _parts = parts;
        _aliases = aliases;
        _carriers = carriers;
        Fingerprint = fingerprint;
        IsDeclared = declared;
        Diagnostics = diagnostics;
    }

    /// <summary>是否来自可用声明。</summary>
    public bool IsDeclared { get; }

    /// <summary>声明指纹（产物自证；未装配 = unavailable）。</summary>
    public string Fingerprint { get; }

    /// <summary>解析期可见诊断（非法条目逐条记录，禁静默）。</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>声明载体 id 集（单源 = [Table] UiCarrier；缺声明 ⇒ 空）。</summary>
    public IReadOnlyCollection<string> CarrierIds => _carriers;

    /// <summary>token → 载体变量别名（单源 = [Table] UiAlias；缺声明 ⇒ 空 + 诊断）。</summary>
    public IReadOnlyList<UiAliasSpec> Aliases => _aliases;

    /// <summary>已声明渲染单元名集。</summary>
    public IReadOnlyCollection<string> PartNames => (IReadOnlyCollection<string>)_parts.Keys;

    /// <summary>已声明皮肤名集。</summary>
    public IReadOnlyCollection<string> SkinNames => (IReadOnlyCollection<string>)_skins.Keys;

    /// <summary>已声明令牌（类别/基准值的唯一读取面）。</summary>
    public IReadOnlyCollection<UiTokenSpec> TokenSpecs => (IReadOnlyCollection<UiTokenSpec>)_tokens.Values;

    /// <summary>取令牌声明（未声明 ⇒ null）。</summary>
    /// <param name="name">令牌名。</param>
    public UiTokenSpec? Token(string name)
        => name is not null && _tokens.TryGetValue(name, out var token) ? token : null;

    /// <summary>取令牌类别（未声明/未知词 ⇒ <see cref="TokenKind.Unknown"/>）。</summary>
    /// <param name="name">令牌名。</param>
    public TokenKind KindOf(string name) => TokenKinds.FromName(Token(name)?.Kind);

    /// <summary>取槽位声明（未声明 ⇒ null）。</summary>
    /// <param name="name">槽位名。</param>
    public UiSlotSpec? Slot(string name)
        => name is not null && _slots.TryGetValue(name, out var slot) ? slot : null;

    /// <summary>取渲染单元声明（未声明 ⇒ null）。</summary>
    /// <param name="name">单元名。</param>
    public UiPartSpec? Part(string name)
        => name is not null && _parts.TryGetValue(name, out var part) ? part : null;

    /// <summary>按皮肤解析出一次渲染用的样式上下文（未知皮肤 ⇒ 可见诊断 + 回落默认档）。</summary>
    /// <param name="skin">皮肤 id（可空 ⇒ 默认档）。</param>
    /// <param name="overrides">宿主显式覆盖（最高优先级）。</param>
    /// <param name="density">密度档（可空 ⇒ 皮肤自身声明的密度；只作用于标量类令牌）。</param>
    public ResolvedUi Resolve(
        string? skin = null,
        IReadOnlyDictionary<string, string>? overrides = null,
        string? density = null)
    {
        var diagnostics = new List<string>(Diagnostics);
        var (resolvedSkin, resolvedDensity, tokens) = ResolveTokens(skin, overrides, diagnostics, density);
        return new ResolvedUi(this, resolvedSkin, resolvedDensity, tokens, _aliases, diagnostics);
    }

    /// <summary>解析皮肤继承链并解析 token 值（叶优先；未知 token ⇒ 诊断）。</summary>
    internal (string Skin, string Density, IReadOnlyDictionary<string, string> Tokens) ResolveTokens(
        string? requested, IReadOnlyDictionary<string, string>? overrides, List<string> diagnostics,
        string? requestedDensity = null)
    {
        var chain = ResolveChain(requested, diagnostics);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in _tokens.Values) values[token.Name] = token.Value;

        // 继承链：由根到叶覆盖（叶优先）。
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            foreach (var pair in chain[i].Tokens)
            {
                if (_tokens.ContainsKey(pair.Key)) values[pair.Key] = pair.Value;
                else diagnostics.Add($"token-unknown:{pair.Key}@{chain[i].Name}");
            }
        }

        var density = ResolveDensity(chain, requestedDensity, diagnostics);
        ApplyDensityOverlay(density, chain, values, diagnostics);

        if (overrides is not null)
        {
            foreach (var pair in overrides)
            {
                if (_tokens.ContainsKey(pair.Key)) values[pair.Key] = pair.Value;
                else diagnostics.Add($"token-unknown:{pair.Key}@override");
            }
        }

        var leaf = chain.Count > 0 ? chain[0] : null;
        return (leaf?.Name ?? string.Empty, density, values);
    }

    /// <summary>生效密度档：显式请求优先，其次叶/祖先声明（未知档 ⇒ 可见诊断 + 回落声明值）。</summary>
    private string ResolveDensity(List<UiSkinSpec> chain, string? requested, List<string> diagnostics)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var known = false;
            foreach (var skin in _skins.Values)
            {
                if (!string.Equals(skin.Density, requested, StringComparison.Ordinal)) continue;
                known = true;
                break;
            }

            if (!known) diagnostics.Add($"density-unknown:{requested}");
            return requested!;
        }

        foreach (var candidate in chain)
        {
            if (candidate.Density.Length > 0) return candidate.Density;
        }

        return string.Empty;
    }

    /// <summary>
    /// 密度叠加：只应用「密度字段 == 生效档」且不属于当前继承链的皮肤，且只允许标量类（space/size/radius）。
    /// <para>颜色出现在密度档 ⇒ 拒绝并记诊断（参考图两档密度颜色必须一致）。</para>
    /// </summary>
    private void ApplyDensityOverlay(
        string density, List<UiSkinSpec> chain, Dictionary<string, string> values, List<string> diagnostics)
    {
        if (density.Length == 0) return;

        var inChain = new HashSet<string>(chain.Select(skin => skin.Name), StringComparer.Ordinal);
        foreach (var skin in _skins.Values)
        {
            if (!string.Equals(skin.Density, density, StringComparison.Ordinal)) continue;
            if (inChain.Contains(skin.Name)) continue;

            foreach (var pair in skin.Tokens)
            {
                if (!_tokens.ContainsKey(pair.Key))
                {
                    diagnostics.Add($"token-unknown:{pair.Key}@{skin.Name}");
                    continue;
                }

                if (!TokenKinds.IsDensityScalar(KindOf(pair.Key)))
                {
                    diagnostics.Add($"density-kind-rejected:{pair.Key}@{skin.Name}");
                    continue;
                }

                values[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>皮肤链（叶 → 根）；未知/缺省 ⇒ 回落声明缺省皮肤 + 诊断（禁静默）。</summary>
    private List<UiSkinSpec> ResolveChain(string? requested, List<string> diagnostics)
    {
        var chain = new List<UiSkinSpec>();
        var name = requested;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = DefaultSkinName();
        }
        else if (!_skins.ContainsKey(name))
        {
            diagnostics.Add($"skin-unknown:{name}");
            name = DefaultSkinName();
        }

        if (name is null) return chain;

        var guard = new HashSet<string>(StringComparer.Ordinal);
        while (name is not null && _skins.TryGetValue(name, out var skin))
        {
            if (!guard.Add(skin.Name))
            {
                diagnostics.Add($"skin-cycle:{skin.Name}");
                break;
            }

            chain.Add(skin);
            name = skin.Extends;
            if (name is not null && !_skins.ContainsKey(name))
            {
                diagnostics.Add($"skin-extends-unknown:{name}");
                break;
            }
        }

        return chain;
    }

    /// <summary>缺省皮肤：声明 <c>default = true</c> 者优先，其次首个皮肤（无皮肤 ⇒ null）。</summary>
    private string? DefaultSkinName()
    {
        foreach (var skin in _skins.Values)
        {
            if (skin.IsDefault) return skin.Name;
        }

        foreach (var name in _skins.Keys) return name;
        return null;
    }
}
