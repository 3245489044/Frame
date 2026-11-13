namespace Modules.Hardware.Graphics;

/// <summary>
/// 帧级可判据事实出口（载体中立）。
/// <para>框架（帧泵/渲染编排）只经本端口报告"这一拍发生了什么"，
/// 不再静态直调具体后端的诊断类（反向边：框架 → 后端）。</para>
/// <para>出口能力是契约的一部分：实现方必须给出真实落点（日志/环形缓冲/上抛），
/// 不允许用空实现把事实吞掉（<c>axioms:AX.NoSilentOutlet</c>）。</para>
/// </summary>
public interface IFrameFactSink
{
    /// <summary>报告一条帧级事实。<paramref name="event"/> 是稳定键（可 grep），<paramref name="detail"/> 是结构化明细。</summary>
    void ReportFrameFact(string @event, string detail);
}
