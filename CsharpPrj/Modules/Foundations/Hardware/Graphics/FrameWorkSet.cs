using System;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 一帧像素交付的**容量口径唯一声明源**：命名段池预算、发布段保留预算、真实峰值上界三件都在这里，
/// 引擎侧发布保留表与框架侧命名段池只从这里取数，不再各写一个常量。
///
/// <para><b>三个数分列（2560×1440 RGBA8 单段 = 14.0625 MiB）</b></para>
/// <list type="bullet">
/// <item><b>池的需求按形状算，上限与形状无关</b>：需求 <see cref="PoolDemandBytes"/> = 单帧字节 × 卡数
/// （1440p 15 卡 = 210.9 MiB；4K 15 卡 = 474.6 MiB）；生效预算 = min(需求, <see cref="PoolHardCeilingBytes"/>)。
/// 需求本身不能当上限，否则池永远不拒、回落计数恒 0；硬顶 1 GiB 才允许触发回落。</item>
/// <item><b>保留上限</b> = 两个上界取 min：陈旧度 <see cref="RetainedFramesByStaleness"/> = 4 拍
/// （新鲜度约束，小窗口不会读到更旧的帧），字节 <see cref="RetentionBudgetBytes"/> = 56.25 MiB
/// （内存约束；4K 单帧 31.64 MiB ⇒ 有效深度 1 拍，只影响单卡路径的回读深度，不影响批量池的出图路径）。
/// 有效深度由 <see cref="EffectiveRetentionDepth"/> 给出并进心跳。</item>
/// <item><b>总命名段</b>：需求 <see cref="NamedDemandBytes"/> = 单帧字节 × 卡数 + 单帧字节 × 有效保留深度；
/// 硬顶 <see cref="NamedHardCeilingBytes"/> = 1 GiB（与形状无关）。旧 288 MiB 是「225 + 56.25」按 1440p 定的，
/// 只能当 1440p 的算例，不能当全局硬上限。</item>
/// </list>
///
/// <para><b>上限是命名段的工作集口径，不是进程内存上限</b>。预算不足时该卡回落到引擎自建段出图——
/// 自建段仍占内存，只是不占池。真实峰值公式：</para>
/// <code>
/// 真实峰值 ≈ 池上限 + 保留上限 + 回落卡数 × 单帧字节 + 背景预算(32 MiB) + 小段(items/体积)
/// </code>
/// <para>1440p 15 卡：210.9 + 56.25 + 0 + 32 ≈ 299 MiB。4K 15 卡：474.6 + 33.2 + 0 + 32 ≈ 540 MiB
/// （min(需求 474.6, 池硬顶 935.75) = 需求，回落为 0）。4K 32 卡：需求 1012.5 &gt; 池硬顶 935.75 ⇒
/// 池装 29 段、约 3 卡回落（这是硬顶真正生效的场景）。托管瞬态另计（桥逐卡 new byte[] 15×31.64 ≈ 474.6 MiB），本轮不动。</para>
///
/// <para><b>预算是 min(形状需求, 硬顶)</b>：批开始时桥把 <c>min(<see cref="PoolDemandBytes"/>,
/// <see cref="PoolHardCeilingBytes"/>)</c> 设置到池上。只有硬顶能触发回落（该卡自建段、计入
/// <c>sectionPoolRejections</c>），不静默、不抛异常中断出帧；需求本身不会拒，所以它不能当上限。</para>
///
/// <para><b>溢出是可见降级，不是静默截断</b>：池因预算拒绝租段时，该卡按既有路径自建段出图，
/// 由调用方按帧聚合成一条 <c>frame-section-over-capacity</c>（带本帧回落卡数），不逐卡刷日志。</para>
///
/// <para><b>保留代数只约束单卡路径的回读深度</b>：4K 下单帧 31.64 MiB，保留上限 56.25 MiB 只兜得住 1 代
/// （1440p 是 4 代）。它限制的是「前端最多能回溯几拍」，不是「段要新建几次」——批量路径的段由池按
/// 形状推导预算常驻复用（4K 15 卡 15 段全部命中，不逐帧重建）；自建段只在池拒绝时出现，已计入
/// <c>sectionPoolRejections</c>，并由宿主 <c>selfBuiltFrames</c> 报出每帧真实建段次数。
/// 若 4K 单卡路径的漏读重画成为常态，应提高本上限并重算 <see cref="TotalNamedCeiling"/>，
/// 而不是把 1 代悄悄当成 4 代。</para>
/// </summary>
public static class FrameWorkSet
{
    /// <summary>每像素字节数（RGBA8；不反向依赖 UI 层）。</summary>
    public const int BytesPerPixel = 4;

    /// <summary>
    /// 池的**形状需求**（不是上限）：单帧字节 × 批内卡数（1440p 15 卡 = 210.9 MiB；4K 15 卡 = 474.6 MiB）。
    /// <para>需求由形状算出来，**不能当上限用**——那样池永远不会拒，<c>sectionPoolRejections</c> 成为恒 0 的
    /// 构造性事实。真正生效的是 <c>min(需求, <see cref="PoolHardCeilingBytes"/>）</c>。</para>
    /// </summary>
    public static long PoolDemandBytes(int cards, long frameBytes)
        => Math.Max(0, frameBytes) * Math.Max(1, cards);

    /// <summary>发布段保留上限：56.25 MiB = 4 段 @2560×1440（沿用现有 EntryLimit=4 的可观测容量）。</summary>
    public const long RetentionBudgetBytes = 56L * 1024 * 1024 + 256L * 1024;

    /// <summary>背景（模糊/纹理）预算：32 MiB（原注释口径，未变）。</summary>
    public const long BackdropBudgetBytes = 32L * 1024 * 1024;

    /// <summary>
    /// **与形状无关的命名段总硬顶：1 GiB。**
    /// <para>依据：单批卡数上限 32（<c>SurfaceFrameContract.MaxBatchCards</c>）× 4K 单帧 31.64 MiB ≈ 1012.5 MiB，
    /// 即「最大批 × 最大单边」的几何上界，向上取整到 1 GiB；约为 4 GiB 显存/共享段的 25%，
    /// 也是 64 位进程页文件可承受的常驻工作集。它才是允许触发回落的那条线。</para>
    /// </summary>
    public const long NamedHardCeilingBytes = 1L * 1024 * 1024 * 1024;

    /// <summary>池的硬顶 = 总硬顶 − 保留预算 − 背景预算 = 1024 − 56.25 − 32 = 935.75 MiB。</summary>
    public const long PoolHardCeilingBytes = NamedHardCeilingBytes - RetentionBudgetBytes - BackdropBudgetBytes;

    /// <summary>
    /// 命名段的**形状需求** = 单帧字节 × 卡数 + 单帧字节 × 有效保留深度（4K 15 卡 ≈ 507.8 MiB）。
    /// <para>需求超过 <see cref="NamedHardCeilingBytes"/> 时按降级处理（回落 + 计数），不静默放行。</para>
    /// </summary>
    public static long NamedDemandBytes(long frameBytes, int cards)
        => PoolDemandBytes(cards, frameBytes)
           + Math.Max(0, frameBytes) * EffectiveRetentionDepth(frameBytes);

    /// <summary>单段字节数（像素 + 头；头大小由调用方给出，缺省 0 表示只算像素）。</summary>
    public static long FrameBytes(int width, int height, int headerBytes = 0)
        => (long)Math.Max(0, width) * Math.Max(0, height) * BytesPerPixel + Math.Max(0, headerBytes);

    /// <summary>
    /// 发布段保留表的**陈旧度上限（拍）**：一条泳道最多能回溯几拍。
    /// <para>这是新鲜度约束，不是内存约束：超过这么多拍仍未读走的段会被淘汰，前端表现为「段不存在 ⇒ 未就绪 ⇒ 下一拍重画」，
    /// 可见且正确。**不随批内卡数变化**（卡数约束的是池，不是这条泳道的回溯深度）。</para>
    /// <para>字节上界 <see cref="RetentionBudgetBytes"/> 是第二个上界，两者取 min：小窗口由本值封顶（最多 4 拍），
    /// 大窗口由字节封顶（4K 只剩 1 拍）。</para>
    /// </summary>
    public const int RetainedFramesByStaleness = 4;

    /// <summary>
    /// 输出帧段**池**的条数上界 = 批内卡数（一卡一段；仅池用，不用于保留表）。
    /// <para>**不乘在途拍**：池键是 <c>(宽,高,批内槽位)</c>，同一槽位下一拍复用同一段；而像素读取发生在桥调用内
    /// （<c>ParseBatchResponse</c> 逐卡把段读成数组后才 <c>Return</c>），所以「上一拍的段还在被读」不会与下一拍租用重叠。
    /// 若将来把像素读取移出桥调用（跨拍异步交付），这条前提失效，必须重新引入第二代并改这里。</para>
    /// <para>与 <see cref="RetainedFramesByStaleness"/> 是两个不同的量：这里数「一帧有多少段要同时驻留」，
    /// 那里数「一条泳道能回溯几拍」。字节由 min(形状需求, <see cref="PoolHardCeilingBytes"/>) 封顶。</para>
    /// </summary>
    public static int RetainedEntriesByCards(int cards) => Math.Max(1, cards);

    /// <summary>
    /// 当前形状下的**有效保留深度**（拍）= min(<see cref="RetainedFramesByStaleness"/>,
    /// floor(<see cref="RetentionBudgetBytes"/> / 单帧字节))。
    /// <para>4K 会从 4 拍降到 1 拍：这是可见账目，不是注释——宿主把本值写进低频汇总，
    /// 运维/性能统计才能区分「前端读得慢」与「保留上限不足」。</para>
    /// </summary>
    public static int EffectiveRetentionDepth(long frameBytes)
    {
        if (frameBytes <= 0) return RetainedFramesByStaleness;
        var byBytes = (int)Math.Max(1, RetentionBudgetBytes / frameBytes);
        return Math.Min(RetainedFramesByStaleness, byBytes);
    }

}
