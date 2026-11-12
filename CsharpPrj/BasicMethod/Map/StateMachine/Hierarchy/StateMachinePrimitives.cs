using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>
    /// 层级状态标识。状态名使用 "/" 表达层级路径（如 running/round/acting）。
    /// MachineId 用于跨子机隔离，不参与路径匹配。
    /// </summary>
    public readonly record struct StateId(string MachineId, string Name)
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Name);

        /// <summary>路径末段（叶子名）。</summary>
        public string LeafName
        {
            get
            {
                if (string.IsNullOrEmpty(Name)) return string.Empty;
                var i = Name.LastIndexOf('/');
                return i < 0 ? Name : Name[(i + 1)..];
            }
        }

        /// <summary>父状态（按 "/" 路径推导；顶层返回 null）。</summary>
        public StateId? Parent
        {
            get
            {
                if (string.IsNullOrEmpty(Name)) return null;
                var i = Name.LastIndexOf('/');
                return i <= 0 ? null : new StateId(MachineId, Name[..i]);
            }
        }

        /// <summary>本状态是否为 ancestor 自身或其后代（复合态匹配用）。</summary>
        public bool IsSelfOrDescendantOf(StateId ancestor)
            => string.Equals(Name, ancestor.Name, StringComparison.Ordinal)
               || Name.StartsWith(ancestor.Name + "/", StringComparison.Ordinal);

        public static StateId Parse(string text, string? machineId = null)
        {
            var t = (text ?? string.Empty).Trim();
            var i = t.IndexOf(':');
            return i > 0
                ? new StateId(t[..i], t[(i + 1)..])
                : new StateId(machineId ?? string.Empty, t);
        }

        public override string ToString()
            => string.IsNullOrEmpty(MachineId) ? Name : MachineId + ":" + Name;
    }

    /// <summary>复合态历史模式。</summary>
    public enum HistoryMode
    {
        None,
        Shallow,
        Deep,
    }

    /// <summary>外部事件（唯一入口形态）。</summary>
    public sealed record StateEvent(string Trigger, object? Payload = null, string? TargetRegion = null)
    {
        public static StateEvent Of(string trigger, string? targetRegion = null, object? payload = null)
            => new(trigger, payload, targetRegion);
    }

    /// <summary>转移上下文（守卫/动作只读快照，不得改状态）。</summary>
    public sealed record TransitionContext(
        StateId From,
        StateId To,
        StateEvent Event,
        StateSnapshot Snapshot);

    /// <summary>正交区域声明。</summary>
    public sealed record RegionDefinition(
        string Id,
        StateMachineDefinition Definition,
        bool Dynamic = false,
        bool CompletionSignalsParent = false);

    /// <summary>状态节点。</summary>
    public sealed record StateNode(
        StateId Id,
        StateId? Parent = null,
        bool IsComposite = false,
        StateId? InitialChild = null,
        HistoryMode History = HistoryMode.None,
        bool IsTerminal = false,
        IReadOnlyList<RegionDefinition>? Regions = null,
        Func<TransitionContext, CancellationToken, ValueTask>? OnEntry = null,
        Func<TransitionContext, CancellationToken, ValueTask>? OnExit = null,
        int DeclarationIndex = 0);

    /// <summary>转移声明。From 为复合态时匹配其任意后代。</summary>
    public sealed record TransitionDefinition(
        StateId From,
        string Trigger,
        StateId To,
        Func<TransitionContext, bool>? Guard = null,
        Func<TransitionContext, CancellationToken, ValueTask>? Action = null,
        int Priority = 0,
        bool Internal = false,
        string? TargetRegion = null,
        int DeclarationIndex = 0);
}
