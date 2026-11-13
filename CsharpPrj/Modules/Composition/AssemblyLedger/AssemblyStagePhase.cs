#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Composition.Assembly;

/// <summary>
/// 启动步骤的阶段带（固定全序）—— 取代裸 <c>int Priority</c>。
/// <para>与 <c>Share.Composition.AssemblyFramework.AssemblyPhase</c>（组合根相位 Boot/Bind/Assemble/Publish）
/// 是两个不同的轴：那个答「整个组合根走到哪一步」，本枚举答「启动后置步骤按哪个带排队」。</para>
/// <para>阶段集合封闭：新增/调整阶段只能改本枚举（唯一声明面），调用方不得再写字面量。</para>
/// <para>阶段内先后只由登记序决定；本枚举不表达任何「同阶段并列」的隐式语义。</para>
/// </summary>
public enum AssemblyStagePhase
{
    /// <summary>部署契约校验与桥端口装配（旧 <c>Priority=0</c>）。</summary>
    Deployment = 0,

    /// <summary>
    /// 注册类步骤：状态存储 + 执行图/hub 注册（旧 <c>Priority=1</c> 的混合带）。
    /// <para>该带在旧契约里同时容纳「存储」与「执行图」，故不拆分——拆分即改变既有跨带顺序。</para>
    /// </summary>
    Registration = 10,

    /// <summary>配置装载端口（旧 <c>Priority=2</c>）。</summary>
    Configuration = 20,

    /// <summary>输出通道清理（旧 <c>Priority=3</c>）。</summary>
    Output = 30,

    /// <summary>日志文本端口（旧 <c>Priority=4</c>）。</summary>
    Logging = 40,
}

/// <summary>
/// 旧 <c>int Priority</c> → <see cref="AssemblyStagePhase"/> 的唯一映射表（兼容期专用）。
/// <para>映射是满射而非猜测：每个旧优先级恰好落到一个阶段，跨优先级的分组顺序因此保持不变。</para>
/// </summary>
public static class AssemblyStagePhaseContract
{
    /// <summary>兼容期可接受的旧优先级上界（含）。</summary>
    public const int LegacyPriorityMax = 4;

    /// <summary>兼容映射表覆盖的旧优先级全集（升序）。</summary>
    public static IReadOnlyList<int> LegacyPriorities { get; } = new[] { 0, 1, 2, 3, 4 };

    /// <summary>旧优先级 → 阶段；超表即抛（不做「猜一个阶段」的静默兜底）。</summary>
    public static AssemblyStagePhase FromLegacyPriority(int priority)
        => TryFromLegacyPriority(priority, out var phase)
            ? phase
            : throw new ArgumentOutOfRangeException(
                nameof(priority),
                priority,
                $"旧 Priority 超出兼容映射表（0..{LegacyPriorityMax}）；新调用方请直接使用 {nameof(AssemblyStagePhase)}。");

    public static bool TryFromLegacyPriority(int priority, out AssemblyStagePhase phase)
    {
        switch (priority)
        {
            case 0:
                phase = AssemblyStagePhase.Deployment;
                return true;
            case 1:
                phase = AssemblyStagePhase.Registration;
                return true;
            case 2:
                phase = AssemblyStagePhase.Configuration;
                return true;
            case 3:
                phase = AssemblyStagePhase.Output;
                return true;
            case 4:
                phase = AssemblyStagePhase.Logging;
                return true;
            default:
                phase = default;
                return false;
        }
    }
}
