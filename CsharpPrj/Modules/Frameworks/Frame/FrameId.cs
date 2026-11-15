#nullable enable

namespace Modules.Frameworks.Frame;

/// <summary>
/// 帧标识（**帧原语**：账本稳定主键；同一帧同一段最多记一次）。
/// <para>只携带单调递增序号，不绑定窗口/载体：窗口是主体（subject），不是帧本身。</para>
/// </summary>
/// <param name="Value">单调递增序号（由 <see cref="FrameLedger.Begin"/> 唯一分配）。</param>
public readonly record struct FrameId(long Value)
{
    /// <summary>序号文本（日志/断言用）。</summary>
    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
