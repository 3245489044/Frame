#nullable enable

namespace Modules.Frameworks.Frame;

/// <summary>
/// 一次出口的裁决结果（账本侧唯一写者 = <see cref="FrameLedger"/>）：枚举值只增。
/// <para><see cref="Unrecorded"/> 保留给「已合成但未记裁决」的遗留调用方：
/// 缺口必须可计数，否则不记裁决会变成零成本的隐形放行。</para>
/// </summary>
public enum OutletVerdict
{
    /// <summary>已合成但未记录裁决（默认值；必须可计数，禁按 0 吞掉）。</summary>
    Unrecorded = 0,

    /// <summary>已落定。</summary>
    Committed = 1,

    /// <summary>输入等价，去重未落定。</summary>
    Duplicate = 2,

    /// <summary>非法被拒。</summary>
    Rejected = 3,

    /// <summary>降级落定。</summary>
    Degraded = 4,

    /// <summary>失败（必须可计数，禁静默）。</summary>
    Failed = 5,
}
