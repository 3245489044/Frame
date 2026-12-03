#nullable enable

namespace UiBackend;

/// <summary>
/// 玻璃三轴投影（K4 适配器）：身份（是什么）/ 需求（本拍要不要背板像素）/ 推进（要不要造拍）。
/// <para>不可表达：推进轴只取自身份轴（<see cref="Advance"/> == <see cref="Identity"/>），
/// 需求轴在结构上不参与推进判定（2026-12-03 复发 R6 的修法）。</para>
/// <para>原因码由本投影单源产出，调用方不得覆写（禁 <c>reason = 常量</c> 分支）。</para>
/// </summary>
/// <param name="Identity">是否仍是玻璃面（声明 × 档位；内容态不参与）。</param>
/// <param name="Demand">本拍是否需要背板像素（内容/供给）。</param>
/// <param name="Advance">本拍是否需要推进（= 身份轴）。</param>
/// <param name="Reason">受控原因码（由三轴投影产出）。</param>
public readonly record struct SurfaceGlassAxes(bool Identity, bool Demand, bool Advance, string Reason)
{
    /// <summary>无玻璃事实（身份未知 ⇒ 不推进，原因显式）。</summary>
    public static readonly SurfaceGlassAxes None = new(false, false, false, "identity-unknown");

    /// <summary>由玻璃选层结论投影三轴（单参数重载的唯一入口，避免与「构造规格」同名重载混淆）。</summary>
    /// <param name="spec">选层结论。</param>
    public static SurfaceGlassAxes FromSpec(SurfaceGlassSpec spec)
        => From(SurfaceGlassOpticsPolicy.Describe(spec));

    /// <summary>由玻璃事实投影三轴；推进只读身份轴。</summary>
    /// <param name="facts">玻璃事实（<see cref="SurfaceGlassSpec.Describe"/> 的产物）。</param>
    public static SurfaceGlassAxes From(in SurfaceGlassBackdropFacts facts)
        => new(facts.IsGlass, facts.NeedsBackdropPixels, facts.IsGlass, ReasonOf(in facts));

    /// <summary>受控原因码（投影层唯一产出点）。</summary>
    /// <param name="facts">玻璃事实。</param>
    public static string ReasonOf(in SurfaceGlassBackdropFacts facts)
    {
        if (!facts.IsGlass) return "identity-none";
        if (facts.NeedsBackdropPixels) return "demand-backdrop";
        if (facts.HasBackdropOptics) return "demand-suppressed";
        return "demand-none";
    }
}
