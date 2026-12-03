#nullable enable

namespace Strategy.SurfaceHosting.Present;

/// <summary>
/// 本窗口呈现账的**唯一账本**：一次上屏尝试恰记一笔，把「申请 → 合成 → 交付」记成同一笔账的三个视图。
/// <para>唯一写者 = 载体 UI 线程的上屏段；形态不可变，写入即整本替换，
/// 因此读方永远拿到**同一时点**的整本账，不会读到「申请已加、结论未加」的半拍。</para>
/// <para>恒等式（由本类型构造，读方不做对账、不做缺省回填）：
/// ① 申请 = 合成 + 未合成（未合成 = 复用 + 空交付）；
/// ② 交付 = 成功 + 空交付（成功 = 合成 + 复用）。「交付」与「申请」是同一笔结算的两种切分，
/// 不另设第二个交付计数器——那正是同一事实的第二本账（审计 D2/R8）。</para>
/// </summary>
public sealed record PresentLedger(
    long Composed,
    long Reused,
    long EmptyNoHost,
    long EmptyNoSnapshot,
    long EmptyNoContent,
    long EmptyGeometryMismatch,
    long EmptyNoClient,
    long FirstComposeMs)
{
    /// <summary>零账本（唯一初值；挂载后第一次尝试即整本替换，不再回到此值）。</summary>
    public static readonly PresentLedger Zero = new(0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>申请：每一次上屏尝试恰 +1（只由 <see cref="Record"/> 推进）。</summary>
    public long Requests => Composed + Reused + EmptyNoHost + EmptyNoSnapshot + EmptyNoContent
                            + EmptyGeometryMismatch + EmptyNoClient;

    /// <summary>空交付：本拍没有合成图上屏（五条显式出口，互斥穷尽）。</summary>
    public long Empty => EmptyNoHost + EmptyNoSnapshot + EmptyNoContent + EmptyGeometryMismatch + EmptyNoClient;

    /// <summary>
    /// 「进了合成段却一帧都没成」的时长（毫秒）：0 = 判据不成立（从未进过合成段，或已有成功）。
    /// <para>申请未兑现的判据只读本字段 ⇒ 账存在但零申请时**结构上不可能**触发（不再靠调用点自觉）。</para>
    /// </summary>
    public long OutstandingComposeMs(long now)
    {
        if (Composed > 0 || FirstComposeMs == 0) return 0;
        var elapsed = now - FirstComposeMs;
        return elapsed > 0 ? elapsed : 0;
    }

    /// <summary>
    /// 结账（**唯一写点**）：一次尝试恰选一个终态，申请/合成/交付三个视图同时推进。
    /// <para><see cref="FirstComposeMs"/> 只由**进入合成段**的尝试赋值：零客户区在合成段之前就被拒，
    /// 不能当作「申请未兑现」的起点。</para>
    /// </summary>
    /// <param name="outcome">本拍终态（互斥穷尽）。</param>
    /// <param name="now">当前 <c>TickCount64</c>（只用于首次合成段尝试的时间戳）。</param>
    public PresentLedger Record(PresentOutcome outcome, long now)
    {
        var first = FirstComposeMs != 0 || outcome == PresentOutcome.EmptyNoClient ? FirstComposeMs : now;
        return outcome switch
        {
            PresentOutcome.Composed => this with { Composed = Composed + 1, FirstComposeMs = first },
            PresentOutcome.Reused => this with { Reused = Reused + 1, FirstComposeMs = first },
            PresentOutcome.EmptyNoHost => this with { EmptyNoHost = EmptyNoHost + 1, FirstComposeMs = first },
            PresentOutcome.EmptyNoSnapshot => this with { EmptyNoSnapshot = EmptyNoSnapshot + 1, FirstComposeMs = first },
            PresentOutcome.EmptyNoContent => this with { EmptyNoContent = EmptyNoContent + 1, FirstComposeMs = first },
            PresentOutcome.EmptyGeometryMismatch => this with
            {
                EmptyGeometryMismatch = EmptyGeometryMismatch + 1,
                FirstComposeMs = first,
            },
            PresentOutcome.EmptyNoClient => this with { EmptyNoClient = EmptyNoClient + 1 },
            _ => throw new System.ArgumentOutOfRangeException(nameof(outcome), outcome, "上屏终态必须显式归账"),
        };
    }
}

/// <summary>一次上屏尝试的终态（互斥穷尽；上屏段每条出口恰对应一个取值）。</summary>
public enum PresentOutcome
{
    /// <summary>本拍新合成并上屏。</summary>
    Composed,

    /// <summary>同代同尺寸复用（有图上屏，本拍无新像素）。</summary>
    Reused,

    /// <summary>已挂载但该窗口没有宿主：不会产出任何帧。</summary>
    EmptyNoHost,

    /// <summary>宿主存在但尚无快照。</summary>
    EmptyNoSnapshot,

    /// <summary>快照存在但没有内容。</summary>
    EmptyNoContent,

    /// <summary>快照有内容，但采集几何与控件当前几何不一致：本拍不合成、不发布。</summary>
    EmptyGeometryMismatch,

    /// <summary>客户区为 0：交付已申请，但没有可落笔的像素。</summary>
    EmptyNoClient,
}

/// <summary>
/// 「交付」的唯一语义裁决（全仓库只此一处定义）。
/// <para>口径：**present 段产出了一张可上屏的合成图**（本拍新合成 + 同代复用）。
/// 它回答「有没有图可贴」，**不回答**「是否已经贴到屏幕」——后者只由
/// <c>SurfaceFrameHealth.PaintedBlits</c>（blit 成功出口）计数。</para>
/// <para>窗口账（<see cref="PresentLedger"/>）、窗口派生值（<c>PresentFacts.Delivered</c>）、
/// 进程账（<c>SurfaceFrameHealth.DeliveredFrames</c>）都必须经由本类判定，禁止各自解释枚举。</para>
/// </summary>
public static class PresentOutcomeSemantics
{
    /// <summary>唯一措辞：所有文档、注释、健康面字段说明一律引用本常量，禁另写同义句。</summary>
    public const string DeliveredDefinition = "present 段产出可上屏合成图（新合成 + 同代复用）";

    /// <summary>本终态是否计入交付（有图可上屏）。</summary>
    public static bool IsDelivered(PresentOutcome outcome)
        => outcome is PresentOutcome.Composed or PresentOutcome.Reused;

    /// <summary>本终态是否属于「本拍新合成」（交付中的新像素部分）。</summary>
    public static bool IsFresh(PresentOutcome outcome) => outcome == PresentOutcome.Composed;
}

/// <summary>
/// 一个窗口的呈现账快照（唯一账本 = <see cref="PresentLedger"/>；其余字段是各出口自己的计数）。
/// <para><see cref="PresentRequests"/>/<see cref="ComposedPresents"/>/<see cref="EmptyPresents"/> 是
/// <see cref="Ledger"/> 的**转发视图**（不是第二本账）：申请 = 合成 + 复用 + 空交付 由账本构造保证。
/// 累计量回答「曾经有没有成功过」；「本拍走到了哪一段」由 <c>chain</c> 按本拍位移回答，两者不共名。</para>
/// </summary>
public readonly record struct PresentFacts(
    PresentLedger Ledger,
    long CaptureSkips,
    long OrderedDraws,
    long UnorderedDraws,
    long CardBlits,
    long EvalRuns,
    long EvalTiles,
    long EvalFailures,
    long ComposeSuppressedRetries)
{
    /// <summary>申请：本窗口上屏段的每一次尝试（三驱动同口径，含入口即退）。</summary>
    public long PresentRequests => Ledger.Requests;

    /// <summary>合成：本窗口**新**产出像素的次数（累计；与「本拍是否新合成」不是同一问题）。</summary>
    public long ComposedPresents => Ledger.Composed;

    /// <summary>
    /// 交付：本窗口「有合成图可上屏」的次数（新合成 + 同代复用）。
    /// <para>语义唯一裁决 = <see cref="PresentOutcomeSemantics"/>；进程级 <c>SurfaceFrameHealth.DeliveredFrames</c>
    /// 是同一语义的进程累计，**不是**「已贴屏」——贴屏只读 <c>PaintedBlits</c>。</para>
    /// </summary>
    public long Delivered => Ledger.Composed + Ledger.Reused;

    /// <summary>空交付：本窗口没有合成图上屏的次数（累计；四条显式出口之和）。</summary>
    public long EmptyPresents => Ledger.Empty;
}
