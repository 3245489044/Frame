#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 呈现模型/意图的**唯一文本化入口**：<c>legacy</c> 与 <c>composed</c> 两个受控码只在此产出。
/// <para>为什么单列：同一窗口曾同时存在「计划来源写 composed、心跳实跑写 legacy」两套拼装
/// （2026-11-18 glass_panel 现场），下游读者无法区分「申请」与「生效」；而字面量散写使
/// 任何一处改动都不会被另一处发现。</para>
/// <para>边界：本类只做布尔 → 受控码，不裁决模型迁移（迁移唯一写点仍是 <c>ObservePresent</c>）。</para>
/// </summary>
public static class SurfacePresentModelText
{
    /// <summary>生效像素所有者 = 整窗合成。</summary>
    public const string Composed = "composed";

    /// <summary>生效像素所有者 = 控件自绘。</summary>
    public const string Legacy = "legacy";

    /// <summary>布尔 → 受控码（唯一拼装点；其它面禁写三元式）。</summary>
    /// <param name="composed">是否由整窗合成接管。</param>
    public static string Of(bool composed) => composed ? Composed : Legacy;
}
