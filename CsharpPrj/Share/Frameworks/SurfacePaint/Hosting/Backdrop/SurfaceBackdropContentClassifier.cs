#nullable enable

using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 一次采集的**内容层结构事实**（页面级，不是逐卡）：落笔数 / 失败数 / 内容差分 / 页场差分。
/// <para>只带计数器，不带任何执行者叙述；分类只由这张表决定。</para>
/// </summary>
/// <param name="Painted">落笔成功的非玻璃控件数（结构事实，不等于像素产出）。</param>
/// <param name="Failed">落笔失败数。</param>
/// <param name="ContentDiffering">内容层相对页底的采样点差分（&gt;0 = 真内容）。</param>
/// <param name="PageDiffering">页场层相对不透明页色的采样点差分（&gt;0 = 页场有结构；-1 = 未测量）。</param>
public readonly record struct SurfaceContentEvidence(
    int Painted,
    int Failed,
    int ContentDiffering,
    int PageDiffering);

/// <summary>采集判定 + 内容态（**同一张表的两个投影**，不再由两处各自推断）。</summary>
/// <param name="Verdict">采集判定（决定帧是否可交付像素）。</param>
/// <param name="Reason">不可用原因（成功时为 <see cref="SurfaceCaptureReason.None"/>）。</param>
/// <param name="Content">内容层状态（决定摘哪些依赖背板像素的光学项）。</param>
public readonly record struct SurfaceContentVerdict(
    SurfaceCaptureVerdict Verdict,
    SurfaceCaptureReason Reason,
    SurfaceBackdropContent Content);

/// <summary>
/// 内容层的**唯一分类点**：像素事实 → 采集判定 + 内容态。
/// <para>为什么必须合并：旧实现由采集侧判「成功/平坦」，再由 Plate 侧按原因码字符串反推内容态，
/// 同一事实两条路径 ⇒ 新增一种内容态必须同时改两处，且跨层字面量无法被编译器约束。</para>
/// <para><c>PageDiffering &gt; 0</c> 是「页场有可模糊结构」的唯一证据：此时即便控件层零差分，
/// 内容态也记 <see cref="SurfaceBackdropContent.LowFrequency"/>（模糊可兑现，折射/色散不可兑现），
/// 而不是 <see cref="SurfaceBackdropContent.Flat"/>（后者会把 blur 一并摘掉 ⇒ <c>blur(flat)=flat</c>）。</para>
/// </summary>
public static class SurfaceBackdropContentClassifier
{
    /// <summary>按像素事实分类（全函数：任意输入都有确定输出）。</summary>
    /// <param name="evidence">采集结构事实。</param>
    public static SurfaceContentVerdict Classify(in SurfaceContentEvidence evidence)
    {
        // 页场比不透明页色多出结构 ⇒ 背板仍有可卷积的高频（丝带/纹理）。
        var pageHasStructure = evidence.PageDiffering > 0;

        if (evidence.Painted == 0)
        {
            // 有失败 ⇒ 先按失败归因；失败不得被「页场有结构」改判成成功。
            if (evidence.Failed > 0)
            {
                return new SurfaceContentVerdict(
                    SurfaceCaptureVerdict.Unavailable, SurfaceCaptureReason.Failed, SurfaceBackdropContent.Empty);
            }

            if (!pageHasStructure)
            {
                return new SurfaceContentVerdict(
                    SurfaceCaptureVerdict.Unavailable, SurfaceCaptureReason.ContentEmpty, SurfaceBackdropContent.Empty);
            }

            // 无控件内容，但页场层有结构：可交付（blur 有输入），明确不是「有内容」。
            return new SurfaceContentVerdict(
                SurfaceCaptureVerdict.Content, SurfaceCaptureReason.None, SurfaceBackdropContent.LowFrequency);
        }

        if (evidence.ContentDiffering > 0)
        {
            return new SurfaceContentVerdict(
                evidence.Failed == 0 ? SurfaceCaptureVerdict.Content : SurfaceCaptureVerdict.Partial,
                SurfaceCaptureReason.None,
                SurfaceBackdropContent.Present);
        }

        if (!pageHasStructure)
        {
            return new SurfaceContentVerdict(
                SurfaceCaptureVerdict.Unavailable, SurfaceCaptureReason.ContentFlat, SurfaceBackdropContent.Flat);
        }

        // 控件与页底零差分，但页场层有结构：低频内容态（部分失败仍按 Partial 可见化）。
        return new SurfaceContentVerdict(
            evidence.Failed == 0 ? SurfaceCaptureVerdict.Content : SurfaceCaptureVerdict.Partial,
            SurfaceCaptureReason.None,
            SurfaceBackdropContent.LowFrequency);
    }
}
