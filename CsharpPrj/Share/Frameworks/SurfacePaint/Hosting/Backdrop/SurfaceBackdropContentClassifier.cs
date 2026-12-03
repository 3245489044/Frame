#nullable enable

using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 一次背板采集的**结构证据**（页面级，不是逐卡）：与页底色的差分 + 相邻采样对的细节。
/// <para>只带可在同一张背板位图上复算的计数器，不带任何执行者叙述；分类只由这张表决定。</para>
/// <para>背板内容来源 = 页底色 + 声明页场 + 非玻璃控件层（排除玻璃面及其子树）。
/// 控件落笔数（<c>Painted/Excluded/Failed</c>）只进事实明细，不参与本分类：
/// 分类只回答「这张背板有没有可折射结构」，不回答「控件树画了几张」。</para>
/// </summary>
/// <param name="Differing">相对页底色（不透明页色）有差分的采样点数（&gt;0 = 页场真的落成了像素）。</param>
/// <param name="Pairs">参与细节判定的相邻采样对总数（横向 + 纵向）。</param>
/// <param name="Detailed">上述邻对中色彩跳变超过细节阈值的对数（&gt;0 = 有可折射的方向性结构）。</param>
public readonly record struct SurfaceContentEvidence(
    int Differing,
    int Pairs,
    int Detailed);

/// <summary>采集判定 + 内容态（**同一张表的两个投影**，不再由两处各自推断）。</summary>
/// <param name="Verdict">采集判定（决定帧是否可交付像素）。</param>
/// <param name="Reason">不可用原因（成功时为 <see cref="SurfaceCaptureReason.None"/>）。</param>
/// <param name="Content">内容层状态（决定摘哪些依赖背板像素的光学项）。</param>
public readonly record struct SurfaceContentVerdict(
    SurfaceCaptureVerdict Verdict,
    SurfaceCaptureReason Reason,
    SurfaceBackdropContent Content);

/// <summary>
/// 内容层的**唯一分类点**：背板结构证据 → 采集判定 + 内容态。
/// <para>为什么必须合并：旧实现由采集侧判「成功/平坦」，再由 Plate 侧按原因码字符串反推内容态，
/// 同一事实两条路径 ⇒ 新增一种内容态必须同时改两处，且跨层字面量无法被编译器约束。</para>
/// <para>判据（封闭枚举，逐行可判）：</para>
/// <list type="bullet">
/// <item><c>Differing == 0</c> ⇒ <see cref="SurfaceCaptureVerdict.Content"/> + <see cref="SurfaceBackdropContent.Flat"/>
/// （有像素但整层等于页底色；像素必须保留，供光学层自行决定摘哪些项）；</item>
/// <item><c>Differing &gt; 0</c> 且细节占比 ≥ <see cref="DetailPercent"/> ⇒
/// <see cref="SurfaceBackdropContent.Present"/>（可支撑折射/色散）；</item>
/// <item>其余 ⇒ <see cref="SurfaceBackdropContent.LowFrequency"/>（可卷积但无方向性细节，只给 blur）。</item>
/// </list>
/// <para><see cref="SurfaceBackdropContent.Empty"/> 不由本分类器产出：页场不可得是**供给轴**事实
/// （帧显式不可用 + <c>backdrop.state</c>），R3 已规定内容事实缺失不得拿来降级。</para>
/// <para>Flat 是「成功但没有结构」，不是失败：判 <see cref="SurfaceCaptureVerdict.Unavailable"/> 会让生产者
/// 销毁位图，下游 blur/折射同时失去输入（G1/G3 的根因）。</para>
/// </summary>
public static class SurfaceBackdropContentClassifier
{
    /// <summary>相邻采样对的「细节」阈值（B+G+R 绝对差之和）。</summary>
    /// <remarks>
    /// 平滑渐变在采样跨步（约 sqrt(面积/4096) 像素）上的理论差值远低于本值：
    /// 3072 宽全幅黑→白、跨步 36–37px 时约 9.2，故任何平滑渐变都不会被误判为有细节。
    /// </remarks>
    public const int DetailDelta = 24;

    /// <summary>判「有方向性细节」所需的最小细节对占比（百分点）。</summary>
    /// <remarks>
    /// 实测分离度（同一栅格/阈值，横向+纵向采样对）：平滑艺术壁纸 4.33%（dawn）、4.38%（窗口实拍）；
    /// 结构场景 21.68%（验收栅格）、30.85%（夜空星点）、83.81%（各向同性噪点）。
    /// 10 = 平滑上沿的 2.3 倍、结构下沿的 0.46 倍，取两侧都留余量的保守分界。
    /// </remarks>
    public const int DetailPercent = 10;

    /// <summary>按背板结构证据分类（全函数：任意输入都有确定输出）。</summary>
    /// <param name="evidence">背板结构证据。</param>
    public static SurfaceContentVerdict Classify(in SurfaceContentEvidence evidence)
    {
        if (evidence.Differing <= 0)
        {
            // 有像素层但与页底色零差分：判成功 + 内容态 Flat，位图必须保留。
            // 是否摘除 blur/折射由光学层按内容态决定，供给层不得替它销毁像素。
            return new SurfaceContentVerdict(
                SurfaceCaptureVerdict.Content, SurfaceCaptureReason.None, SurfaceBackdropContent.Flat);
        }

        // Pairs == 0 只说明本拍没有相邻采样对（极小窗口/全同色），不是「低频内容」：
        // 仍落 LowFrequency 只为词表闭合，诊断日志必须按「无样本」读。
        var detailed = evidence.Pairs > 0
                       && evidence.Detailed * 100 >= evidence.Pairs * DetailPercent;

        return new SurfaceContentVerdict(
            SurfaceCaptureVerdict.Content,
            SurfaceCaptureReason.None,
            detailed ? SurfaceBackdropContent.Present : SurfaceBackdropContent.LowFrequency);
    }
}
