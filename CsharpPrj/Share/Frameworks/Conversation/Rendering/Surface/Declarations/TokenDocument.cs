#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Share.Conversation.Rendering.Surface;

/// <summary>令牌类别（唯一取值域）：单位与密度档白名单都由它推导，载体不再各自解释。</summary>
public enum TokenKind
{
    Unknown = 0,
    Color,
    Radius,
    Space,
    Size,
    Font,
    Weight,
    Line,
    Tracking,
    Stroke,
    Elevation,
    Spectrum,
    Duration,
}

/// <summary>令牌单位（显式建模）：值在声明里保持单位less，单位只在此处声明。</summary>
public enum TokenUnit
{
    None = 0,

    /// <summary>设备无关像素（HTML px / WinForms 按 DPI 换算）。</summary>
    Dip,

    /// <summary>排版点（WinForms 字体）。</summary>
    Point,

    /// <summary>倍数（行高）。</summary>
    Ratio,

    /// <summary>相对字号单位（字距）。</summary>
    Em,

    /// <summary>角度（光谱预算）。</summary>
    Degree,

    /// <summary>毫秒（时长）。</summary>
    Millisecond,
}

/// <summary>令牌作用域：<see cref="Render"/> 令牌组件读取即为契约违规（加载期可查）。</summary>
public enum TokenScope
{
    Component = 0,
    Render = 1,
}

/// <summary>类别 → 单位/白名单（**唯一分类实现**；投影器与解析器共用）。</summary>
public static class TokenKinds
{
    /// <summary>声明里的 kind 词 → 类别（未知词 ⇒ <see cref="TokenKind.Unknown"/>，不猜）。</summary>
    /// <param name="kind">声明 kind 词。</param>
    public static TokenKind FromName(string? kind)
        => kind?.Trim().ToLowerInvariant() switch
        {
            "color" => TokenKind.Color,
            "radius" => TokenKind.Radius,
            "space" => TokenKind.Space,
            "size" => TokenKind.Size,
            "font" => TokenKind.Font,
            "weight" => TokenKind.Weight,
            "line" => TokenKind.Line,
            "tracking" => TokenKind.Tracking,
            "stroke" => TokenKind.Stroke,
            "elevation" => TokenKind.Elevation,
            "spectrum" => TokenKind.Spectrum,
            "duration" => TokenKind.Duration,
            _ => TokenKind.Unknown,
        };

    /// <summary>类别 → 单位（<see cref="TokenKind.Unknown"/> 无单位，禁猜 px）。</summary>
    /// <param name="kind">类别。</param>
    public static TokenUnit UnitOf(TokenKind kind)
        => kind switch
        {
            TokenKind.Radius or TokenKind.Space or TokenKind.Size or TokenKind.Stroke => TokenUnit.Dip,
            TokenKind.Line => TokenUnit.Ratio,
            TokenKind.Tracking => TokenUnit.Em,
            TokenKind.Spectrum => TokenUnit.Degree,
            TokenKind.Duration => TokenUnit.Millisecond,
            _ => TokenUnit.None,
        };

    /// <summary>单位 → CSS 后缀（空 = 不拼）。</summary>
    /// <param name="unit">单位。</param>
    public static string CssSuffix(TokenUnit unit)
        => unit switch
        {
            TokenUnit.Dip => "px",
            TokenUnit.Point => "pt",
            TokenUnit.Em => "em",
            TokenUnit.Degree => "deg",
            TokenUnit.Millisecond => "ms",
            _ => string.Empty,
        };

    /// <summary>密度档只允许改标量类（颜色出现在密度档 ⇒ 加载期拒绝）。</summary>
    /// <param name="kind">类别。</param>
    public static bool IsDensityScalar(TokenKind kind)
        => kind is TokenKind.Radius or TokenKind.Space or TokenKind.Size;
}

/// <summary>一条令牌定义（id + 类别 + 单位 + 作用域 + 值 + 来源库）。</summary>
/// <param name="Id">令牌 id。</param>
/// <param name="Kind">类别。</param>
/// <param name="Unit">单位。</param>
/// <param name="Scope">作用域。</param>
/// <param name="Value">基准值（档位解析前）。</param>
/// <param name="Source">来源库（ui / surface）。</param>
public sealed record TokenDefinition(
    string Id, TokenKind Kind, TokenUnit Unit, TokenScope Scope, string Value, string Source);

/// <summary>同名不同值登记（**先可见再统一**：值统一属声明面改动，框架层只负责让它可判定）。</summary>
/// <param name="Role">语义角色（page.background / radius.control…）。</param>
/// <param name="First">首选来源定义（角色真源）。</param>
/// <param name="Second">重复来源定义。</param>
/// <param name="Note">判定说明。</param>
public sealed record TokenConflict(string Role, TokenDefinition First, TokenDefinition Second, string Note);

/// <summary>
/// 跨库角色登记（唯一冲突清单）：同义令牌在此显式配对，框架不再靠「恰好同值」维持一致。
/// </summary>
public static class TokenRoles
{
    /// <summary>页面底色角色。</summary>
    public const string PageBackground = "page.background";

    /// <summary>控件圆角角色。</summary>
    public const string ControlRadius = "radius.control";

    /// <summary>同义令牌配对表（角色 / ui 令牌 / surface 令牌）；未登记 ⇒ 不参与冲突判定。</summary>
    public static readonly IReadOnlyList<(string Role, string UiToken, string SurfaceToken)> Pairs =
        new[]
        {
            (PageBackground, "surface_plain", "page_fill"),
            (ControlRadius, "radius_md", "panel_radius"),
        };
}

/// <summary>
/// 一次档位选择下的令牌快照：值 + 类别 + 单位 + 指纹（**唯一令牌解析产物**）。
/// <para>组件可见值 = <see cref="Values"/>；载体壳/引擎值 = <see cref="RenderValues"/>（组件读取即违规）。</para>
/// </summary>
public sealed class TokenSnapshot
{
    private readonly IReadOnlyDictionary<string, TokenDefinition> _definitions;

    internal TokenSnapshot(
        string skin,
        string density,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> renderValues,
        IReadOnlyDictionary<string, TokenDefinition> definitions,
        IReadOnlyList<string> diagnostics)
    {
        Skin = skin;
        Density = density;
        Values = values;
        RenderValues = renderValues;
        _definitions = definitions;
        Diagnostics = diagnostics;
        Fingerprint = ComputeFingerprint(skin, density, values, renderValues);
    }

    /// <summary>生效皮肤。</summary>
    public string Skin { get; }

    /// <summary>生效密度档。</summary>
    public string Density { get; }

    /// <summary>组件可见令牌值（单位less）。</summary>
    public IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>渲染可见令牌值（组件禁读）。</summary>
    public IReadOnlyDictionary<string, string> RenderValues { get; }

    /// <summary>解析期可见诊断。</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>快照指纹（换档判据；同输入必同值）。</summary>
    public string Fingerprint { get; }

    /// <summary>取定义（不存在 ⇒ null）。</summary>
    /// <param name="id">令牌 id。</param>
    public TokenDefinition? Definition(string id)
        => !string.IsNullOrEmpty(id) && _definitions.TryGetValue(id, out var definition) ? definition : null;

    /// <summary>类别（未定义 ⇒ <see cref="TokenKind.Unknown"/>）。</summary>
    /// <param name="id">令牌 id。</param>
    public TokenKind KindOf(string id) => Definition(id)?.Kind ?? TokenKind.Unknown;

    /// <summary>单位（未定义 ⇒ 无单位）。</summary>
    /// <param name="id">令牌 id。</param>
    public TokenUnit UnitOf(string id) => Definition(id)?.Unit ?? TokenUnit.None;

    /// <summary>作用域（未定义 ⇒ 组件可见，由缺失诊断兜底）。</summary>
    /// <param name="id">令牌 id。</param>
    public TokenScope ScopeOf(string id) => Definition(id)?.Scope ?? TokenScope.Component;

    /// <summary>组件能否读取该令牌（render-only ⇒ false）。</summary>
    /// <param name="id">令牌 id。</param>
    public bool IsComponentReadable(string id) => ScopeOf(id) == TokenScope.Component;

    /// <summary>同两份快照之间的值变化 id 集（有序；换档增量判据）。</summary>
    /// <param name="previous">上一份快照（可空 ⇒ 全部 id）。</param>
    public IReadOnlyList<string> ChangedIds(TokenSnapshot? previous)
    {
        if (previous is null) return Values.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();

        var changed = new List<string>();
        foreach (var pair in Values)
        {
            if (!previous.Values.TryGetValue(pair.Key, out var old) || !string.Equals(old, pair.Value, StringComparison.Ordinal))
            {
                changed.Add(pair.Key);
            }
        }

        foreach (var id in previous.Values.Keys)
        {
            if (!Values.ContainsKey(id)) changed.Add(id);
        }

        changed.Sort(StringComparer.Ordinal);
        return changed;
    }

    private static string ComputeFingerprint(
        string skin,
        string density,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> renderValues)
    {
        var builder = new StringBuilder();
        builder.Append(skin).Append('|').Append(density).Append('|');
        foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append(';');
        }

        builder.Append('#');
        foreach (var pair in renderValues.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append(';');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }
}

/// <summary>
/// 令牌文档（L0/L1 单源）：合并 <c>ui.ushar</c>（组件可见）与 <c>appearance.ushar</c>（渲染可见）两库，
/// 提供**唯一解析入口**与**唯一分类/单位/冲突**视图。
/// <para>纪律：本类不改值、不写载体；同名不同值只登记（<see cref="Conflicts"/>），统一属声明面改动。</para>
/// </summary>
public sealed class TokenDocument
{
    private readonly UiDeclaration _ui;
    private readonly SurfaceProgramDeclaration? _surface;
    private readonly IReadOnlyDictionary<string, TokenDefinition> _definitions;

    private TokenDocument(
        UiDeclaration ui,
        SurfaceProgramDeclaration? surface,
        IReadOnlyDictionary<string, TokenDefinition> definitions,
        IReadOnlyList<TokenConflict> conflicts,
        IReadOnlyList<string> diagnostics)
    {
        _ui = ui;
        _surface = surface;
        _definitions = definitions;
        Conflicts = conflicts;
        Diagnostics = diagnostics;
    }

    /// <summary>全部定义（两库合并；按 id 有序）。</summary>
    public IReadOnlyCollection<TokenDefinition> Definitions
        => _definitions.Values.OrderBy(definition => definition.Id, StringComparer.Ordinal).ToArray();

    /// <summary>同名不同值登记（角色级；空 = 两库无重复角色）。</summary>
    public IReadOnlyList<TokenConflict> Conflicts { get; }

    /// <summary>合并期可见诊断。</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>合并两库（只读；无表面程序 ⇒ 仅组件可见库）。</summary>
    /// <param name="ui">UI 声明。</param>
    /// <param name="surface">表面程序（可空）。</param>
    public static TokenDocument Merge(UiDeclaration ui, SurfaceProgramDeclaration? surface)
    {
        ArgumentNullException.ThrowIfNull(ui);

        var diagnostics = new List<string>();
        var definitions = new Dictionary<string, TokenDefinition>(StringComparer.Ordinal);

        foreach (var token in ui.TokenSpecs)
        {
            // 组件可见库与渲染可见库同名 = 两个写者；保留 ui（组件契约的真源）并登记冲突。
            if (surface is not null && surface.Tokens.ContainsKey(token.Name))
            {
                diagnostics.Add($"token-owner-duplicate:{token.Name}@ui");
            }

            var kind = TokenKinds.FromName(token.Kind);
            if (kind == TokenKind.Unknown && token.Kind.Length > 0)
            {
                diagnostics.Add($"token-kind-unknown:{token.Name}:{token.Kind}");
            }

            definitions[token.Name] = new TokenDefinition(
                token.Name, kind, TokenKinds.UnitOf(kind), TokenScope.Component, token.Value, "ui");
        }

        if (surface is not null)
        {
            foreach (var pair in surface.Tokens)
            {
                if (definitions.ContainsKey(pair.Key)) continue;

                var kind = SurfaceTokenKind(pair.Key);
                definitions[pair.Key] = new TokenDefinition(
                    pair.Key, kind, TokenKinds.UnitOf(kind), TokenScope.Render,
                    DefaultTierValue(pair.Value), "surface");
            }
        }

        var conflicts = new List<TokenConflict>();
        foreach (var (role, uiToken, surfaceToken) in TokenRoles.Pairs)
        {
            if (!definitions.TryGetValue(uiToken, out var first)) continue;
            if (!definitions.TryGetValue(surfaceToken, out var second)) continue;
            if (string.Equals(first.Value, second.Value, StringComparison.Ordinal)) continue;

            conflicts.Add(new TokenConflict(
                role, first, second,
                $"{role}: {uiToken}={first.Value} vs {surfaceToken}={second.Value}（真源={first.Source}）"));
        }

        return new TokenDocument(ui, surface, definitions, conflicts, diagnostics);
    }

    /// <summary>
    /// 解析载体视图（组件可见上下文）：唯一入口，内部走 <see cref="UiDeclaration.Resolve"/>。
    /// <para>载体投影需要逐单元结构/槽位时用本方法；只需要值时用 <see cref="Resolve"/>。</para>
    /// </summary>
    /// <param name="skin">皮肤 id（可空 ⇒ 声明缺省档）。</param>
    /// <param name="density">密度档（可空 ⇒ 皮肤自身声明的密度）。</param>
    /// <param name="overrides">用户覆盖（最高优先级）。</param>
    public ResolvedUi ResolveUi(
        string? skin = null,
        string? density = null,
        IReadOnlyDictionary<string, string>? overrides = null)
        => _ui.Resolve(skin, overrides, density);

    /// <summary>解析一次档位选择（皮肤 × 密度 × 覆盖）→ 唯一快照。</summary>
    /// <param name="skin">皮肤 id（可空 ⇒ 声明缺省档）。</param>
    /// <param name="density">密度档（可空 ⇒ 皮肤自身声明的密度）。</param>
    /// <param name="overrides">用户覆盖（最高优先级）。</param>
    public TokenSnapshot Resolve(
        string? skin = null,
        string? density = null,
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        var resolved = ResolveUi(skin, density, overrides);
        var renderValues = _surface is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : SurfaceResolver.TokensForSkin(_surface, resolved.Skin);

        var definitions = new Dictionary<string, TokenDefinition>(_definitions.Count, StringComparer.Ordinal);
        foreach (var pair in _definitions)
        {
            var definition = pair.Value;
            var value = definition.Scope == TokenScope.Render
                ? (renderValues.TryGetValue(definition.Id, out var render) ? render : definition.Value)
                : (resolved.Tokens.TryGetValue(definition.Id, out var computed) ? computed : definition.Value);
            definitions[definition.Id] = definition with { Value = value };
        }

        return new TokenSnapshot(
            resolved.Skin,
            resolved.Density,
            resolved.Tokens,
            renderValues,
            definitions,
            resolved.Diagnostics);
    }

    /// <summary>表面库令牌类别（声明只给 kind 词时以词为准？否：表面库全部是渲染参数，按名字给最小可信类别）。</summary>
    private static TokenKind SurfaceTokenKind(string id)
        => id switch
        {
            "panel_radius" => TokenKind.Radius,
            "ambient_ribbon_width" => TokenKind.Stroke,
            "light_pointer_sigma" => TokenKind.Space,
            _ => TokenKind.Unknown,
        };

    private static string DefaultTierValue(IReadOnlyDictionary<string, string> tiers)
        => tiers.TryGetValue("default", out var value) ? value : string.Empty;
}
