#nullable enable

namespace FrontEndDriven.Abstractions;

/// <summary>
/// 布局物理投影出口（<c>Rendering/Layout</c> 唯一需要的形状）。
/// <para>目的：把「布局重算」与「把结果写回宿主控件 Bounds」解耦——布局子系统只认这个出口面，
/// 具体投影实现（WinForms <c>LayoutProjector</c>）归宿主侧，避免 <c>Rendering</c> 反向依赖 <c>Hosting</c>。</para>
/// <para>实现契约：只做 Bounds 差异投影，不碰结构/属性/状态；同一 scope 重复调用幂等。</para>
/// </summary>
public interface ILayoutProjectionSink
{
    /// <summary>把指定 scope 的布局结果按差异投影到物理控件。</summary>
    /// <param name="scope">作用域；空/空白按全量处理（由实现裁决并记录）。</param>
    /// <returns>实际发生投影的控件数。</returns>
    int ProjectScope(string scope);
}
