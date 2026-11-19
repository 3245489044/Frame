#nullable enable

using System;

namespace ContractFramework.Facts;

/// <summary>消费前处置决策：生产端只写事实，消费端按策略决定是否使用。</summary>
public enum DispatchDecision
{
    /// <summary>原值可用。</summary>
    Allow = 0,
    /// <summary>原值不可用且无替代：本次不推送。</summary>
    Reject = 1,
    /// <summary>原值不可用，改用显式回退值。</summary>
    Fallback = 2,
}

/// <summary>一次处置结论。Reason 必须说明依据的事实，不得为空。</summary>
public readonly record struct DispatchVerdict<T>(DispatchDecision Decision, T Value, string Reason)
{
    /// <summary>是否应当执行推送。</summary>
    public bool ShouldDispatch => Decision != DispatchDecision.Reject;
}

/// <summary>
/// 消费前策略门：把「事实计算」与「事实使用」分离。
/// <para>为什么需要：锚点投影 <c>SurfaceLightCarrierProjection.Project</c> 的「只算不夹取」是
/// 有测试保护的有意设计，不应改动；缺陷在于消费端仍把越界值推到页面并记 <c>landed=true</c>。
/// 本门在消费前介入，由策略决定 Reject / Fallback / Allow，生产端保持纯函数。</para>
/// </summary>
public static class DispatchGate
{
    /// <summary>
    /// 边界事实的门控。<paramref name="inside"/> 由生产端给出，本门不重算几何。
    /// </summary>
    /// <param name="proposed">生产端给出的候选值。</param>
    /// <param name="inside">候选值是否落在有效边界内。</param>
    /// <param name="fallback">可选的回退值工厂（null = 无回退，越界即 Reject）。</param>
    /// <param name="allowOutOfBounds">是否允许越界值原样通过（默认 false）。</param>
    public static DispatchVerdict<T> GuardBoundary<T>(
        T proposed,
        bool inside,
        Func<T>? fallback = null,
        bool allowOutOfBounds = false)
    {
        if (inside)
        {
            return new DispatchVerdict<T>(DispatchDecision.Allow, proposed, "边界内：按生产端事实推送");
        }

        if (allowOutOfBounds)
        {
            return new DispatchVerdict<T>(DispatchDecision.Allow, proposed, "边界外，但策略显式允许原样推送");
        }

        if (fallback is not null)
        {
            return new DispatchVerdict<T>(DispatchDecision.Fallback, fallback(), "边界外：改用显式回退值");
        }

        return new DispatchVerdict<T>(DispatchDecision.Reject, proposed, "边界外且无回退：本次不推送");
    }
}
