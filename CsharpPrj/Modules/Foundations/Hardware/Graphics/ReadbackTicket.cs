namespace Modules.Hardware.Graphics;

/// <summary>
/// 回读完成身份：提交时随拷贝绑定，读取完成时原样带回。
/// <para>它把「这一帧属于哪条泳道、哪一代传输、哪个 token」与「这一帧读完了」合并成同一条事实，
/// 调用方不再需要第二张「提交序号 → token」映射表来判断收到的帧是谁的。</para>
/// <para><see cref="Generation"/> 是泳道传输代次：传输被回收重建后自增，旧票据自然失配，
/// 不会把上一代资源的完成信号误认成当前代。</para>
/// </summary>
public readonly record struct ReadbackTicket(
    string Lane,
    long Sequence,
    long Generation,
    string FrameToken,
    string LightToken,
    double CpuSubmitMs,
    long SubmittedTimestamp)
{
    /// <summary>
    /// 提交该帧的生产者身份（卡级、跨拍稳定）。空串表示该泳道没有单一所有者，
    /// 读取方只能退回内容 token 判等。
    /// </summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>空票据（仅诊断/未提交路径使用）。</summary>
    public static ReadbackTicket None => default;

    /// <summary>是否为空票据。</summary>
    public bool IsNone => string.IsNullOrEmpty(Lane) && Sequence == 0;
}
