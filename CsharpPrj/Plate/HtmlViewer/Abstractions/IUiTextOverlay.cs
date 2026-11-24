#nullable enable

using UiBackend.Html;

namespace UiBackend.Abstractions;

/// <summary>
/// 文本覆盖端口（运行期、会话级）：键 = (<c>Scope</c>, <c>Slot</c>)。
/// <para>框架只定端口，不实现存储（零 I/O、零领域词）；默认实现返回 null = 无覆盖。</para>
/// <para>消费方 = <see cref="UiTextResolution.Resolve"/>：覆盖优先于装配期页面文案与声明值。</para>
/// </summary>
public interface IUiTextOverlay
{
    /// <summary>取覆盖值；无覆盖 ⇒ null（禁以空串冒充覆盖）。</summary>
    string? TryGet(UiTextSlotId id);
}
