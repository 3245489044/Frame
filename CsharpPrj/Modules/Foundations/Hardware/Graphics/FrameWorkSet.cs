using System;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 一帧像素交付的**容量口径唯一声明源**：命名段池预算、发布段保留预算、真实峰值上界三件都在这里，
/// 引擎侧发布保留表与框架侧命名段池只从这里取数，不再各写一个常量。
///
/// <para><b>三个数分列（2560×1440 RGBA8 单段 = 14.0625 MiB）</b></para>
/// <list type="bullet">
/// <item><b>池上限</b> <see cref="PoolBudgetBytes"/> = 225 MiB = 16 段。依据：生产形状「15 卡 @2560×1440」
/// 一整帧工作集 15×14.0625 = 210.9375 MiB，向上取整到 16 段。稳态下 15 段全部命中池，不再逐卡 CreateNew。</item>
/// <item><b>保留上限</b> = 两个上界取 min：陈旧度 <see cref="RetainedFramesByStaleness"/> = 4 拍
/// （新鲜度约束，小窗口不会读到更旧的帧），字节 <see cref="RetentionBudgetBytes"/> = 56.25 MiB
/// （内存约束；4K 单帧 31.64 MiB ⇒ 只剩 1 拍）。有效深度由 <see cref="EffectiveRetentionDepth"/> 给出并进心跳。</item>
/// <item><b>总命名段上限</b> <see cref="TotalNamedCeilingBytes"/> = 288 MiB = 池 225 + 保留 56.25，向上取整。</item>
/// </list>
///
/// <para><b>288 MiB 是池/保留的上限，不是进程内存上限</b>（旧注释若把它当内存上限读就错了）。
/// 预算不足时该卡回落到引擎自建段出图——自建段仍占内存，只是不占池。真实峰值公式：</para>
/// <code>
/// 真实峰值 ≈ 池上限 + 保留上限 + 回落卡数 × 单帧字节 + 背景预算(32 MiB) + 小段(items/体积)
/// </code>
/// <para>最坏情况（4K 3840×2160，单段 31.640625 MiB，15 卡）：池只装得下 7 段 ⇒ 8 卡回落，
/// 8×31.64 = 253.1 MiB 同帧共存（帧在批末统一被读，不能在卡间回收）：
/// 225 + 56.25 + 253.1 + 32 ≈ <b>566.4 MiB</b> 命名段。托管瞬态另计（桥逐卡 new byte[] 15×31.64 ≈ 474.6 MiB），
/// 这一项本轮不动。稳态（1440p 15 卡）则是 210.9 + 0 + 32 ≈ 243 MiB。</para>
///
/// <para><b>上限是可调声明，不随场景漂移</b>：卡数与尺寸**不参与**上限计算；换机器/换生产形状时只改
/// <see cref="PoolBudgetBytes"/> 一处，并同步注释里的依据（当前 = 15 卡@1440p 一整帧工作集取整 16 段）。</para>
///
/// <para><b>溢出是可见降级，不是静默截断</b>：池因预算拒绝租段时，该卡按既有路径自建段出图，
/// 由调用方按帧聚合成一条 <c>frame-section-over-capacity</c>（带本帧回落卡数），不逐卡刷日志。</para>
///
/// <para><b>保留代数的边界（已知取舍，非缺陷）</b>：4K 下单帧 31.64 MiB，保留上限 56.25 MiB 只兜得住 1 代
/// （1440p 是 4 代）。单卡路径（无调用方预建 OutputShm）在 4K 下若前端漏读一拍，被保留的那一代可能在下次读取前
/// 被淘汰；表现为该卡本拍「段不存在」⇒ 报未就绪并在下一拍重画，**不会读到旧段/别人的像素**。
/// 批量路径始终由调用方预建段，不经过保留表。若将来 4K 单卡路径的漏读重画成为常态，应提高本上限并重算总上限，
/// 而不是把 1 代悄悄当成 4 代。</para>
/// </summary>
public static class FrameWorkSet
{
    /// <summary>每像素字节数（RGBA8；不反向依赖 UI 层）。</summary>
    public const int BytesPerPixel = 4;

    /// <summary>池上限：225 MiB = 16 段 @2560×1440（依据见类型注释）。换生产形状时只改这里。</summary>
    public const long PoolBudgetBytes = 225L * 1024 * 1024;

    /// <summary>发布段保留上限：56.25 MiB = 4 段 @2560×1440（沿用现有 EntryLimit=4 的可观测容量）。</summary>
    public const long RetentionBudgetBytes = 56L * 1024 * 1024 + 256L * 1024;

    /// <summary>池 + 保留的总命名段上限：288 MiB（向上取整；不含回落自建段与背景预算）。</summary>
    public const long TotalNamedCeilingBytes = 288L * 1024 * 1024;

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
    /// 那里数「一条泳道能回溯几拍」。字节仍由 <see cref="PoolBudgetBytes"/> 封顶（取小者生效）。</para>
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
