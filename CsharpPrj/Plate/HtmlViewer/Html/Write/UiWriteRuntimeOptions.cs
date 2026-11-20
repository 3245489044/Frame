#nullable enable

namespace UiBackend.Html;

/// <summary>键冲突处置档（C2）：Shadow = 只报可见化；Enforce = 整文档拒绝（<c>UiWriteStatus.KeyConflict</c>）。</summary>
public enum KeyConflictPolicy
{
    Shadow = 0,
    Enforce,
}

/// <summary>
/// 写回运行时开关与帧预算（B5-1：L3 配置级，运行时可变）。
/// <para>默认值语义：<see cref="FrameBudget"/>=false ⇒ 只记账不丢弃（零回归）；
/// <see cref="InteractiveFastPath"/>=true ⇒ 交互来源不被收敛屏障拖慢（B4 验收所需）；
/// 其余开关默认开启（已是现状契约）。</para>
/// </summary>
public sealed record UiWriteRuntimeOptions
{
    /// <summary>缺省配置（宿主未注入时使用；单一默认源）。</summary>
    public static UiWriteRuntimeOptions Default { get; } = new();

    /// <summary>帧预算开关（关 ⇒ 只记账不丢弃）。</summary>
    public bool FrameBudget { get; init; }

    /// <summary>交互快路径开关（关 ⇒ 交互来源按刷新语义处理）。</summary>
    public bool InteractiveFastPath { get; init; } = true;

    /// <summary>单次刷新计划的操作数上限（预算判据）。</summary>
    public int MaxOpsPerFlush { get; init; } = 256;

    /// <summary>单次刷新计划的字节上限（预算判据）。</summary>
    public int MaxBytesPerFlush { get; init; } = 256 * 1024;

    /// <summary>单拍写入节点数上限（**主预算**，D4 修复；0 = 不限）。</summary>
    public int MaxNodesPerBeat { get; init; } = 1500;

    /// <summary>后台来源（刷新/流）单拍节点数上限（交互不受此限，只受 <see cref="MaxNodesPerBeat"/>）。</summary>
    public int MaxNodesPerBeatBackground { get; init; } = 500;

    /// <summary>节点数超过此值 ⇒ 该节改走 BulkReplace（整体替换，一次 DOM 赋值）。</summary>
    public int BulkNodeThreshold { get; init; } = 800;

    /// <summary>键集合变化率超过此值 ⇒ BulkReplace；1.0 = 永不按比率 Bulk（灰度回退）。</summary>
    public double BulkRatioThreshold { get; init; } = 0.5;

    /// <summary>Bulk 原语总开关（关 ⇒ 恒 Patch，行为等价单原语时代）。</summary>
    public bool BulkReplaceEnabled { get; init; } = true;

    /// <summary>节批量写入口开关（关 ⇒ 旧逐目标 WriteCoreAsync 路径，灰度回退）。</summary>
    public bool UseSectionWriter { get; init; }

    /// <summary>
    /// 键冲突处置档（C2 三档迁移的唯一开关）：<see cref="KeyConflictPolicy.Shadow"/> = 只报可见化、仍落地（现状等价）；
    /// <see cref="KeyConflictPolicy.Enforce"/> = 重复键整文档拒绝（<see cref="UiBackend.Abstractions.UiWriteStatus.KeyConflict"/>）。
    /// <para>缺省 Shadow：翻档是声明一行，不是改代码（迁移纪律同 CallGovernance）。</para>
    /// </summary>
    public KeyConflictPolicy KeyConflictMode { get; init; } = KeyConflictPolicy.Shadow;

    /// <summary>交互车道预留（毫秒/窗口；只记账不阻断，供 queueMs 分账判定）。</summary>
    public int InteractiveReserveMs { get; init; } = 12;

    /// <summary>stream 车道可丢（压力下降级丢弃并计数可见）。</summary>
    public bool StreamDroppable { get; init; } = true;

    /// <summary>F5 渐进表面：按 壳→结构→内容→装饰 排序，预算压力下先丢装饰（关 ⇒ 旧行为）。</summary>
    public bool ProgressiveSurface { get; init; } = true;

    /// <summary>单次刷新的落地耗时上限（毫秒；超限 ⇒ 记账并降级）。</summary>
    public int MaxMsPerFlush { get; init; } = 50;

    /// <summary>指标上报间隔（毫秒；60s 限流，防指标自身洪泛）。</summary>
    public int MetricsReportIntervalMs { get; init; } = 60_000;

    /// <summary>
    /// 目标级连续失败熔断阈值（达 N 次 ⇒ 该目标降级退避）。
    /// <para>取值依据：实测失败写回环 651 次 / 97.2s ≈ 6.7 次/秒，N=3 ⇒ 最迟 0.45s 进入降级；
    /// N&gt;1 保留一次瞬时失败的重试余量，不把偶发抖动直接判死。</para>
    /// </summary>
    public int ConsecutiveFailureLimit { get; init; } = 3;

    /// <summary>
    /// 降级退避时长（毫秒；窗口内该目标不再发起写回）。
    /// <para>取值依据：实测写回周期 149ms，1000ms ≈ 6.7 个周期 ⇒ 尝试率由 6.7 次/秒压到 ≤1 次/秒，
    /// 同时远短于 5s 的 UI 告警节拍，不会掩盖恢复。</para>
    /// </summary>
    public int FailureBackoffMs { get; init; } = 1000;

    /// <summary>
    /// 单次 drain 分片的笔数上限（超出即让出 UI 回合，下一片继续）。
    /// <para>取值依据：实测写回周期 149ms，4 笔 ≈ 0.6s 的稳态请求量；一片 4 笔在 <see cref="DrainSliceBudgetMs"/>
    /// 预算内可完成，超过即说明请求在堆积（分片日志可见），正常单笔写回不受影响。</para>
    /// </summary>
    public int MaxWritesPerDrainSlice { get; init; } = 4;

    /// <summary>
    /// 单次 drain 分片的时间预算（毫秒；超出即让出 UI 回合）。
    /// <para>取值依据：60fps 帧预算 16.7ms &lt; 40ms &lt; <see cref="MaxMsPerFlush"/>=50ms ⇒ 一片的工作量
    /// 不超过「一次刷新的落地上限」量级，保证片与片之间消息循环能处理输入与重绘。</para>
    /// </summary>
    public int DrainSliceBudgetMs { get; init; } = 40;

    /// <summary>
    /// 长跑 drain 心跳间隔（毫秒）：同一 drain 超过该时长仍在跑 ⇒ 每片输出一行可判事实。
    /// <para>取值依据：与 <see cref="FailureBackoffMs"/> 同量级（1000ms）⇒ 每秒一行，既能判「drain 未结束」，又不刷屏。</para>
    /// </summary>
    public int DrainHeartbeatMs { get; init; } = 1_000;

    /// <summary>
    /// 单次 drain 的笔数硬上限（超出即判重入自环并中止本 drain，待写内容留预览）。
    /// <para>取值依据：实测失败写回环 651 次 / 97.2s ≈ 6.7 次/秒 ⇒ 5s 内稳态 ≤34 笔；64 笔约为其 2 倍余量。</para>
    /// </summary>
    public int MaxWritesPerDrain { get; init; } = 64;

    /// <summary>
    /// 单次 drain 的时长硬上限（毫秒；超出即中止本 drain）。
    /// <para>取值依据：同上，稳态 5s 内 ≤34 笔 / 约 5s 写回周期累计；超出即说明写回已成自环，
    /// 中止把「UI 线程挂死」转成可见失败（<c>EventBridge_writeback.drain_aborted</c>）。</para>
    /// </summary>
    public int MaxDrainDurationMs { get; init; } = 5_000;
}
