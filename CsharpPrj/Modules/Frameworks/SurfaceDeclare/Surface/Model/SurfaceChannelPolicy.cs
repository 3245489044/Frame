#nullable enable

namespace Share.Conversation.Rendering.Surface;

/// <summary>换肤通道（**载体无关**的判据取值域；绘制、断言、日志共用）。</summary>
public enum SurfaceChannelKind
{
    /// <summary>owner-draw：像素由窗口帧/合成器提供，材质必须挂载。</summary>
    OwnerDraw = 0,

    /// <summary>属性通道：材质投影器接管 BackColor 等属性，不要求绘制材质。</summary>
    Property = 1,

    /// <summary>不在任何换肤通道（永不换肤）。</summary>
    Unsupported = 2,
}

/// <summary>
/// 通道判据（**唯一实现**）：通道 = 族策略的纯函数，禁再由控件类型白名单另判一遍。
/// <para>为什么必须单源：族表若声明 <c>OwnerDrawContainer</c> 而通道判据另有一张「自绘内容 ⇒ 属性通道」的名单，
/// 二者一旦给出相反结论，族声明的材质槽/边缘模式/最低档全部静默失效（这正是 GroupBox/Label 的实际状态）。</para>
/// <para>判据载体 = 族声明表（结构事实），可被任意复核者按表复算。</para>
/// </summary>
public static class SurfaceChannelPolicy
{
    /// <summary>族 → 通道（族未登记 ⇒ <see cref="SurfaceChannelKind.Unsupported"/>）。</summary>
    /// <param name="family">控件族声明（可空）。</param>
    public static SurfaceChannelKind ChannelOf(SurfaceControlFamilySpec? family)
        => family?.Strategy switch
        {
            // CustomPaint = 原生控件的外壳由宿主自绘（有独立绘制面与会话），不是属性投影。
            SurfaceStrategy.OwnerDrawContainer or SurfaceStrategy.InheritParent or SurfaceStrategy.CustomPaint
                => SurfaceChannelKind.OwnerDraw,
            SurfaceStrategy.PropertyFace => SurfaceChannelKind.Property,
            _ => SurfaceChannelKind.Unsupported,
        };
}
