#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Modules.Composition.PortAssembly;

/// <summary>逐端口装配状态（三态；降级与成功必须可分，绑定与失败必须可分）。</summary>
public enum PortBindState
{
    /// <summary>已绑定且可路由。</summary>
    Bound = 0,

    /// <summary>已绑定但降级（回退实现/能力未全量；原因必须可读）。</summary>
    Degraded = 1,

    /// <summary>未绑定。</summary>
    Unbound = 2,
}

/// <summary>单个端口的装配结果（结构事实：端口键 + 状态 + 真因；真因不得在宿主边界丢弃）。</summary>
public sealed class PortBindingOutcome
{
    /// <summary>造一条逐端口结果。</summary>
    /// <param name="port">端口键（非空）。</param>
    /// <param name="state">装配状态。</param>
    /// <param name="reasonCode">降级/失败原因码（成功时为空）。</param>
    /// <param name="detail">细节（可空）。</param>
    public PortBindingOutcome(string port, PortBindState state, string? reasonCode = null, string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(port))
            throw new ArgumentException("端口键不得为空。", nameof(port));
        if (state != PortBindState.Bound && string.IsNullOrWhiteSpace(reasonCode))
            throw new ArgumentException("降级/失败必须携带原因码。", nameof(reasonCode));

        Port = port.Trim();
        State = state;
        ReasonCode = string.IsNullOrWhiteSpace(reasonCode) ? null : reasonCode.Trim();
        Detail = detail;
    }

    /// <summary>端口键。</summary>
    public string Port { get; }

    /// <summary>装配状态。</summary>
    public PortBindState State { get; }

    /// <summary>降级/失败原因码（成功时为 null）。</summary>
    public string? ReasonCode { get; }

    /// <summary>细节（可空）。</summary>
    public string? Detail { get; }

    /// <summary>是否已绑定（降级仍算已绑定）。</summary>
    public bool IsBound => State != PortBindState.Unbound;

    /// <summary>造一条成功结果。</summary>
    /// <param name="port">端口键。</param>
    public static PortBindingOutcome Bound(string port) => new(port, PortBindState.Bound);

    /// <summary>造一条降级结果。</summary>
    /// <param name="port">端口键。</param>
    /// <param name="reasonCode">受控原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public static PortBindingOutcome Degraded(string port, string reasonCode, string? detail = null)
        => new(port, PortBindState.Degraded, reasonCode, detail);

    /// <summary>造一条未绑定结果。</summary>
    /// <param name="port">端口键。</param>
    /// <param name="reasonCode">受控原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public static PortBindingOutcome Unbound(string port, string reasonCode, string? detail = null)
        => new(port, PortBindState.Unbound, reasonCode, detail);
}

/// <summary>
/// 端口装配报告（唯一结构化出口）：逐端口结果 + 摘要 + 首个真因。
/// <para>宿主入口不得再把报告丢弃（06 F2）：钩子路径与插件路径读同一份 <see cref="Summary"/> / <see cref="FirstError"/>。</para>
/// </summary>
public sealed class PortRegistrationReport
{
    /// <summary>空报告（未装配任何端口）。</summary>
    public static PortRegistrationReport Empty { get; } = new(Array.Empty<PortBindingOutcome>());

    /// <summary>按逐端口结果构造（端口键唯一；重复即编程错误）。</summary>
    /// <param name="outcomes">逐端口结果。</param>
    public PortRegistrationReport(IEnumerable<PortBindingOutcome>? outcomes)
    {
        var list = outcomes?.ToArray() ?? Array.Empty<PortBindingOutcome>();

        var ports = new HashSet<string>(StringComparer.Ordinal);
        foreach (var outcome in list)
        {
            if (!ports.Add(outcome.Port))
                throw new InvalidOperationException($"重复的端口装配结果 '{outcome.Port}'。");
        }

        Outcomes = list.OrderBy(static outcome => outcome.Port, StringComparer.Ordinal).ToArray();
    }

    /// <summary>逐端口结果（端口键 Ordinal 升序）。</summary>
    public IReadOnlyList<PortBindingOutcome> Outcomes { get; }

    /// <summary>全部端口都已绑定（降级不算全绿）。</summary>
    public bool AllBound => Outcomes.Count > 0 && Outcomes.All(static outcome => outcome.State == PortBindState.Bound);

    /// <summary>已绑定端口数（含降级）。</summary>
    public int BoundCount => Outcomes.Count(static outcome => outcome.IsBound);

    /// <summary>降级端口数。</summary>
    public int DegradedCount => Outcomes.Count(static outcome => outcome.State == PortBindState.Degraded);

    /// <summary>未绑定端口数。</summary>
    public int UnboundCount => Outcomes.Count(static outcome => outcome.State == PortBindState.Unbound);

    /// <summary>首个非成功结果（先未绑定、后降级；无则 null）。</summary>
    public PortBindingOutcome? FirstFailure
        => Outcomes.FirstOrDefault(static outcome => outcome.State == PortBindState.Unbound)
           ?? Outcomes.FirstOrDefault(static outcome => outcome.State == PortBindState.Degraded);

    /// <summary>首个真因（无失败 ⇒ null；细节优先，其次原因码）。</summary>
    public string? FirstError => FirstFailure is { } failure
        ? failure.Detail ?? failure.ReasonCode
        : null;

    /// <summary>逐端口摘要（唯一渲染口径；禁调用方各自拼文案）。</summary>
    public string Summary
    {
        get
        {
            if (Outcomes.Count == 0) return "ports=none";
            var builder = new StringBuilder();
            foreach (var outcome in Outcomes)
            {
                if (builder.Length > 0) builder.Append(", ");
                builder.Append(outcome.Port).Append('=').Append(StateText(outcome.State));
            }

            return builder.ToString();
        }
    }

    private static string StateText(PortBindState state) => state switch
    {
        PortBindState.Bound => "ok",
        PortBindState.Degraded => "degraded",
        _ => "fail",
    };
}

/// <summary>端口装配口：执行绑定并返回结构化报告（禁止 <c>void</c> 出口）。</summary>
public interface IPortBinder
{
    /// <summary>执行本次端口装配。</summary>
    PortRegistrationReport Bind();
}
