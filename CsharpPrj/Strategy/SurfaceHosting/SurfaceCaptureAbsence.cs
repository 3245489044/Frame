#nullable enable

using System;
using System.Text;
using Share.SurfacePaint.Hosting;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 「本拍无采集输入」的**封闭原因集**：端口只能给出这几个成员，后缀只能是成员名的机械派生。
/// <para>为什么不用自由字符串：原因码一旦可以是任意拼写，判据就无法聚合，也无法与日志/健康行的
/// 同一字段对账；而「null 表示未知」会造出第三态（未知 / 空串 / 已给），把「没上报」和「上报为空」
/// 混成同一件事。这里用 <see cref="NotAttempted"/> 显式承担「没有尝试」，不留第三态。</para>
/// <para>「采集进行中」与「采集失败」是两个成员，不得共用一个 null：<see cref="ViewportInvalid"/> 陈述
/// 「本拍视口暂时不可成像（布局尚未落定）」——这是**进行中**；<see cref="CaptureEmpty"/> 陈述
/// 「采集跑完了、视口有效、但一张可成像的卡都没有」——这是**结果为空**。两者对「能否沿用上一拍输入」
/// 的答案相反，合并成同一个 null 会让这个答案无法给出。</para>
/// <para>这是**采集缺席**的原因，不是**窗口可用性**的判定：<see cref="WindowDisposed"/> 只陈述
/// 「窗体已释放」，不陈述「窗口不存在/不可用」——本段没有任何代码检测过窗口存在性。</para>
/// </summary>
public enum SurfaceCaptureAbsence
{
    /// <summary>本拍根本没有发起采集（未到采集时机 / 入口未进入）。默认值即此态。</summary>
    NotAttempted = 0,

    /// <summary>封送在途超过上界被放弃（本拍没有等到执行机会）。</summary>
    MarshalTimeout,

    /// <summary>采集体执行完成、视口有效，但没有产出任何可成像卡片（合法的空集）。</summary>
    CaptureEmpty,

    /// <summary>窗口/控件视口暂时无效（布局尚未落定）：本拍**还无法成像**，不是采集失败。</summary>
    ViewportInvalid,

    /// <summary>窗体已释放/正在释放（采集入口直接返回）。</summary>
    WindowDisposed,
}

/// <summary>枚举到受控 token 的**唯一**映射（机械派生，禁手写第二份表）。</summary>
public static class SurfaceCaptureAbsenceTokens
{
    /// <summary><c>MarshalTimeout</c> ⇒ <c>marshal-timeout</c>（大写字母前加连字符并全小写）。</summary>
    public static string ToToken(this SurfaceCaptureAbsence reason)
    {
        var name = reason.ToString();
        if (name.Length == 0) return "not-attempted";

        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            if (char.IsUpper(ch))
            {
                if (i > 0) builder.Append('-');
                builder.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }
}

/// <summary>
/// 一次采集尝试的**完整结果**：要么给出输入，要么给出一个显式缺席原因——没有第三态。
/// <para>为什么把两者绑成一个值：输入与缺席由同一个采集入口在同一次调用里同时决定。拆成
/// 「返回 null」＋「另调一个原因回调」会让同一个事实有两份状态，调用方永远无法证明两份一致，
/// 而「拿不到就回写成空」的循环正是从这种拆分里长出来的。</para>
/// <para><b>沿用不是缺席</b>：<see cref="IsReused"/> 是**产出**的一种来源（本拍没发起采集、沿用上一拍可用输入），
/// 它与 <see cref="SurfaceCaptureAbsence"/> 的成员集合正交——把「沿用」塞进缺席枚举会让
/// 「有输入」与「没输入」共用同一个字段，判据再次不可聚合。</para>
/// <para><c>default</c> = <see cref="SurfaceCaptureAttempt.None"/>（本拍未尝试），因此默认值本身是合法状态。</para>
/// </summary>
public readonly record struct SurfaceCaptureAttempt
{
    private readonly SurfaceFrameInput? _input;
    private readonly SurfaceCaptureAbsence _absence;
    private readonly bool _reused;

    private SurfaceCaptureAttempt(SurfaceFrameInput? input, SurfaceCaptureAbsence absence, bool reused)
    {
        _input = input;
        _absence = absence;
        _reused = reused;
    }

    /// <summary>本拍是否拿到了输入。</summary>
    public bool Produced => _input is not null;

    /// <summary>
    /// 本拍输入是否来自**沿用**（未发起采集，用上一拍可用输入）。
    /// <para>只有 <see cref="Produced"/> 为真时才有意义：缺席拍既不是新采集，也不是沿用。</para>
    /// </summary>
    public bool IsReused => _reused && _input is not null;

    /// <summary>本拍输入（未产出 ⇒ null，原因看 <see cref="Absence"/>）。</summary>
    public SurfaceFrameInput? Input => _input;

    /// <summary>
    /// 缺席原因。仅当 <see cref="Produced"/> 为 false 时有意义；
    /// 产出态恒为 <see cref="SurfaceCaptureAbsence.NotAttempted"/>（不由缺席字段表达「有输入」）。
    /// </summary>
    public SurfaceCaptureAbsence Absence => _absence;

    /// <summary>产出输入（本拍真的执行了采集）。</summary>
    public static SurfaceCaptureAttempt Of(SurfaceFrameInput input) => new(input, SurfaceCaptureAbsence.NotAttempted, false);

    /// <summary>沿用上一拍可用输入（本拍**没有**发起采集；不是缺席）。</summary>
    public static SurfaceCaptureAttempt Reused(SurfaceFrameInput input) => new(input, SurfaceCaptureAbsence.NotAttempted, true);

    /// <summary>显式缺席。</summary>
    public static SurfaceCaptureAttempt Missing(SurfaceCaptureAbsence absence) => new(null, absence, false);

    /// <summary>本拍未发起采集（默认值）。</summary>
    public static readonly SurfaceCaptureAttempt None = new(null, SurfaceCaptureAbsence.NotAttempted, false);
}
