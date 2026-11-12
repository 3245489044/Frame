#nullable enable

namespace Share.Conversation.Rendering.Surface;

/// <summary>交互态受控词（9 值；唯一状态词表，载体禁自定义状态名，也禁按控件另立词）。</summary>
public enum VisualState
{
    /// <summary>默认（合并器兜底）。</summary>
    Idle = 0,

    /// <summary>指针悬停。</summary>
    Hover = 1,

    /// <summary>按下未抬起。</summary>
    Pressed = 2,

    /// <summary>键盘焦点可见。</summary>
    Focus = 3,

    /// <summary>选中/勾选/当前项。</summary>
    Selected = 4,

    /// <summary>不可交互（级联到子元素）。</summary>
    Disabled = 5,

    /// <summary>进行中。</summary>
    Loading = 6,

    /// <summary>校验失败/错误。</summary>
    Error = 7,

    /// <summary>事实缺失（显式占位；对齐 VisibleValue）。</summary>
    Unknown = 8,
}

/// <summary>指针层（载体本地产生，频率随指针；不进总线、不进刷新）。</summary>
/// <remarks>按位组合：按下同时意味着悬停；焦点与悬停可共存，故为标志位而非互斥枚举。</remarks>
[Flags]
public enum PointerPhase
{
    Idle = 0,
    Hover = 1,
    Pressed = 2,
    FocusVisible = 4,
}

/// <summary>语义层（业务真源，低频，经刷新到达；与指针层互不改写）。</summary>
[Flags]
public enum SemanticState
{
    None = 0,
    Selected = 1,
    Disabled = 2,
    Loading = 4,
    Error = 8,
    Unknown = 16,
}

/// <summary>状态 id 单源（载体属性取值；禁各处手写字符串字面量）。</summary>
public static class VisualStateIds
{
    public const string Idle = "idle";
    public const string Hover = "hover";
    public const string Pressed = "pressed";
    public const string Focus = "focus";
    public const string Selected = "selected";
    public const string Disabled = "disabled";
    public const string Loading = "loading";
    public const string Error = "error";
    public const string Unknown = "unknown";

    /// <summary>状态 → 载体 id。</summary>
    /// <param name="state">状态。</param>
    public static string Of(VisualState state) => state switch
    {
        VisualState.Hover => Hover,
        VisualState.Pressed => Pressed,
        VisualState.Focus => Focus,
        VisualState.Selected => Selected,
        VisualState.Disabled => Disabled,
        VisualState.Loading => Loading,
        VisualState.Error => Error,
        VisualState.Unknown => Unknown,
        _ => Idle,
    };

    /// <summary>状态 → 属性值（<see cref="VisualState.Idle"/> ⇒ null：无状态不写属性）。</summary>
    /// <param name="state">状态。</param>
    public static string? Attribute(VisualState state)
        => state == VisualState.Idle ? null : Of(state);
}
