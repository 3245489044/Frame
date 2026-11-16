#nullable enable

using Card.Contract.Plan;

namespace FrontEndDriven.WinForms.Paint.Carrier.Planning;

/// <summary>
/// 表面决策源的跨装配边界出口（**只读**）：Agent.Ui 装配聚拢模块时注入 Frame 侧。
/// <para>为什么需要：<see cref="CardUiPlanHost"/> 属宿主内部装配件，Frame/Agent 侧不得直接依赖其实现；
/// 本类只暴露接口，实现仍由宿主唯一的 Card 计划提供（禁在此重算）。</para>
/// </summary>
public static class UiSurfaceDecisionAccess
{
    /// <summary>当前进程的逐槽决策源（未装载声明 ⇒ null，消费方显式降级）。</summary>
    public static IUiSurfaceDecisionSource? Current => CardUiPlanHost.DecisionSource();
}
