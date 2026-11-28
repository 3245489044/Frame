using System;

namespace ContractFramework.Observability;

/// <summary>一等维度值的可见化三态（禁静默出口 U；unknown-visibility）。</summary>
public enum VisibilityState
{
    /// <summary>有值。</summary>
    Known,

    /// <summary>适用但缺值（应有却无）⇒ 须显式渲染占位。</summary>
    Unknown,

    /// <summary>对该实体不适用（声明面判定，非「值恰好为空」）⇒ 允许不渲染（⊥）。</summary>
    NotApplicable,
}

/// <summary>
/// 一等维度值的三态载体（禁静默出口 U）—— 消除「<c>null</c> / <c>""</c> 同时承载
/// <see cref="VisibilityState.Unknown"/> 与 <see cref="VisibilityState.NotApplicable"/>」的语义重载。
/// <para>
/// 判据：<see cref="VisibilityState.Unknown"/> ⇔ 声明面 applicable ∧ ¬present；
/// <see cref="VisibilityState.NotApplicable"/> ⇔ 声明面 ¬applicable
/// （<c>applicable</c> 由层级 Schema 声明驱动，禁由「值是否为空」推断）。
/// </para>
/// <para>
/// 供数侧单点：三态 → 可渲染文本的转换只经 <see cref="Render"/>（占位形态经 <see cref="UnknownTokens"/> 单源），渲染侧不再判空。
/// </para>
/// </summary>
/// <typeparam name="T">维度值类型。</typeparam>
public readonly record struct VisibleValue<T>(T? Value, VisibilityState State)
{
    /// <summary>有值。</summary>
    public static VisibleValue<T> Known(T value) => new(value, VisibilityState.Known);

    /// <summary>适用但缺值（应有却无）。</summary>
    public static VisibleValue<T> Unknown() => new(default, VisibilityState.Unknown);

    /// <summary>不适用（⊥；允许不渲染）。</summary>
    public static VisibleValue<T> NotApplicable() => new(default, VisibilityState.NotApplicable);

    /// <summary>是否应产出可见占位（Unknown ⇒ 是；Known / NotApplicable ⇒ 否）。</summary>
    public bool NeedsPlaceholder => State == VisibilityState.Unknown;

    /// <summary>是否允许不渲染（⊥）。</summary>
    public bool IsSuppressed => State == VisibilityState.NotApplicable;

    /// <summary>
    /// 渲染为可显示文本：Known ⇒ 值（值空则回落占位）；Unknown ⇒ 占位；NotApplicable ⇒ 空串（⊥，不渲染）。
    /// 渲染侧据本结果直接呈现，不再判空（禁判空即隐藏）。
    /// </summary>
    /// <param name="dimension">维度名（占位形态经 <see cref="UnknownTokens.For"/> 单源）。</param>
    public string Render(string? dimension = null)
        => State switch
        {
            VisibilityState.Known => Value?.ToString() is { Length: > 0 } s ? s : UnknownTokens.For(dimension),
            VisibilityState.Unknown => UnknownTokens.For(dimension),
            _ => string.Empty,
        };

    /// <summary>
    /// 渲染为「文本 + 原因码」二元组（供数侧单点，渲染侧不再判空/拼原因）：
    /// Known ⇒ 值（值空回落占位，原因码 null）；Unknown ⇒ 占位 + 原因码；NotApplicable ⇒ 调用方给的短占位（默认空串 = ⊥ 不渲染）。
    /// <para>原因码与文本同源产出：禁调用方自拼 <c>text + " (" + code + ")"</c>（第二套格式）。</para>
    /// </summary>
    /// <param name="unknownText">未知占位文本（null ⇒ 经 <see cref="UnknownTokens.For"/> 单源）。</param>
    /// <param name="notApplicableText">不适用短占位（null ⇒ 空串，不做占位）。</param>
    /// <param name="reasonCode">未知原因码（Unknown 时透传；Known/NotApplicable 恒 null）。</param>
    public VisibleText ToVisibleText(
        string? unknownText = null, string? notApplicableText = null, string? reasonCode = null)
    {
        var placeholder = unknownText ?? UnknownTokens.For(null);
        return State switch
        {
            VisibilityState.Known => new VisibleText(
                Value?.ToString() is { Length: > 0 } s ? s : placeholder, null),
            VisibilityState.Unknown => new VisibleText(placeholder, reasonCode),
            _ => new VisibleText(notApplicableText ?? string.Empty, null),
        };
    }
}

/// <summary>可见值文本（文本 + 原因码；原因码仅在 Unknown 时非空）。</summary>
/// <param name="Text">可显示文本（Unknown 时恒非空：占位形态）。</param>
/// <param name="ReasonCode">未知原因码（Known/NotApplicable ⇒ null）。</param>
public readonly record struct VisibleText(string Text, string? ReasonCode);
