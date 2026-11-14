#nullable enable

namespace Share.SurfacePaint.Diagnostics;

/// <summary>
/// 像素判据分支（**唯一分支编码**；调用方只按本值选文案，禁再自行比较阈值）。
/// </summary>
public enum SurfacePixelVerdictBranch
{
    /// <summary>通过（实测最大偏移落在判据区间内）。</summary>
    Matched = 0,

    /// <summary>等于基线模式：实测最大偏移超过容差 ε（<c>max &gt; ε</c>，即「没回到基线」）。</summary>
    BaselineExceeded = 1,

    /// <summary>上下界模式：实测最大偏移低于下界（<c>max &lt; MinDelta</c>，即「材质没落像素」）。</summary>
    BelowMinimum = 2,

    /// <summary>上下界模式：实测最大偏移高于上界（<c>max &gt; MaxDelta</c>，即「偏移超界」）。</summary>
    AboveMaximum = 3,

    /// <summary>
    /// 不可判定：入参不是有限数（NaN）。「测不到」是 ⊥，不得投影成 <see cref="Matched"/>。
    /// </summary>
    Undeterminable = 4,
}

/// <summary>
/// 判据结论（唯一产物）：分支 + 本次生效的区间（<see cref="LowerBound"/>/<see cref="UpperBound"/> 只用于文案复述）。
/// </summary>
/// <param name="Branch">分支（同时是文案键；只有 <see cref="SurfacePixelVerdictBranch.Matched"/> 算通过）。</param>
/// <param name="LowerBound">本次生效下界（等于基线模式恒 0）。</param>
/// <param name="UpperBound">本次生效上界（等于基线模式 = ε）。</param>
public readonly record struct SurfacePixelVerdict(
    SurfacePixelVerdictBranch Branch, double LowerBound, double UpperBound)
{
    /// <summary>是否通过（只有 <see cref="SurfacePixelVerdictBranch.Matched"/> 算通过）。</summary>
    public bool Passed => Branch == SurfacePixelVerdictBranch.Matched;
}

/// <summary>
/// 「一个区域 / 一个控件算不算有像素、算不算画对了」的**唯一判据执行点**（纯数值，零载体依赖）。
/// <para>为什么必须单源：同一组三分支（等于基线 ε / 下界 MinDelta / 上界 MaxDelta）此前在
/// <c>SkinInspector</c> 的 inspect、region、against 三条入口各写一遍，容差或比较口径改一处必漏两处；
/// 现由本核唯一判定，Paint 侧只保留「criteria → 入参」映射与按 <see cref="SurfacePixelVerdictBranch"/> 选文案。</para>
/// <para>与旧三份实现的等价性（逐分支，非重写）：</para>
/// <list type="number">
/// <item>等于基线模式：旧实现只判 <c>max &gt; ε</c> 一个上界；旧 against 把它写成 <c>lower=0, upper=ε</c>，
/// 而实测入参是 RGBA 欧氏距离（恒 ≥ 0）⇒ <c>max &lt; 0</c> 在可达域恒假 ⇒ 两形态在可达域等价，本核按前者表达。</item>
/// <item>唯一的形式差异在**不可达域**（max &lt; 0，距离不可能产生）：旧 against 判红，旧 inspect/region 判通过，
/// 本核取后者（2:1）；不为此加 <c>max &lt; 0</c> 死分支（该域不会出现在任何观测里）。</item>
/// <item>上下界模式：先下界后上界（与三份旧实现的比较顺序一致）。</item>
/// <item>NaN 必须显式拦下：NaN 参与 <c>&gt;</c>/<c>&lt;</c> 恒为 false，若不先判会静默落入
/// <see cref="SurfacePixelVerdictBranch.Matched"/>，把「测不到」当成「通过」。</item>
/// <item>通过分支不产出任何像素结论：调用方仍须追加「渲染正确性不可判定」缺口文本。</item>
/// </list>
/// </summary>
public static class SurfacePixelVerdictKernel
{
    /// <summary>
    /// 判据核：三输入（模式/容差/上下界）+ 实测最大偏移 ⇒ 唯一分支。
    /// </summary>
    /// <param name="expectBaseline">true ⇒ 等于基线模式（只判上界 ε）。</param>
    /// <param name="baselineEpsilon">等于基线模式的容差（RGBA 距离）。</param>
    /// <param name="minDelta">上下界模式的下界（0 ⇒ 下界恒成立）。</param>
    /// <param name="maxDelta">上下界模式的上界（<see cref="double.PositiveInfinity"/> ⇒ 上界恒成立）。</param>
    /// <param name="observedMaxDelta">实测最大偏移（相对基线或相对快照，由调用方定义，本核不自取）。</param>
    public static SurfacePixelVerdict Judge(
        bool expectBaseline, double baselineEpsilon, double minDelta, double maxDelta, double observedMaxDelta)
    {
        // 「测不到」是 ⊥ 而不是 T：NaN 与任何数比较恒为 false，不先拦下就会落到 Matched。
        // 上/下界同样必须可比较（NaN 阈值会让任何实测值都「不越界」）。
        if (double.IsNaN(observedMaxDelta)
            || double.IsNaN(baselineEpsilon) || double.IsNaN(minDelta) || double.IsNaN(maxDelta))
        {
            var low = expectBaseline ? 0 : minDelta;
            var high = expectBaseline ? baselineEpsilon : maxDelta;
            return new SurfacePixelVerdict(SurfacePixelVerdictBranch.Undeterminable, low, high);
        }

        if (expectBaseline)
        {
            // 等于基线模式：下界恒 0（RGBA 距离非负），越界只可能是「没回到基线」。
            return new SurfacePixelVerdict(
                observedMaxDelta > baselineEpsilon
                    ? SurfacePixelVerdictBranch.BaselineExceeded
                    : SurfacePixelVerdictBranch.Matched,
                0,
                baselineEpsilon);
        }

        if (observedMaxDelta < minDelta)
            return new SurfacePixelVerdict(SurfacePixelVerdictBranch.BelowMinimum, minDelta, maxDelta);

        return new SurfacePixelVerdict(
            observedMaxDelta > maxDelta
                ? SurfacePixelVerdictBranch.AboveMaximum
                : SurfacePixelVerdictBranch.Matched,
            minDelta,
            maxDelta);
    }
}
