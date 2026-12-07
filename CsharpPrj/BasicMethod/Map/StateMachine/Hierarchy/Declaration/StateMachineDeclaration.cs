using System;
using System.Collections.Generic;

namespace Modules.StateMachine.Hierarchy.Declaration
{
    /// <summary>
    /// 一条状态机迁移声明（类型级事实：<c>From --Event--> To</c> + 可选步骤/守卫）。
    /// <para>不含实例值；实例只存在于 <see cref="StateSnapshot"/>。</para>
    /// </summary>
    public sealed record StateMachineTransitionDeclaration(
        string From,
        string Event,
        string To,
        string? Step = null,
        string? Guard = null,
        int Priority = 0,
        bool Internal = false);

    /// <summary>
    /// 类型级状态机定义（数据）。一种聚合恰一份；定义不随实例增长，且禁止承载实例字段
    /// （<c>CurrentState / TaskKey / CompletedSteps</c> 等一律不进定义）。
    /// <para>
    /// 数据来源由宿主决定（Usharp <c>[Machine]</c> 声明 → manifest.machines → 本模型），
    /// 编译产物 = 既有 <see cref="StateMachineDefinition"/>（运行期唯一查表裁决点）。
    /// </para>
    /// </summary>
    public sealed record StateMachineDeclaration(
        string Id,
        int Version,
        string Initial,
        IReadOnlyList<string> States,
        IReadOnlyList<string> Terminal,
        IReadOnlyList<StateMachineTransitionDeclaration> Transitions)
    {
        /// <summary>迁移在定义中的唯一键（<c>From|Event</c>；唯一性由校验器判定）。</summary>
        public static string KeyOf(string from, string @event) => (from ?? string.Empty) + "|" + (@event ?? string.Empty);
    }
}
