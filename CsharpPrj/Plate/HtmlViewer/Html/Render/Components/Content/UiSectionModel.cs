#nullable enable

using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>
/// 文本槽身份：<c>data-text-id = "&lt;Scope&gt;.&lt;Slot&gt;"</c>。
/// <para>Scope 语义 = **行作用域**（调用方须把行键纳入 Scope，如 <c>part:row</c>）——
/// 同一 Slot 在每行重复是常态，只有行作用域才能满足「同一分区内唯一」。</para>
/// <para>本类型是文本槽身份的唯一表示；禁在调用方手写 <c>scope + "." + slot</c>。</para>
/// </summary>
public readonly record struct UiTextSlotId(string Scope, string Slot)
{
    /// <summary>Scope 或 Slot 为空 ⇒ 身份不可判（框架 fail-fast 判据）。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Scope) || string.IsNullOrWhiteSpace(Slot);

    /// <inheritdoc />
    public override string ToString() => (Scope ?? string.Empty) + "." + (Slot ?? string.Empty);
}

/// <summary>分区可变性：引用位（整体只读）/ 运行位（条目可编辑）。</summary>
public enum UiSectionKind
{
    /// <summary>引用位：框架强制只读，忽略模型里的 Editable（INV-S1）。</summary>
    Ref = 0,

    /// <summary>运行位：逐文本槽出口由模型声明。</summary>
    Live = 1,
}

/// <summary>文本可编辑性：Editable 必须有路由+载荷；Readonly 必须有原因（INV-S2）。</summary>
public enum UiTextEditability
{
    /// <summary>可编辑（需 EditRoute ∧ EditPayload）。</summary>
    Editable = 0,

    /// <summary>只读（需 ReadonlyReason）。</summary>
    Readonly = 1,
}

/// <summary>文本槽的触发手势：单击 / 双击 / 无手势（默认双击，避免单击误进编辑）。</summary>
public enum UiEditGesture
{
    /// <summary>不提供编辑手势（只展示；仍可由外部命令驱动）。</summary>
    None = 0,

    /// <summary>单击触发编辑（触屏/降级形态）。</summary>
    Click = 1,

    /// <summary>双击触发编辑（默认）。</summary>
    DoubleClick = 2,
}

/// <summary>
/// 一条可见文本槽：身份 + 标签 + 值 + 出口（可编辑性/只读原因）+ 编辑态载荷。
/// <para>编辑态字段（<see cref="Editing"/> 为 true 时）为必填：<see cref="EditInputName"/> /
/// <see cref="CommitRoute"/> / <see cref="CommitPayload"/> / <see cref="CancelRoute"/> /
/// <see cref="CancelPayload"/> / <see cref="CommitLabel"/> / <see cref="CancelLabel"/>。</para>
/// <para>本记录零命令词：路由/载荷/按钮文案全部由调用方按自身命令面计算后传入。</para>
/// </summary>
public sealed record UiTextFieldModel(
    UiTextSlotId Id,
    string Label,
    string? Value,
    UiTextEditability Editability = UiTextEditability.Readonly,
    string? ReadonlyReason = null,
    string? EditRoute = null,
    string? EditPayload = null,
    bool Editing = false,
    string? Draft = null,
    string? Note = null,
    string? EditInputName = null,
    string? CommitRoute = null,
    string? CommitPayload = null,
    string? CancelRoute = null,
    string? CancelPayload = null,
    string? CommitLabel = null,
    string? CancelLabel = null,
    UiEditGesture EditGesture = UiEditGesture.DoubleClick);

/// <summary>
/// 分区一行：稳定键 + 标题 + 文本槽集合（+ 徽标/端口/选择载荷）。
/// <para><see cref="SelectRoute"/> 非空 ⇒ 该行整体可选择（引用位典型形态）。</para>
/// </summary>
public sealed record UiSectionRowModel(
    string Key,
    string Title,
    IReadOnlyList<UiTextFieldModel> Fields,
    string? Badge = null,
    IReadOnlyList<string>? Ports = null,
    string? SelectRoute = null,
    string? SelectPayload = null,
    bool Selected = false,
    // 行内子内容（非文本槽载体）：如「轮卡内的帧气泡」。null/空 ⇒ 模板不输出 body 槽（零回归）。
    UiMarkup? Body = null);

/// <summary>
/// 一个分区：可变性 + 作用域 + 标题 + 行集合（+ 空态）。
/// <para>空态不压平：<see cref="Rows"/> 为空时 <see cref="EmptyReason"/> 与
/// <see cref="EmptyText"/> 必须同时非空（INV-S4）。</para>
/// </summary>
public sealed record UiSectionModel(
    UiSectionKind Kind,
    string Scope,
    string Title,
    IReadOnlyList<UiSectionRowModel> Rows,
    string? EmptyReason = null,
    string? EmptyText = null,
    string? Summary = null,
    UiMarkup? Controls = null);
