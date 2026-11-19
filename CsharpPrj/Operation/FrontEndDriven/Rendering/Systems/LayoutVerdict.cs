namespace FrontEndDriven.Rendering.Systems;

/// <summary>
/// 布局裁决单对象（G5）：一轮结算的「是否收敛 / 还有多少未稳定 / 趟数」只在这里判定一次，
/// 日志出口与统计出口只做投影。
/// <para>不变量（互斥语义闭合）：<see cref="Converged"/> ⇒ <see cref="Remaining"/> == 0。
/// 历史缺陷：<c>Layout_Pending_Unsettled</c> 文案称「收敛判据已追平」却同时带 <c>passes=0, remaining=33</c>，
/// 319ms 后同一 scope 又判 <c>converged=true</c> —— 两个结论来自两个各自判定的出口，不在同一对象上。</para>
/// <para>crit:micro —— 本对象只承载布局结算事实，不作为「界面正确」的放行依据。</para>
/// </summary>
public readonly struct LayoutVerdict
{
    private LayoutVerdict(int passes, int remaining, bool passesExhausted)
    {
        Passes = passes;
        Remaining = remaining;
        PassesExhausted = passesExhausted;
    }

    /// <summary>本轮实际结算趟数。</summary>
    public int Passes { get; }

    /// <summary>本轮结束时仍未稳定的实体数（不写 0 尺寸假几何）。</summary>
    public int Remaining { get; }

    /// <summary>趟数耗尽（或内核已判未收敛）：真正的「轮次耗尽」判据，与「暂时未结算完」区分。</summary>
    public bool PassesExhausted { get; }

    /// <summary>收敛 = 无未稳定实体 ∧ 趟数未耗尽（唯一判据）。</summary>
    public bool Converged => Remaining == 0 && !PassesExhausted;

    /// <summary>仍有未稳定实体（与 <see cref="Converged"/> 互斥）。</summary>
    public bool Unsettled => Remaining > 0;

    /// <summary>
    /// 由内核结算结果构造：<paramref name="converged"/> 只作为「未耗尽」的输入，
    /// 最终 <see cref="Converged"/> 仍要求 <paramref name="remaining"/> == 0。
    /// </summary>
    public static LayoutVerdict Of(int passes, int remaining, bool converged, int maxPasses)
        => new(passes, remaining < 0 ? 0 : remaining, !converged || passes >= maxPasses);
}
