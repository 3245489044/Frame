#nullable enable

using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 背板**需求**轴（合成侧概念，Plate 不需要知道）：本帧的画法是否依赖背板像素。
/// <para>它自持一个枚举，是因为「需不需要」只由本侧的分层/载体/档位决定；而「供给是什么状态」的定义点
/// 在 Plate.Surface（<see cref="SurfaceSourceState"/> 与 <see cref="SurfaceSourceStateRules"/>），
/// 本侧**只读不立**，不另立第二套状态枚举。</para>
/// </summary>
public enum SurfaceBackdropDemand
{
    /// <summary>本帧不依赖背板（档位未放行 / 分层未启用 / CPU 载体）。</summary>
    NotRequired = 0,

    /// <summary>本帧依赖背板像素（玻璃/分层要落笔）。</summary>
    Required = 1,
}

/// <summary>
/// 背板裁决值（**需求 ∧ 供给**两轴合一）：<see cref="Evaluate"/> 无条件先读供给、再携带需求，
/// 所以「因为不发射背板所以不检查背板」在结构上不可表达 —— 调用方拿到的永远是一个已判定供给的值。
/// <para>供给状态直接取 <see cref="SurfaceTextureFrame.State"/>（唯一推导点 = <see cref="SurfaceSourceStateRules.Of"/>），
/// 本类型只做投影，不定义状态。四态全部保留：可用 / 进行中 / 未请求 / 不可用，
/// 后三者**互不合并**（把「还没采到」「没人要」「没有来源」压成一个「无背板」正是这批审计的根因）。</para>
/// </summary>
/// <param name="Demand">本帧是否依赖背板。</param>
/// <param name="Frame">供给载体（Plate 声明层类型本身；<c>null</c> = 本拍没有背板输入）。</param>
/// <param name="State">供给状态（取声明层推导；无输入时按「未请求」记，原因见 <see cref="Evaluate"/>）。</param>
/// <param name="Reason">供给未可用的受控原因码（可用时为空）。</param>
/// <param name="Detail">供给侧结构事实（原样透传，诊断用）。</param>
public readonly record struct SurfaceBackdropProvision(
    SurfaceBackdropDemand Demand,
    SurfaceTextureFrame? Frame,
    SurfaceSourceState State,
    string Reason,
    string Detail)
{
    /// <summary>无帧可读时填入 <see cref="Reason"/> 的占位文本（不是受控词表成员，只表示「本拍没有输入」）。</summary>
    public const string NoInputCode = "backdrop-no-input";

    /// <summary>本帧是否依赖背板。</summary>
    public bool Needed => Demand == SurfaceBackdropDemand.Required;

    /// <summary>供给 = 可用。</summary>
    public bool Available => State == SurfaceSourceState.Available;

    /// <summary>供给 = 等待态（未请求 / 进行中）：不得据此扣档，也不得据此产出背板像素。</summary>
    public bool Awaiting => State.IsWaitable();

    /// <summary>是否可以产出背板像素（= 需要 ∧ 可用）。**唯一**可用于「是否生成基底项 / 建分层场」的判据。</summary>
    public bool Admits => Needed && Available;

    /// <summary>供给未成立（等待态或不可用）。</summary>
    public bool Withheld => !Available;

    /// <summary>
    /// 一律先判定供给、再携带需求：调用方**无法**在不知道供给状态的情况下拿到「不需要」。
    /// <para><c>null</c> 帧按 <see cref="SurfaceSourceState.NotRequested"/> 记：本拍根本没有背板输入，
    /// 既不能冒充可用，也不能冒充「来源不可用」（那会把「没人要/还没给」错记成「没有能力」）；
    /// 真实区别保留在 <see cref="Reason"/>（<see cref="NoInputCode"/>）。</para>
    /// </summary>
    /// <param name="frame">输入帧（可为 <c>null</c> = 本拍没有背板输入）。</param>
    /// <param name="demand">本帧是否需要背板。</param>
    public static SurfaceBackdropProvision Evaluate(SurfaceTextureFrame? frame, SurfaceBackdropDemand demand)
    {
        if (frame is null)
        {
            return new SurfaceBackdropProvision(demand, null, SurfaceSourceState.NotRequested, NoInputCode, string.Empty);
        }

        var reason = string.IsNullOrEmpty(frame.Reason) ? NoInputCode : frame.Reason;
        return new SurfaceBackdropProvision(demand, frame, frame.State, reason, frame.Detail);
    }

    /// <summary>
    /// 两轴可对账的稳定文本（降级 Detail / 日志共用）：
    /// <c>demand=required|not-required;state=available|in-progress|not-requested|unavailable;reason=…</c>。
    /// </summary>
    public string Describe()
        => "demand=" + (Needed ? "required" : "not-required")
           + ";state=" + StateToken(State)
           + ";reason=" + (string.IsNullOrEmpty(Reason) ? "-" : Reason);

    private static string StateToken(SurfaceSourceState state) => state switch
    {
        SurfaceSourceState.Available => "available",
        SurfaceSourceState.InProgress => "in-progress",
        SurfaceSourceState.NotRequested => "not-requested",
        _ => "unavailable",
    };
}
