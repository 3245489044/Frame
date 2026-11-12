using System;
using System.Collections.Generic;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 帧泵启动参数：硬件档位 + 九相位额度表 + 通道额度 + 降级策略。
/// <para>九相位必须<b>逐一显式声明</b>（缺一即启动失败）：漏声明等于「无界」，本工程不允许无界。</para>
/// </summary>
public sealed class FramePumpOptions
{
    /// <summary>硬件档位事实（由宿主在设备创建后填写；未探测时用 <see cref="HardwareProfile.Unspecified"/>）。</summary>
    public required HardwareProfile Profile { get; init; }

    /// <summary>九相位额度，下标 = <c>(int)FramePhase</c>；长度与相位枚举一致。</summary>
    public required FramePhaseQuota[] Phases { get; init; }

    /// <summary>
    /// 额外的通道额度（同一相位上除主通道外的链路通道，例如 Materialize 相位的
    /// ResidentEnter / MeshSubmit / MeshCommit）。每帧 Begin 时按此表向账本声明。
    /// </summary>
    public IReadOnlyList<PhaseQuota> Channels { get; init; } = Array.Empty<PhaseQuota>();

    /// <summary>超支降级策略。</summary>
    public IFrameDegradePolicy Degrade { get; init; } = SkipOptionalOnOverrun.Instance;
}
