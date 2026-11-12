#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 声明 → CSS 投影器（**唯一 CSS 生成点**）：拆成两件互不依赖的产物。
/// <para>① <see cref="ProjectTokens"/>：<c>:root</c> 变量块（令牌值 + 单位；换档只换这一块）。</para>
/// <para>② <see cref="ProjectParts"/>：每个单元按声明 <c>html.cls</c> 生成的类规则，**只引用变量名不引用值**
/// ⇒ 令牌变化不必重算类规则（<c>Project</c> = 两段拼接，等价于旧整份文本）。</para>
/// <para>纪律：本类不含任何具体选择器/色值（全部来自声明）；未声明 <c>cls</c> 的单元不产出规则。</para>
/// </summary>
public static class SurfaceCssProjector
{
    /// <summary>样式模块名（静态档 = 令牌变量块 + 单元类规则；页面首帧不必等推送）。</summary>
    public const string ModuleName = "ui-declaration";

    /// <summary>CSS 载体 id（声明面键）。</summary>
    public const string CssCarrier = "html";

    /// <summary>
    /// 声明 token → 载体 CSS 变量别名（**值不在此**，只给名字与单位）。
    /// <para>用途：框架 CSS 仍以 <c>var(--bg)</c> 取名，但值只来自 <c>ui.ushar</c>；删掉旧 <c>:root</c> 后仍可解析。</para>
    /// </summary>
    private static IEnumerable<(string Token, string Variable, string Unit)> AliasesOf(ResolvedUi resolved)
        => resolved.Aliases.Select(alias => (alias.Token, alias.Variable, alias.Unit));

    /// <summary>按已解析皮肤投影整份 CSS（变量块 + 单元类规则）。</summary>
    /// <param name="resolved">已解析渲染上下文。</param>
    public static string Project(ResolvedUi resolved)
        => ProjectTokens(resolved) + ProjectParts(resolved);

    /// <summary>
    /// 只投影令牌变量块（<c>:root{--ui-*:值;--别名:值}</c>）。
    /// <para>单位由令牌类别推导（<see cref="TokenKinds.CssSuffix"/>），载体不再各自解释 px/pt。</para>
    /// </summary>
    /// <param name="resolved">已解析渲染上下文。</param>
    public static string ProjectTokens(ResolvedUi resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        var builder = new StringBuilder();

        builder.Append(":root{");
        foreach (var pair in resolved.Tokens.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append(Var(pair.Key)).Append(':')
                .Append(CssValue.AppendUnit(pair.Value, resolved.CssUnitSuffixOf(pair.Key)))
                .Append(';');
        }

        // 载体变量别名（值单源 = 声明；CSS/组件只读 var(--bg) 等，不再自带值）。
        foreach (var alias in AliasesOf(resolved))
        {
            if (!resolved.Tokens.TryGetValue(alias.Token, out var value) || value.Length == 0) continue;
            builder.Append(alias.Variable).Append(':').Append(CssValue.AppendUnit(value, alias.Unit)).Append(';');
        }

        builder.Append('}');
        return builder.ToString();
    }

    /// <summary>
    /// 只投影单元类规则（<c>.cls{prop:var(--ui-token)}</c>）。
    /// <para>产物与令牌**值**无关：只要令牌 id 集合不变，换皮肤/换密度都无需重算本段。</para>
    /// </summary>
    /// <param name="resolved">已解析渲染上下文（只读其结构与令牌 id 集合）。</param>
    public static string ProjectParts(ResolvedUi resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        var builder = new StringBuilder();

        foreach (var name in resolved.PartNames)
        {
            var part = resolved.Part(name);
            if (part is null) continue;

            var selector = Selector(part.Structure(CssCarrier));
            if (selector.Length == 0) continue;

            var declarations = new List<string>();
            foreach (var visual in part.Visuals(CssCarrier))
            {
                if (!string.Equals(visual.Bind, "cssvar", StringComparison.Ordinal)) continue;
                if (visual.Prop.Length == 0) continue;
                if (visual.Token.Length == 0) continue;
                declarations.Add($"{visual.Prop}:var({Var(visual.Token)})");
            }

            if (declarations.Count == 0) continue;
            builder.Append(selector).Append('{').Append(string.Join(";", declarations)).Append('}');
        }

        return builder.ToString();
    }

    /// <summary>便捷重载：声明 + 皮肤 → CSS。</summary>
    /// <param name="declaration">UI 声明。</param>
    /// <param name="skin">皮肤 id（可空 ⇒ 声明缺省皮肤）。</param>
    public static string Project(UiDeclaration declaration, string? skin = null)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return Project(declaration.Resolve(skin));
    }

    /// <summary>
    /// 便捷重载：声明 + 表面程序 → CSS（皮肤取档位声明的 <c>values.ui_skin</c>）。
    /// <para>玻璃档声明 <c>ui_skin=dark</c> 时，token 变量（<c>--bg/--fg/--agent-bg…</c>）必须按暗档投影，
    /// 否则 HTML 内容块仍按缺省 light 皮肤出白底。档未声明/无 <c>ui_skin</c> ⇒ 回落声明缺省皮肤（零回归）。</para>
    /// </summary>
    /// <param name="declaration">UI 声明。</param>
    /// <param name="program">表面程序（可空 ⇒ 回落声明缺省皮肤）。</param>
    /// <param name="profileId">外观档（可空 ⇒ <see cref="SurfaceProgramDeclaration.ActiveProfile"/>）。</param>
    public static string Project(
        UiDeclaration declaration,
        SurfaceProgramDeclaration? program,
        string? profileId = null)
    {
        var skin = program is null ? string.Empty : SurfaceResolver.SkinForProfile(program, profileId);
        return Project(declaration, string.IsNullOrWhiteSpace(skin) ? null : skin);
    }

    /// <summary>token 名 → CSS 变量名（下划线转连字符）。</summary>
    private static string Var(string token) => "--ui-" + token.Replace('_', '-');

    /// <summary>单元结构 → 选择器（cls 词以点连接；非法字符滤掉）。</summary>
    private static string Selector(IReadOnlyDictionary<string, string>? structure)
    {
        if (structure is null || !structure.TryGetValue("cls", out var cls)) return string.Empty;
        var classes = cls.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(IsSafeToken)
            .ToList();
        return classes.Count == 0 ? string.Empty : "." + string.Join(".", classes);
    }

    private static bool IsSafeToken(string token)
    {
        foreach (var ch in token)
        {
            if (!char.IsLetterOrDigit(ch) && ch != '-' && ch != '_') return false;
        }

        return token.Length > 0;
    }
}
