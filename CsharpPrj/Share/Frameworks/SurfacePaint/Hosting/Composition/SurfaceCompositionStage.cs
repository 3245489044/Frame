#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Share.SurfacePaint.Geometry;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Assembly;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 窗口级合成阶段（显式顺序，载体无关）。
/// <para>与面内 5 相位正交：本枚举只描述「整窗如何成一张图、如何上屏」，
/// 不重复面内相位（Underlay/Fill/Edge/Overlay/Sheen）的语义。</para>
/// </summary>
public enum SurfaceCompositionStage
{
    /// <summary>几何/材质/深度/光 → 提交记录（UI 线程只交事实，不画像素）。</summary>
    Collect,

    /// <summary>逐卡产面（静态基面 / 动态叠加；由 Composer 在后台线程完成）。</summary>
    Faces,

    /// <summary>页场 + 各卡面 + 外阴影带 → 一张整窗位图（深度序单点）。</summary>
    Window,

    /// <summary>整窗一次上屏（每窗口每帧一次）。</summary>
    Present,
}

/// <summary>
/// 窗口像素所有权：整窗合成与逐控件自绘是**两个可迁移的模型**，不是一次性开关。
/// <para>取值域只有两个：<see cref="Composed"/> = 像素由窗体一次贴图产出；<see cref="Legacy"/> = 像素由各控件
/// 自己的绘制回调产出。任何时刻必须恰有一个所有者——「谁都不画」在结构上不允许出现（那正是纯黑）。</para>
/// </summary>
public enum SurfacePresentModel
{
    /// <summary>逐控件自绘（默认；控件绘制回调写像素）。</summary>
    Legacy = 0,

    /// <summary>整窗合成（窗体一次贴图写像素，控件退化为命中区）。</summary>
    Composed = 1,
}

/// <summary>驱动呈现模型迁移的**唯一事件集**（全部由呈现段实拍产出，不由配置推导）。</summary>
public enum SurfacePresentModelEvent
{
    /// <summary>本拍整窗合成已落笔并上屏（进入 composed 的唯一证据）。</summary>
    ComposeSucceeded = 0,

    /// <summary>本拍没有合成产出（无快照/无内容），像素由页底色承接。</summary>
    ComposeMissing = 1,

    /// <summary>自**首次合成尝试**起超过就绪时限，期间一次成功合成都没有（未产出 ⇒ 不得接管自绘）。</summary>
    ReadyExpired = 2,

    /// <summary>已进入 composed 后，距上次成功交付超过停滞时限（**时间轴**；已接管却无产出 ⇒ 必须退回）。</summary>
    Stalled = 3,

    /// <summary>
    /// 回退后的重入迟滞：合成已恢复，但连续成功帧数未达 <see cref="SurfacePresentModelMachine.ReentrySuccessStreak"/>。
    /// <para>单帧成功不足以重新接管 —— 否则一次 UI 卡顿就会把画面推进「玻璃 → 无玻璃 → 玻璃」的可见抖动。</para>
    /// </summary>
    ComposeSucceededPendingReentry = 4,

    /// <summary>
    /// 已接管后连续多帧「交付缺失」（**计数轴**；计量单位 = 帧，一帧无论多少控件失败只 +1）。
    /// <para>与 <see cref="Stalled"/> 分开：<see cref="Stalled"/> 只回答时间轴（多久没成功），
    /// 本事件只回答计数轴（连续几帧没交付）。两者原因码不同，不得互相借用。</para>
    /// </summary>
    DeliveryMissed = 5,

    /// <summary>
    /// 本拍贴的是落后代快照（<see cref="SurfaceFrameCurrency.Aged"/>）：**保持当前态、不复位模型、不计缺失**。
    /// <para>与 <see cref="ComposeMissing"/> 分开：前者「有图但落后」，后者「没有产出」；
    /// 把 stale 当成 missing 正是 07 F3 的原始缺陷。</para>
    /// </summary>
    AgedReused = 6,
}

/// <summary>迁移动作（<see cref="None"/> = 状态不变，只带原因码）。</summary>
public enum SurfacePresentModelTransition
{
    /// <summary>不迁移。</summary>
    None = 0,

    /// <summary>legacy → composed：控件退化为命中区。</summary>
    EnterComposed = 1,

    /// <summary>composed → legacy：控件归还自绘。</summary>
    FallBackLegacy = 2,
}

/// <summary>一次裁决结果（目的态 + 动作 + 原因码；原因码是证据面，不得为空）。</summary>
/// <param name="Model">裁决后的模型。</param>
/// <param name="Transition">需要执行的迁移动作。</param>
/// <param name="Code">原因码（稳态也给出，供「为什么停在这里」复算）。</param>
public readonly record struct SurfacePresentModelDecision(
    SurfacePresentModel Model,
    SurfacePresentModelTransition Transition,
    string Code);

/// <summary>
/// 呈现模型状态机（**纯函数**：无时钟、无 UI、无副作用）。
/// <para>dim: D2 —— 把「谁写像素」收敛为 (当前态, 事件) → (目的态, 动作) 的单一表，禁止在 Paint 里写 if。</para>
/// <para>crit: 每条迁移都以呈现段实拍事件为输入；入 composed 需「成功合成过一帧」，退出分两条轴——
/// <see cref="SurfacePresentModelEvent.Stalled"/> 回答时间（多久没成功）、
/// <see cref="SurfacePresentModelEvent.DeliveryMissed"/> 回答计数（连续多少帧没交付），两轴原因码不同。</para>
/// <para>default: 未列事件 ⇒ 保持当前态 + <see cref="SurfacePresentModelTransition.None"/>（不猜、不静默改道）。</para>
/// <para>为什么退出条件不是「缺一帧」：缺一帧只说明本拍没产出（页底承接即可），持续无产出才说明
/// composed 已不可能兑现像素，此时必须把自绘还给控件，否则控件处于「不擦底 + 不自绘 + 无人贴图」的三重真空。</para>
/// </summary>
public static class SurfacePresentModelMachine
{
    /// <summary>就绪时限（毫秒）：**首次合成尝试**后这么久仍无一次成功合成 ⇒ 判定 composed 不可兑现。
    /// <para>起点不是挂载：挂载后 UI 可能被长任务占住，管线没有任何尝试机会；「没机会」由宿主侧的
    /// <c>surface-present-never-attempted</c> 独立判据回答，本时限只回答「给了机会仍产不出」。</para>
    /// </summary>
    public const long ReadyTimeoutMs = 4000;

    /// <summary>
    /// 停滞时限（毫秒）：已进入 composed 后连续这么久无成功交付 ⇒ 退回 legacy（**时间轴**）。
    /// <para>与 <see cref="DeliveryMissStreakLimit"/> 分轴：本值回答「多久没成功」，后者回答「连续多少帧没交付」；
    /// 前者防「合法 UI 阻塞误退」，后者防「每拍都失败却因时间被刷新而永不退」。</para>
    /// <para><b>取值约束</b>：必须大于「一次合法 UI 阻塞」的时长，否则每次正常卡顿都会被判成「合成兑现不了」
    /// ⇒ 画面在玻璃/无玻璃之间反复跳。合法阻塞上界 = <c>2 × MaxLegitUiStallMs(8340) = 16680</c>
    /// （与 <c>SurfaceRefreshHost.NeverAttemptedTimeoutMs</c> 同一推导：到达时可能有一段最大阻塞在跑，
    /// 队首还可能再排一段）。原值 4000 小于单段合法阻塞，属**必然误退**。</para>
    /// </summary>
    public const long StallTimeoutMs = 16680;

    /// <summary>
    /// 回退后重新接管所需的最小连续成功帧数（重入迟滞）。
    /// <para>为什么需要：<see cref="StallTimeoutMs"/> 只能削掉「频繁误退」，但一次真实卡顿后，
    /// 下一帧成功就让控件重新交出绘制权（玻璃回来）、再卡一次又退回 —— 仍是可见抖动。
    /// 要求连续两帧成功才重新接管，把「偶发成功」与「稳定恢复」分开。</para>
    /// </summary>
    public const int ReentrySuccessStreak = 2;

    /// <summary>
    /// 计数轴的交付缺失上限（连续多少**帧**无交付才回退）。
    /// <para>取值的计量单位是帧，不是控件落笔次数：一帧内 20 个控件各失败一次仍只算 1 帧缺失，
    /// 因而本阈值不会因「换肤/接管把 N 个控件各重绘一次」而提前满足。</para>
    /// </summary>
    public const int DeliveryMissStreakLimit = 3;

    /// <summary>已成功合成过一帧（进入 composed 的唯一证据码）。</summary>
    public const string CodeComposedEvidence = "compose-succeeded";

    /// <summary>本拍无合成产出（仍由页底色承接）。</summary>
    public const string CodeComposeMissing = "compose-missing";

    /// <summary>就绪期超时（从未产出过）。</summary>
    public const string CodeReadyTimeout = "ready-timeout";

    /// <summary>时间轴停滞超时（已接管却长时间无成功交付）。</summary>
    public const string CodeTimeStall = "time-stall";

    /// <summary>计数轴交付缺失超限（连续多帧无交付；与 <see cref="CodeTimeStall"/> 不得互借）。</summary>
    public const string CodeDeliveryMiss = "delivery-miss";

    /// <summary>贴落后代快照（有图但落后；保持模型，不计缺失）。</summary>
    public const string CodeAgedReused = "aged-generation";

    /// <summary>已 composed 后收到「就绪超时」：该事件在已接管态没有语义（就绪早在进入时已通过）。</summary>
    public const string CodeReadyExpiredWhileComposed = "ready-expired-while-composed";

    /// <summary>legacy 态收到「停滞」：尚未接管，不存在「停滞」这件事（不是未知事件，是事件在此态不适用）。</summary>
    public const string CodeStalledWhileLegacy = "stalled-while-legacy";

    /// <summary>legacy 态收到「交付缺失」：尚未接管，缺失无法归到已拥有的像素所有权上。</summary>
    public const string CodeDeliveryMissWhileLegacy = "delivery-miss-while-legacy";

    /// <summary>回退后合成已恢复，但连续成功帧数未达重入迟滞阈值（保持 legacy，不算「本拍缺产出」）。</summary>
    public const string CodeReentryHysteresis = "reentry-hysteresis";

    private const string CodeUnknownEvent = "unknown-event";

    /// <summary>
    /// 裁决下一次迁移（纯函数）。
    /// </summary>
    /// <param name="current">当前模型。</param>
    /// <param name="evt">本拍实拍事件。</param>
    /// <returns>目的态 + 动作 + 原因码。</returns>
    public static SurfacePresentModelDecision Decide(
        SurfacePresentModel current, SurfacePresentModelEvent evt)
        => (current, evt) switch
        {
            // 证据到齐：无论当前在 legacy 还是已 composed，目的态都是 composed（重入同态即为 None）。
            (_, SurfacePresentModelEvent.ComposeSucceeded) => current == SurfacePresentModel.Composed
                ? new SurfacePresentModelDecision(SurfacePresentModel.Composed, SurfacePresentModelTransition.None, CodeComposedEvidence)
                : new SurfacePresentModelDecision(SurfacePresentModel.Composed, SurfacePresentModelTransition.EnterComposed, CodeComposedEvidence),

            // 回退后合成已恢复，但未达重入迟滞：保持 legacy（控件继续自绘，像素完整），原因码独立。
            (SurfacePresentModel.Legacy, SurfacePresentModelEvent.ComposeSucceededPendingReentry) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.None, CodeReentryHysteresis),

            // 已接管却持续无产出（**时间轴**）：必须退回，控件恢复自绘。
            (SurfacePresentModel.Composed, SurfacePresentModelEvent.Stalled) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.FallBackLegacy, CodeTimeStall),

            // 已接管却连续多帧无交付（**计数轴**）：与时间轴同一目的态，但原因码独立，便于区分
            // 「被合法长阻塞拖过时限」与「每帧都有机会却每帧都交付不出」。
            (SurfacePresentModel.Composed, SurfacePresentModelEvent.DeliveryMissed) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.FallBackLegacy, CodeDeliveryMiss),

            // 未接管时的交付缺失没有可归还的所有权（控件本来就在自绘）。
            (SurfacePresentModel.Legacy, SurfacePresentModelEvent.DeliveryMissed) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.None, CodeDeliveryMissWhileLegacy),

            // 就绪超时：composed 从未兑现过，保持 legacy（动作是「不再尝试接管」而不是迁移）。
            (SurfacePresentModel.Legacy, SurfacePresentModelEvent.ReadyExpired) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.None, CodeReadyTimeout),

            // 已 composed 时的就绪超时没有语义（就绪早已通过）；原因码必须说这件事，
            // 不得借用 compose-missing（那是「本拍没有合成产出」，与就绪时限无关）。
            (SurfacePresentModel.Composed, SurfacePresentModelEvent.ReadyExpired) => new SurfacePresentModelDecision(
                SurfacePresentModel.Composed, SurfacePresentModelTransition.None, CodeReadyExpiredWhileComposed),

            // legacy 态收到停滞：尚未接管，没有可退出的 composed 态；事件本身是已知的，
            // 不能落进 unknown-event（那会让一个已知事件看起来像协议错）。
            (SurfacePresentModel.Legacy, SurfacePresentModelEvent.Stalled) => new SurfacePresentModelDecision(
                SurfacePresentModel.Legacy, SurfacePresentModelTransition.None, CodeStalledWhileLegacy),

            // 贴落后代快照：两条轴都不动 —— 不是新成功，也不是缺失，更没有迁移。
            (_, SurfacePresentModelEvent.AgedReused) => new SurfacePresentModelDecision(
                current, SurfacePresentModelTransition.None, CodeAgedReused),

            // 缺一帧：保持当前态；legacy 下由页底色承接，composed 下同样由页底色承接（不是黑）。
            (_, SurfacePresentModelEvent.ComposeMissing) => new SurfacePresentModelDecision(
                current, SurfacePresentModelTransition.None, CodeComposeMissing),

            _ => new SurfacePresentModelDecision(current, SurfacePresentModelTransition.None, CodeUnknownEvent),
        };
}

/// <summary>
/// 合成期构造参数（**只是 <see cref="UiRenderPlan"/> 的只读投影，不是开关**）。
/// <para><see cref="ComposedPresent"/> = true 表示该窗口**申请**走整窗合成；实际模型由
/// <see cref="SurfacePresentModelMachine"/> 依实拍证据迁移（申请 ≠ 接管）。</para>
/// <para>唯一决策源 = <see cref="UiRenderPlanRuntime.Current"/>（声明 × 宿主事实裁决，写入点唯一）；
/// 本类型不读环境变量，也不得被别的线当作第二处开关。</para>
/// </summary>
public sealed record SurfaceCompositionOptions(bool ComposedPresent)
{
    /// <summary>默认（逐控件自绘；02/03 状态线未接通前不得翻转）。</summary>
    public static readonly SurfaceCompositionOptions Legacy = new(false);

    /// <summary>
    /// 当前计划派生值（每次读取都看 <see cref="UiRenderPlanRuntime.Current"/>，不做进程级缓存）。
    /// </summary>
    public static SurfaceCompositionOptions Default => new(UiRenderPlanRuntime.Current.IsComposed);
}

/// <summary>
/// 一张卡在**窗体客户区像素空间**里的合成输入（载体侧采集，合成器只读）。
/// </summary>
/// <param name="Key">卡片键（与 <see cref="SurfaceCardFace.Key"/> 同源）。</param>
/// <param name="CardPx">卡矩形（窗体客户区像素）。</param>
/// <param name="ClipPx">祖先裁剪矩形（窗体客户区像素；null ⇒ 只受窗体客户区约束）。</param>
/// <param name="ClientSize">控件客户区尺寸（像素；期望面尺寸的输入）。</param>
/// <param name="Scale">像素 / DIP（与载体视口 Scale 同值）。</param>
public readonly record struct SurfaceComposedCard(
    string Key,
    Rectangle CardPx,
    Rectangle? ClipPx,
    Size ClientSize,
    float Scale);

/// <summary>
/// 交互相位的**状态墨**（hover / press）：由调用方按命中相位给出，合成器只负责按卡面 alpha 叠加。
/// <para>为什么由调用方给色：色值属于主题/词表（载体侧），合成器不得自建一套语义色；
/// 这里只承诺"叠在卡面内部、不越出圆角/阴影"。</para>
/// </summary>
/// <param name="HoverKey">悬停卡键（null ⇒ 无悬停）。</param>
/// <param name="PressKey">按下卡键（null ⇒ 无按下；优先级高于悬停）。</param>
/// <param name="HoverTint">悬停墨色（A=0 ⇒ 不绘制）。</param>
/// <param name="PressTint">按下墨色（A=0 ⇒ 不绘制）。</param>
public readonly record struct SurfaceStateInk(string? HoverKey, string? PressKey, Color HoverTint, Color PressTint)
{
    /// <summary>无状态（不绘制任何墨）。</summary>
    public static readonly SurfaceStateInk None = new(null, null, Color.Empty, Color.Empty);

    /// <summary>是否有任何相位需要落墨。</summary>
    public bool Any => (HoverKey is not null && HoverTint.A > 0) || (PressKey is not null && PressTint.A > 0);
}

/// <summary>
/// 整窗合成器（**窗口像素唯一生产点**）：页场一次、每卡面一次、外阴影带一次，按深度序落一张位图。
/// <para>顺序真源 = <see cref="SurfaceFrameSnapshot.OrderedKeys"/>（由 Composer 输出），
/// 本类不自算排序、不读载体 z-order。</para>
/// <para><b>渲染目标归属</b>：目标位图归**窗口**（由调用方的窗口账本持有），本类不持有任何进程级缓冲、
/// 不按尺寸分桶、不做跨窗口复用。判据：同一尺寸的两个窗口各调一次 <see cref="Rent"/> 必得两个不同实例——
/// 因为这里只做「新建」，没有任何能被两个窗口同时取到的存储。</para>
/// </summary>
public static class SurfaceWindowComposition
{
    private static long _facesDrawn;
    private static long _cardsSkipped;
    private static long _poolMisses;

    /// <summary>
    /// 整窗合成次数（**投影**，不是第二本账）：唯一写者是 <see cref="SurfaceFrameComposer.ComposeCalls"/>
    /// （进程级「完整合成发起次数」，等价跳过不计）。
    /// <para>投影前本处自增一次（第 4 本「本次是否新合成」账），与健康快照的 <c>composeCalls</c> 差在 skip 拍数；
    /// 同作用域（两侧都是 <c>static</c> 进程级计数）才能投影，per-window 的呈现计数仍归窗口账本。</para>
    /// </summary>
    public static long ComposeCount => SurfaceFrameComposer.ComposeCalls;

    /// <summary>累计落笔的卡面数（判据：不随控件重绘次数增长）。</summary>
    public static long FacesDrawn => System.Threading.Interlocked.Read(ref _facesDrawn);

    /// <summary>因面缺失/尺寸不匹配跳过的卡数（不伪造像素）。</summary>
    public static long CardsSkipped => System.Threading.Interlocked.Read(ref _cardsSkipped);

    /// <summary>目标位图分配次数（每次 <see cref="Rent"/> 恰 +1；不再有「池未命中」这一层语义）。</summary>
    public static long PoolMisses => System.Threading.Interlocked.Read(ref _poolMisses);

    /// <summary>
    /// 把一帧合成到整窗目标（目标由调用方持有）：页底 → 页场 → 深度序卡面，各落一次。
    /// </summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">载体侧合成输入（键与快照一致；可缺 = 该卡跳过）。</param>
    /// <param name="target">整窗目标（由 <see cref="Rent"/> 取得、归该窗口持有，释放走 <see cref="Return"/>）。</param>
    /// <param name="pageBase">页面底色（载体解析的不透明值，与 legacy 窗体底色同源）。
    /// 页场是**叠加层**（后端以透明初值开始画）；未覆盖处必须由底色承接，否则透明像素经
    /// <c>DrawImage</c> 上屏时 alpha 被丢弃、RGB=0 呈现为纯黑。</param>
    /// <param name="pageFieldOverride">
    /// 调用方在 UI 线程持有的页场私有副本；跨线程合成必须传它，禁止在合成车道读取
    /// <see cref="SurfaceFrameSnapshot.PageField"/>（同一 GDI+ 位图被 UI 线程采集读取会抛
    /// <c>Object is currently in use elsewhere</c>）。
    /// </param>
    /// <returns>实际落笔的卡数。</returns>
    public static int Compose(
        SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards, Bitmap target,
        Color pageBase, SurfaceStateInk ink = default, Rectangle? dirtyPx = null,
        Bitmap? pageFieldOverride = null)
    {
        if (!SurfaceFrameStageAccount.Enabled)
            return ComposeCore(snapshot, cards, target, pageBase, ink, dirtyPx, pageFieldOverride);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return ComposeCore(snapshot, cards, target, pageBase, ink, dirtyPx, pageFieldOverride);
        }
        finally
        {
            var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                            / System.Diagnostics.Stopwatch.Frequency;
            SurfaceFrameStageAccount.RecordComposeWindow(
                snapshot.WindowId, elapsedMs,
                EstimateComposeCopyBytes(snapshot, cards, target, pageFieldOverride));
        }
    }

    /// <summary>合成阶段的整窗拷贝字节估算：页底 + 页场 + 各卡面（只读，不改落笔）。</summary>
    private static long EstimateComposeCopyBytes(
        SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards, Bitmap target,
        Bitmap? pageFieldOverride)
    {
        if (snapshot is null || cards is null || target is null) return 0;
        long bytes = 4L * target.Width * target.Height;
        if ((pageFieldOverride ?? snapshot.PageField) is { } pageField)
            bytes += 4L * pageField.Width * pageField.Height;
        foreach (var card in cards)
        {
            if (!snapshot.Cards.TryGetValue(card.Key, out var face) || face.Inherited) continue;
            if (face.Face is { } bitmap) bytes += 4L * bitmap.Width * bitmap.Height;
        }

        return bytes;
    }

    private static int ComposeCore(
        SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards, Bitmap target,
        Color pageBase, SurfaceStateInk ink, Rectangle? dirtyPx, Bitmap? pageFieldOverride)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(target);

        // 验收落盘：只对整窗重绘帧取材（脏区合成只重画局部，不能当整图 ground truth）。
        var dump = dirtyPx is null ? SurfaceAcceptanceDump.TryBegin() : null;
        Bitmap? dumpT0 = null;

        using var graphics = Graphics.FromImage(target);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.CompositingMode = CompositingMode.SourceOver;

        // 脏区合成：目标沿用上一帧（同尺寸复用）时只重画脏矩形；空脏区 = 本拍无像素变化，直接保留。
        var savedScope = graphics.Save();
        if (dirtyPx is { } requested)
        {
            var clip = Rectangle.Intersect(requested, new Rectangle(Point.Empty, target.Size));
            if (clip.Width <= 0 || clip.Height <= 0) return 0;
            graphics.SetClip(clip, CombineMode.Intersect);
        }

        // 底色是不透明事实：页场缺失/透明时露出的就是它（legacy 由窗体 BackColor 承接同一层）。
        PaintPageBase(graphics, target.Size, pageBase);

        // 页场整窗一次（不再按控件数切片重贴）。跨线程时只读调用方私有副本，不触碰快照位图。
        var pageField = pageFieldOverride ?? snapshot.PageField;
        if (pageField is { Width: > 0, Height: > 0 })
        {
            graphics.DrawImageUnscaled(pageField, 0, 0);
        }

        var drawn = 0;
        foreach (var card in cards)
        {
            if (!snapshot.Cards.TryGetValue(card.Key, out var face) || face.Inherited) continue;
            if (face.Face is not { } bitmap || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                System.Threading.Interlocked.Increment(ref _cardsSkipped);
                continue;
            }

            var expectedFace = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                face.FaceBoundsDip, face.Bounds, card.ClientSize, card.Scale);
            var fit = SurfaceFaceGeometry.FitOfFace(card.CardPx, bitmap.Size, expectedFace);
            if (!fit.Matches)
            {
                // 与贴图门同一判据：面与当前几何不匹配 ⇒ 不落笔（宁露底色不错位）。
                System.Threading.Interlocked.Increment(ref _cardsSkipped);
                continue;
            }

            // 脏区合成：与脏矩形不相交的卡不落笔（其余区域保留上一帧像素）。
            if (dirtyPx is { } dirtyRect && !fit.OuterPx.IntersectsWith(dirtyRect)) continue;

            // 验收取材点：页场与下层内容已落笔、第一张玻璃卡面尚未叠加 ⇒ t0 = 玻璃下方真实背景。
            if (dump is not null && dumpT0 is null && face.Glass) dumpT0 = CloneFully(target);

            var saved = graphics.Save();
            try
            {
                Rectangle? clip = card.ClipPx;
                // 框架层内容裁剪：父卡边界必须存活（不依赖载体控件树）。DIP → 像素按卡比例换算。
                if (snapshot.ClipBounds.TryGetValue(card.Key, out var clipDip))
                {
                    var scale = card.Scale > 0f ? card.Scale : 1f;
                    var clipPx = new Rectangle(
                        (int)Math.Round(clipDip.X * scale),
                        (int)Math.Round(clipDip.Y * scale),
                        (int)Math.Round(clipDip.Width * scale),
                        (int)Math.Round(clipDip.Height * scale));
                    clip = clip is { } carrier ? Rectangle.Intersect(carrier, clipPx) : clipPx;
                }

                if (clip is { } effective)
                {
                    if (effective.Width <= 0 || effective.Height <= 0) continue;
                    graphics.SetClip(effective, CombineMode.Intersect);
                }

                // 面位图本身已含 pad 外圈阴影（02 §3.4：band 再画一次 = 2a−a²，band 内沿出现硬跳变）。
                graphics.DrawImageUnscaled(bitmap, fit.OuterPx.Location);

                // 交互相位墨：按卡面 alpha 叠加（圆角/阴影自然保留），优先级 press > hover。
                if (ink.Any)
                {
                    if (string.Equals(card.Key, ink.PressKey, StringComparison.Ordinal) && ink.PressTint.A > 0)
                        DrawStateInk(graphics, bitmap, fit.OuterPx.Location, ink.PressTint);
                    else if (string.Equals(card.Key, ink.HoverKey, StringComparison.Ordinal) && ink.HoverTint.A > 0)
                        DrawStateInk(graphics, bitmap, fit.OuterPx.Location, ink.HoverTint);
                }

                drawn++;
            }
            finally
            {
                graphics.Restore(saved);
            }
        }

        System.Threading.Interlocked.Add(ref _facesDrawn, drawn);
        graphics.Restore(savedScope);
        graphics.Flush();
        // 全部卡面落笔后：full = 本代最终整窗合成；与 t0 同一次调用、同一 gen。
        if (dump is not null)
        {
            if (dumpT0 is null) SurfaceAcceptanceDump.Abort(dump);
            else SurfaceAcceptanceDump.Commit(dump, snapshot, cards, dumpT0, target);
        }

        dumpT0?.Dispose();
        return drawn;
    }

    /// <summary>整图拷贝（验收取材用）：不共享像素存储，避免目标被后续复用/释放后读到污染。</summary>
    private static Bitmap CloneFully(Bitmap source)
    {
        var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(copy);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.DrawImageUnscaled(source, 0, 0);
        return copy;
    }

    /// <summary>
    /// 把状态墨叠到卡面**副本**上（只改 A&gt;0 的像素，保留圆角/阴影的 alpha 轮廓）。
    /// <para>为什么用副本而不是直接改面：面归快照所有，合成期只读；副本只活在这一笔落墨内。</para>
    /// </summary>
    private static void DrawStateInk(Graphics graphics, Bitmap face, Point location, Color tint)
    {
        using var copy = new Bitmap(face.Width, face.Height, PixelFormat.Format32bppArgb);
        using (var paint = Graphics.FromImage(copy))
        {
            paint.CompositingMode = CompositingMode.SourceCopy;
            paint.DrawImageUnscaled(face, 0, 0);
        }

        ApplyTint(copy, tint);
        graphics.DrawImageUnscaled(copy, location);
    }

    /// <summary>按直序 ARGB 逐像素混入墨色（A 不变；B,G,R,A 为 32bpp 内存序）。</summary>
    private static void ApplyTint(Bitmap bitmap, Color tint) => SurfaceStateInkPainter.Apply(bitmap, tint);

    /// <summary>
    /// 铺页底色（**页底的唯一实现**：合成目标与实时窗体上屏共用同一条落笔）。
    /// <para>用 <c>FillRectangle</c> + <see cref="CompositingMode.SourceCopy"/> 而不是 <c>Graphics.Clear</c>：
    /// Clear 无视裁剪区，在 <c>WM_PRINT</c> 局部绘制时会把客户区外的像素一起刷掉；
    /// SourceCopy 保持 Clear 的「直接替换」语义（半透明页底也不会与旧像素混合）。</para>
    /// </summary>
    /// <param name="graphics">落笔面（离屏合成目标，或窗体 Paint 给出的 Graphics）。</param>
    /// <param name="size">落笔范围（像素）。</param>
    /// <param name="pageBase">页面底色（不透明）。</param>
    public static void PaintPageBase(Graphics graphics, Size size, Color pageBase)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (size.Width <= 0 || size.Height <= 0) return;

        var saved = graphics.CompositingMode;
        graphics.CompositingMode = CompositingMode.SourceCopy;
        try
        {
            using var brush = new SolidBrush(pageBase);
            graphics.FillRectangle(brush, 0, 0, size.Width, size.Height);
        }
        finally
        {
            graphics.CompositingMode = saved;
        }
    }

    /// <summary>
    /// 取得**本窗口专属**的整窗目标（每次调用都是新实例，不共享）。
    /// <para>归属规则：调用方（窗口账本）持有所有权，尺寸变化或窗口释放时走 <see cref="Return"/>；
    /// 本方法既无池也无尺寸桶，因此「两个同尺寸窗口拿到同一实例」在结构上不可能发生。</para>
    /// </summary>
    /// <param name="size">整窗客户区像素尺寸。</param>
    public static Bitmap Rent(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) size = new Size(1, 1);
        System.Threading.Interlocked.Increment(ref _poolMisses);
        return new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
    }

    /// <summary>释放目标（所有权交还：由持有该目标的窗口调用，释放后不得再上屏）。</summary>
    /// <param name="bitmap">由 <see cref="Rent"/> 取得且仍由调用方持有的缓冲。</param>
    public static void Return(Bitmap? bitmap)
    {
        bitmap?.Dispose();
    }

    /// <summary>复位落笔计数（卸载/测试）。目标已按窗口归属，本类不再持有可清空的缓冲；
    /// <see cref="ComposeCount"/> 是投影，随唯一账本（无复位入口）走，本方法不参与。</summary>
    public static void Clear()
    {
        System.Threading.Interlocked.Exchange(ref _facesDrawn, 0);
        System.Threading.Interlocked.Exchange(ref _cardsSkipped, 0);
        System.Threading.Interlocked.Exchange(ref _poolMisses, 0);
    }
}

/// <summary>
/// 整屏求值作业（**跨线程唯一输入物**，归属显式）：由**消费线程**（UI）创建并交付，
/// 此后只由**求值线程**读取，生产结束由提交方 <see cref="Dispose"/>。
/// <para>为什么必须带副本：已烘整窗图与页场都会被载体复用/释放（同代复用、帧代次回收），
/// 求值线程直接读它们就是「快照释放后再用」。副本是唯一的跨线程像素输入。</para>
/// <para>本类型只持有一段窗口标识字符串，不持 <c>Form</c>/<c>Control</c>：后台线程不得触碰控件。</para>
/// <para>本类型不设执行截止（见调用方票据）：求值一旦开始就必须把结果交付出去，
/// 超界只体现为 <see cref="SurfaceEvalProduct.ElapsedMs"/> 这条事实，不体现为丢弃。</para>
/// </summary>
public sealed class SurfaceEvalJob : IDisposable
{
    private readonly Bitmap? _pageFieldCopy;
    private readonly ISurfaceEvalBackdrop? _backdrop;
    private bool _disposed;

    /// <summary>构造一份求值作业（位图副本与背景口的生命期随本对象）。</summary>
    /// <param name="windowId">窗口标识（已由 UI 线程解析成字符串）。</param>
    /// <param name="contentGeneration">体积**内容代次**（不是快照逐帧代次）。</param>
    /// <param name="tier">本代档位（<see cref="SurfaceEvalDepthTier.BakedFaces"/> ⇒ 只做 D≤1 上限校验）。</param>
    /// <param name="table">该代次体积表。</param>
    /// <param name="parameters">该代次光学参数。</param>
    /// <param name="grid">视口 tile 网格（已与客户区尺寸校验一致）。</param>
    /// <param name="bakedCopy">已烘整窗图的**私有副本**（D≥2 才需要）。</param>
    /// <param name="pageFieldCopy">页场底图的**私有副本**（无页场为 null）。</param>
    /// <param name="backdrop">背景采样口（由页场副本构造；无页场为 null）。</param>
    /// <param name="compositor">求值端口（D≥2 才需要）。</param>
    /// <param name="protectedRegions">继承面保护矩形（已从借用的 span 复制为独立数组）。</param>
    public SurfaceEvalJob(
        string windowId,
        long contentGeneration,
        SurfaceEvalDepthTier tier,
        SurfaceVolumeTable table,
        in SurfaceEvalParameters parameters,
        in SurfaceEvalTileGrid grid,
        Bitmap? bakedCopy,
        Bitmap? pageFieldCopy,
        ISurfaceEvalBackdrop? backdrop,
        ISurfaceVolumeCompositor? compositor,
        SurfaceVolumeProtectedRegion[] protectedRegions)
    {
        ArgumentNullException.ThrowIfNull(windowId);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(protectedRegions);

        WindowId = windowId;
        ContentGeneration = contentGeneration;
        Tier = tier;
        Table = table;
        Parameters = parameters;
        Grid = grid;
        BakedCopy = bakedCopy;
        _pageFieldCopy = pageFieldCopy;
        _backdrop = backdrop;
        Compositor = compositor;
        ProtectedRegions = protectedRegions;
    }

    /// <summary>窗口标识（日志与事实用；不是控件引用）。</summary>
    public string WindowId { get; }

    /// <summary>体积内容代次。</summary>
    public long ContentGeneration { get; }

    /// <summary>本代档位。</summary>
    public SurfaceEvalDepthTier Tier { get; }

    /// <summary>该代次体积表。</summary>
    public SurfaceVolumeTable Table { get; }

    /// <summary>该代次光学参数。</summary>
    public SurfaceEvalParameters Parameters { get; }

    /// <summary>视口 tile 网格。</summary>
    public SurfaceEvalTileGrid Grid { get; }

    /// <summary>已烘整窗图私有副本（D=1 档为 null）。</summary>
    public Bitmap? BakedCopy { get; }

    /// <summary>求值端口（D=1 档为 null）。</summary>
    public ISurfaceVolumeCompositor? Compositor { get; }

    /// <summary>继承面保护矩形（独立数组，不再借用发布方的 span）。</summary>
    public SurfaceVolumeProtectedRegion[] ProtectedRegions { get; }

    /// <summary>背景采样口（页场私有副本之上；来源恒为 <see cref="SurfaceEvalBackdropSource.PageFieldOnly"/>）。</summary>
    public ISurfaceEvalBackdrop? Backdrop => _backdrop;

    /// <summary>页场是否真实存在（false ⇒ 背景退到页底纯色，确定性降级）。</summary>
    public bool HasPageField => _pageFieldCopy is { Width: > 0, Height: > 0 };

    /// <summary>释放作业持有的全部像素副本与背景口。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        (_backdrop as IDisposable)?.Dispose();
        BakedCopy?.Dispose();
        _pageFieldCopy?.Dispose();
    }
}

/// <summary>
/// 一次整屏求值的产物（**跨线程唯一交付物**）：由求值线程产出、由消费线程一次性接收。
/// <para>像素所有权是显式的：<see cref="TakeOverlay"/> 取出后本对象不再负责释放；
/// 未取出则 <see cref="Dispose"/> 释放。<see cref="Produced"/> 为 false 表示本代无叠加层
/// （已烘面即最终像素：D≤1、或失败、或档位越界）。</para>
/// </summary>
public sealed class SurfaceEvalProduct : IDisposable
{
    private Bitmap? _overlay;

    private SurfaceEvalProduct(
        SurfaceEvalJob job,
        Bitmap? overlay,
        SurfaceEvalFrameLedger ledger,
        double elapsedMs,
        string? failureDetail,
        string? blockedCode,
        string? blockedDetail)
    {
        WindowId = job.WindowId;
        ContentGeneration = job.ContentGeneration;
        Tier = job.Tier;
        HasPageField = job.HasPageField;
        Ledger = ledger;
        ElapsedMs = elapsedMs;
        FailureDetail = failureDetail;
        BlockedCode = blockedCode;
        BlockedDetail = blockedDetail;
        _overlay = overlay;
    }

    /// <summary>窗口标识。</summary>
    public string WindowId { get; }

    /// <summary>产物对应的体积内容代次（消费侧据此判过期）。</summary>
    public long ContentGeneration { get; }

    /// <summary>产出档位。</summary>
    public SurfaceEvalDepthTier Tier { get; }

    /// <summary>背景是否来自真实页场（false ⇒ 页底纯色降级）。</summary>
    public bool HasPageField { get; }

    /// <summary>本次求值账（未产出时为 default）。</summary>
    public SurfaceEvalFrameLedger Ledger { get; }

    /// <summary>生产耗时（毫秒，含本线程全部求值时间）。</summary>
    public double ElapsedMs { get; }

    /// <summary>生产失败原因（非 null ⇒ 无叠加层，保留已烘面）。</summary>
    public string? FailureDetail { get; }

    /// <summary>档位/几何判定拒绝码（非 null ⇒ 无叠加层；由消费侧发事实）。</summary>
    public string? BlockedCode { get; }

    /// <summary>拒绝说明。</summary>
    public string? BlockedDetail { get; }

    /// <summary>是否产出了叠加层。</summary>
    public bool Produced => _overlay is not null;

    /// <summary>取出叠加层所有权（之后由调用方释放）。</summary>
    public Bitmap? TakeOverlay()
    {
        var overlay = _overlay;
        _overlay = null;
        return overlay;
    }

    /// <summary>释放尚未取出的叠加层。</summary>
    public void Dispose()
    {
        _overlay?.Dispose();
        _overlay = null;
    }

    internal static SurfaceEvalProduct WithOverlay(
        SurfaceEvalJob job, Bitmap overlay, in SurfaceEvalFrameLedger ledger, double elapsedMs)
        => new(job, overlay, ledger, elapsedMs, null, null, null);

    internal static SurfaceEvalProduct NoOutput(SurfaceEvalJob job, double elapsedMs)
        => new(job, null, default, elapsedMs, null, null, null);

    internal static SurfaceEvalProduct Blocked(
        SurfaceEvalJob job, string code, string detail, double elapsedMs)
        => new(job, null, default, elapsedMs, null, code, detail);

    internal static SurfaceEvalProduct Failed(SurfaceEvalJob job, string detail, double elapsedMs)
        => new(job, null, default, elapsedMs, detail, null, null);
}

/// <summary>
/// 整屏求值的**生产体**（纯计算：不碰 UI、不碰车道、不读写窗口账本）。
/// <para>线程归属：只在**求值线程**执行（唯一的执行归属；没有车道就没有求值，不存在 UI 执行出口）；
/// 同一作业只执行一次，因此本类的全部可变态（编排器清单、临时缓冲）都是作业局部，不需要任何锁。</para>
/// <para>异常口径：生产体不向车道抛。任何异常收敛为带 <see cref="SurfaceEvalProduct.FailureDetail"/>
/// 的产物 —— 调用方据此保留已烘面并发一条降级事实，而不是让整帧上屏一起丢掉。</para>
/// </summary>
public static class SurfaceEvalProducer
{
    /// <summary>生产一份求值产物。</summary>
    /// <param name="job">求值作业（调用方持有，生产结束后由其释放）。</param>
    public static SurfaceEvalProduct Produce(SurfaceEvalJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var started = Stopwatch.GetTimestamp();

        if (job.Tier == SurfaceEvalDepthTier.BakedFaces) return ProducePlanCheck(job, started);

        if (job.BakedCopy is not { } baked) return SurfaceEvalProduct.Failed(job, "eval-input-missing:baked", ElapsedMs(started));
        if (job.Compositor is not { } compositor) return SurfaceEvalProduct.Failed(job, "eval-port-missing:compositor", ElapsedMs(started));

        Bitmap? overlay = null;
        try
        {
            overlay = new Bitmap(job.Grid.PixelWidth, job.Grid.PixelHeight, PixelFormat.Format32bppPArgb);
            using (var clear = Graphics.FromImage(overlay))
            {
                clear.CompositingMode = CompositingMode.SourceCopy;
                clear.Clear(Color.Transparent);
            }

            using var graphics = Graphics.FromImage(overlay);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            using var surface = new BakedEvalSurface(graphics, baked, job.Grid);

            // 编排器按作业新建：它持有可变清单（规划行、保留位图），共享即跨线程共享。
            var evaluator = new SurfaceVolumeScreenEvaluator(compositor);
            var ledger = evaluator.Evaluate(
                job.Grid, job.Table, surface, job.Backdrop, job.Parameters, job.ProtectedRegions, job.Tier);

            return SurfaceEvalProduct.WithOverlay(job, overlay, ledger, ElapsedMs(started));
        }
        catch (Exception ex)
        {
            overlay?.Dispose();
            return SurfaceEvalProduct.Failed(job, ex.GetType().Name + ":" + ex.Message, ElapsedMs(started));
        }
    }

    /// <summary>
    /// D≤1 档：不求值，只做上限校验（清单出现 D≥2 tile 即「档位说不能算、几何说必须算」）。
    /// <para>规划是 tile×体积 的开销，所以它也必须离开 UI 线程。</para>
    /// </summary>
    private static SurfaceEvalProduct ProducePlanCheck(SurfaceEvalJob job, long started)
    {
        try
        {
            var plan = new List<SurfaceEvalTilePlan>();
            SurfaceVolumeEvalPlanner.Build(job.Grid, job.Table, plan);
            for (var i = 0; i < plan.Count; i++)
            {
                var entry = plan[i];
                if (entry.Tier != SurfaceEvalDepthTier.Composite) continue;

                return SurfaceEvalProduct.Blocked(
                    job,
                    "surface-eval-tier-overflow",
                    $"档位上限定为 D≤1，但 tile {entry.TileIndex}（{entry.Reason}，深度上界 {entry.DepthUpperBound}）必须走 D≥2",
                    ElapsedMs(started));
            }

            return SurfaceEvalProduct.NoOutput(job, ElapsedMs(started));
        }
        catch (Exception ex)
        {
            return SurfaceEvalProduct.Failed(job, ex.GetType().Name + ":" + ex.Message, ElapsedMs(started));
        }
    }

    private static double ElapsedMs(long started)
        => Math.Round((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, 2);
}

/// <summary>
/// 已烘面落笔面：把整屏求值编排的落笔口接到**求值叠加层**上。
/// <para>叠加层独立于已烘整窗图：同代求值只算一次，之后每帧把叠加层直接压在已烘图上，
/// 不会因为「重算已烘图」而让 D≥2 的玻璃像素消失。</para>
/// <para>D≤1 是零写（<see cref="KeepComposed"/>）：已烘图已含页场与卡面。</para>
/// <para>D≥2 只接受已编码 <see cref="SurfaceEvalPixelFormat.SrgbRgba8"/>：线性 f32 的色彩空间编码
/// 属求值端口（<c>PenetrationContract</c> 的唯一解码口径），载体侧不再写第二份。</para>
/// <para>缝测量与落笔读的是两块内存：贴边内侧取自 <paramref name="result"/>，相邻已烘像素取自
/// <c>_baked</c>（作业私有副本，不再是窗口目标）。</para>
/// <para>线程归属：实例只在生产体内创建与使用，绑定单一线程；<c>_baked</c> 的所有权属于
/// <see cref="SurfaceEvalJob"/>，本类只读不释放。</para>
/// </summary>
internal sealed class BakedEvalSurface : ISurfaceEvalSurface, IDisposable
{
    private readonly Graphics _graphics;
    private readonly Bitmap _baked;
    private readonly SurfaceEvalTileGrid _grid;
    private Bitmap? _scratch;
    private byte[]? _row;

    internal BakedEvalSurface(Graphics graphics, Bitmap baked, in SurfaceEvalTileGrid grid)
    {
        _graphics = graphics;
        _baked = baked;
        _grid = grid;
    }

    /// <summary>本 tile 保留已烘像素（零写；调用只为账本与诊断）。</summary>
    /// <param name="tileIndex">tile 下标（行主序）。</param>
    public void KeepComposed(int tileIndex)
    {
        // 保留已烘像素：本图已是页场 + 深度序卡面，任何重搬都会抹掉已烘内容。
    }

    public void BlitComposed(
        int tileIndex, SurfaceEvalPixelRect pixelBounds, in SurfaceEvalTileResult result)
    {
        if (result.Status != SurfaceEvalTileStatus.Composed)
        {
            throw new InvalidOperationException(
                $"BakedEvalSurface:BlitComposed 收到非 Composed 结果（{result.Status}）");
        }

        if (result.Format != SurfaceEvalPixelFormat.SrgbRgba8)
        {
            throw new NotSupportedException(
                "surface-eval:format-unsupported:" + result.Format + "（载体只接受 SrgbRgba8）");
        }

        if (result.Width != pixelBounds.Width || result.Height != pixelBounds.Height)
        {
            throw new InvalidOperationException(
                $"surface-eval:size-mismatch:{result.Width}×{result.Height} vs {pixelBounds.Width}×{pixelBounds.Height}");
        }

        var width = Math.Max(result.Width, _scratch?.Width ?? 0);
        var height = Math.Max(result.Height, _scratch?.Height ?? 0);
        if (_scratch is null || _scratch.Width < result.Width || _scratch.Height < result.Height)
        {
            _scratch?.Dispose();
            _scratch = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        }

        var rowBytes = result.Width * 4;
        if (_row is null || _row.Length < rowBytes) _row = new byte[rowBytes];
        var row = _row;
        var pixels = result.Pixels;
        var data = _scratch.LockBits(
            new Rectangle(0, 0, result.Width, result.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            for (var y = 0; y < result.Height; y++)
            {
                // SrgbRgba8（R,G,B,A，直序）→ GDI+ 32bppPArgb（B,G,R,A，**预乘**）。
                // 目标位图声明为 PArgb：若不乘 alpha，半透明 tile 的 RGB 会被 GDI+ 当已预乘再乘一次，
                // 表现为边缘发黑/发灰；预乘必须在本唯一写入点完成，读方不再二次换算。
                var sourceRow = pixels.Span.Slice(y * result.StrideBytes, rowBytes);
                for (var x = 0; x < result.Width; x++)
                {
                    var o = x * 4;
                    var alpha = sourceRow[o + 3];
                    if (alpha == 255)
                    {
                        row[o] = sourceRow[o + 2];
                        row[o + 1] = sourceRow[o + 1];
                        row[o + 2] = sourceRow[o];
                        row[o + 3] = 255;
                    }
                    else if (alpha == 0)
                    {
                        row[o] = 0;
                        row[o + 1] = 0;
                        row[o + 2] = 0;
                        row[o + 3] = 0;
                    }
                    else
                    {
                        row[o] = (byte)((sourceRow[o + 2] * alpha + 127) / 255);
                        row[o + 1] = (byte)((sourceRow[o + 1] * alpha + 127) / 255);
                        row[o + 2] = (byte)((sourceRow[o] * alpha + 127) / 255);
                        row[o + 3] = alpha;
                    }
                }

                Marshal.Copy(row, 0, data.Scan0 + (y * data.Stride), rowBytes);
            }
        }
        finally
        {
            _scratch.UnlockBits(data);
        }

        _graphics.DrawImage(
            _scratch,
            new Rectangle(pixelBounds.X, pixelBounds.Y, result.Width, result.Height),
            new Rectangle(0, 0, result.Width, result.Height),
            GraphicsUnit.Pixel);
    }

    /// <summary>
    /// 缝测量：本 tile **内侧贴边**的一列/行（取自刚写出的 <paramref name="result"/>）对**相邻已烘区贴边**的一列/行
    /// （取自已烘整窗图，位于本 tile 之外的紧邻像素）。
    /// <para>返回该边全部像素、R/G/B（α 非全 255 时含 α）的最大级差 0..255。α 两侧都为 255 时不参与。</para>
    /// <para>任一前提不成立（格式不支持 / 非 Composed / 方位无边 / tile 越界 / 邻带越出位图）⇒ -1：
    /// 「没测」与「测了没有缝（0）」是两个事实，禁压平。</para>
    /// </summary>
    /// <param name="tileIndex">求值 tile 下标（行主序）。</param>
    /// <param name="result">该 tile 的已合成结果（读取其贴边像素）。</param>
    /// <param name="direction">须测量的边（相对本 tile）。</param>
    public int MeasureBoundaryDelta(
        int tileIndex, in SurfaceEvalTileResult result, SurfaceEvalSeamDirection direction)
    {
        if (direction == SurfaceEvalSeamDirection.None) return -1;
        if (result.Status != SurfaceEvalTileStatus.Composed) return -1;
        if (result.Format != SurfaceEvalPixelFormat.SrgbRgba8) return -1;
        if ((uint)tileIndex >= (uint)_grid.TileCount) return -1;

        var bounds = _grid.PixelBoundsOf(tileIndex);
        if (bounds.Width <= 0 || bounds.Height <= 0) return -1;
        if (result.Width != bounds.Width || result.Height != bounds.Height) return -1;

        var column = tileIndex % _grid.TilesX;
        var row = tileIndex / _grid.TilesX;
        switch (direction)
        {
            case SurfaceEvalSeamDirection.Left when column == 0: return -1;
            case SurfaceEvalSeamDirection.Right when column + 1 >= _grid.TilesX: return -1;
            case SurfaceEvalSeamDirection.Top when row == 0: return -1;
            case SurfaceEvalSeamDirection.Bottom when row + 1 >= _grid.TilesY: return -1;
        }

        // 已烘侧取样带 = 本 tile 之外、紧邻的一列/行（不跨 tile、不越界）。
        int bandX, bandY, bandW, bandH;
        switch (direction)
        {
            case SurfaceEvalSeamDirection.Left:
                bandX = bounds.X - 1;
                bandY = bounds.Y;
                bandW = 1;
                bandH = bounds.Height;
                break;
            case SurfaceEvalSeamDirection.Right:
                bandX = bounds.X + bounds.Width;
                bandY = bounds.Y;
                bandW = 1;
                bandH = bounds.Height;
                break;
            case SurfaceEvalSeamDirection.Top:
                bandX = bounds.X;
                bandY = bounds.Y - 1;
                bandW = bounds.Width;
                bandH = 1;
                break;
            default:
                bandX = bounds.X;
                bandY = bounds.Y + bounds.Height;
                bandW = bounds.Width;
                bandH = 1;
                break;
        }

        if (bandX < 0 || bandY < 0 || bandX + bandW > _baked.Width || bandY + bandH > _baked.Height)
        {
            return -1;
        }

        // 落笔与读取必须同一块内存：先把 GDI+ 已提交的绘制刷到目标位图再读。
        _graphics.Flush(FlushIntention.Sync);

        var vertical = direction is SurfaceEvalSeamDirection.Left or SurfaceEvalSeamDirection.Right;
        var length = vertical ? bounds.Height : bounds.Width;
        var pixels = result.Pixels;
        var stride = result.StrideBytes;
        var data = _baked.LockBits(
            new Rectangle(bandX, bandY, bandW, bandH),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            var max = 0;
            for (var i = 0; i < length; i++)
            {
                // tile 内侧贴边像素（sRGB8 直序 R,G,B,A）。
                var tileOffset = direction switch
                {
                    SurfaceEvalSeamDirection.Left => i * stride,
                    SurfaceEvalSeamDirection.Right => (i * stride) + ((bounds.Width - 1) * 4),
                    SurfaceEvalSeamDirection.Top => i * 4,
                    _ => ((bounds.Height - 1) * stride) + (i * 4),
                };

                // 已烘邻边像素（GDI+ 32bpp 内存序 B,G,R,A）。
                var bakedPixel = vertical
                    ? data.Scan0 + (i * data.Stride)
                    : data.Scan0 + (i * 4);

                var b = Marshal.ReadByte(bakedPixel, 0);
                var g = Marshal.ReadByte(bakedPixel, 1);
                var r = Marshal.ReadByte(bakedPixel, 2);
                var a = Marshal.ReadByte(bakedPixel, 3);

                var src = pixels.Span.Slice(tileOffset, 4);
                max = Math.Max(max, Math.Abs(src[0] - r));
                max = Math.Max(max, Math.Abs(src[1] - g));
                max = Math.Max(max, Math.Abs(src[2] - b));

                // α：两侧都 255 时跳过（不透明区的 α 没有缝可言）。
                if (a != 255 || src[3] != 255) max = Math.Max(max, Math.Abs(src[3] - a));

                if (max >= 255) break;
            }

            return max;
        }
        finally
        {
            _baked.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        // 只释放自建的临时缓冲；已烘副本归作业（Job）持有，禁止在此 Dispose。
        _scratch?.Dispose();
        _scratch = null;
    }
}
