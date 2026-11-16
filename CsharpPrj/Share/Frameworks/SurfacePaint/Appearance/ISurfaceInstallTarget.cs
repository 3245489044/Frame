#nullable enable

using Card.Contract.Plan;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Appearance;

/// <summary>
/// 载体安装目标（端口）：装配事务与载体状态之间**唯一**的写面。
/// <para>安装器只经本端口翻转 owner-draw / 重挂 / 卸载；实现方不得抛（失败以 false + 原因交回事务）。</para>
/// </summary>
public interface ISurfaceInstallTarget
{
    /// <summary>属性写面通道 id（声明 caps 键前缀；由组合根给出，框架不猜）。</summary>
    string PropertyChannelId { get; }

    /// <summary>页面底色兜底值（未声明不透明 fill 时使用；框架不得引用平台色常量）。</summary>
    int DefaultPageFillArgb { get; }

    /// <summary>
    /// 写出口决策源（Card 计划；null ⇒ 未装载声明，产物不带决策）。
    /// <para>安装器只把本值转交计划装配点，禁在框架侧重算「透不透」。</para>
    /// </summary>
    IUiSurfaceDecisionSource? SurfaceDecisions { get; }

    /// <summary>owner-draw 开关（**写者唯一**：安装器经本端口写入）。</summary>
    bool OwnerDrawEnabled { get; set; }

    /// <summary>登记引擎光 look 子集（引擎侧仍可派生缺省字段）。</summary>
    /// <param name="look">光 look 子集。</param>
    void SetEngineLight(SurfaceLightLook look);

    /// <summary>按新目录重挂已挂控件（换档/重装配后调用）。</summary>
    void RefreshAttached();

    /// <summary>卸载 owner-draw 接线。</summary>
    void DisableOwnerDraw();
}
