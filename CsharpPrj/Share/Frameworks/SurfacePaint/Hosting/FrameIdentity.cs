#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 帧域身份（载体 id + 目标 id）。
/// <para>窗口/载体的差异只以本键表达：注册表、账本与日志按域归并，调度器不按窗口类型分支。</para>
/// </summary>
/// <param name="CarrierId">载体标识（winforms/html/engine）。</param>
/// <param name="TargetId">载体内的目标 id（窗口 id 等）。</param>
public readonly record struct FrameDomainKey(string CarrierId, string TargetId)
{
    /// <summary>文本口径（日志/断言用；稳定，不含随机量）。</summary>
    public override string ToString() => CarrierId + "|" + TargetId;
}

/// <summary>
/// 一次调度拍的身份（域 + 单调序号）。
/// <para>同一域内序号只增：用于把「同一拍只问一次」与后续提交物按拍对齐。</para>
/// </summary>
/// <param name="Domain">帧域。</param>
/// <param name="Sequence">域内拍序号（单调递增）。</param>
public readonly record struct FrameTickId(FrameDomainKey Domain, long Sequence)
{
    /// <summary>文本口径（日志/断言用）。</summary>
    public override string ToString() => Domain + "#" + Sequence;
}
