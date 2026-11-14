#nullable enable

using ECS.Core;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 分割面板内容最小宽校验结论（结论 + 数值，ECS 真源，非日志副产品）。
/// <para>写方：LayoutSystem（每次重算后对 scope 内分割容器判定）；消费方：同一校验段
/// <c>TryCorrectSplitterRatio</c> 以 <see cref="DeficitPx"/> 为输入把比例夹进可行域（结论不再只进日志）；
/// 其余读方为诊断/审计/门禁。
/// 语义：比例合法（含用户态缓存覆盖）但与内容最小宽冲突时，<see cref="Fits"/> = false 且
/// <see cref="DeficitPx"/> &gt; 0，按 <see cref="Verdict"/> 区分是哪一侧装不下。</para>
/// </summary>
public struct SplitterContentFitComponent : IComponent
{
    /// <summary>是否存在可判定的内容最小宽（false = 子树无 MinWidth 声明，结论不可用，不得当成「装得下」）。</summary>
    public bool Determined;

    /// <summary>两侧是否都装得下（仅在 <see cref="Determined"/> = true 时有意义）。</summary>
    public bool Fits;

    /// <summary>分割容器沿分割轴的物理尺寸。</summary>
    public int SplitterPx;

    /// <summary>分割条宽度（物理 px）。</summary>
    public int BarPx;

    /// <summary>当前生效比例（可能来自用户态缓存）。</summary>
    public double Ratio;

    public int FirstPanelPx;

    public int SecondPanelPx;

    public int FirstMinContentPx;

    public int SecondMinContentPx;

    /// <summary>两侧亏空之和（0 = 装得下）。</summary>
    public int DeficitPx;

    /// <summary>结论：fits / first-underflow / second-underflow / both-underflow / undetermined。</summary>
    public string Verdict;
}
