#nullable enable

namespace Common.PlaceholderFramework.Handlers;

/// <summary>
/// 「值为 null」的渲染令牌：载荷键存在、但值为 null 时渲染为 <see cref="Text"/>，
/// 不得落成 <c>{name:unbound}</c>（对象字面量形态会与「模板未绑定」混淆）。
/// <para>与「模板要求但调用点未提供」是两个事实：后者仍保留 unbound 标记与契约违例出口。</para>
/// </summary>
public static class LogValueAbsent
{
    public const string Text = "absent";
}
