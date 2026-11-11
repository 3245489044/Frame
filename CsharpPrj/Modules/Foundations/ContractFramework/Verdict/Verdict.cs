namespace ContractFramework.Verdict;

using System.Collections.Generic;
using ContractFramework.Codes;
using ContractFramework.Diagnostics;

/// <summary>
/// 闭合判定（唯一形状）：状态 + 受控原因码 + 可选细节。
/// <para>为什么需要（不是泛型装饰）：面匹配、槽解析、通道检查各自定义枚举，但「能表示」与
/// 「能作为出口」之间一直缺口——调用方既可能在成功态携带错误原因，也可能把未登记原因写进日志。
/// 本类型的 <see cref="ReasonCode"/> 由 <see cref="CodeSet"/> 校验，<see cref="ToDiagnostic"/> 是唯一投影，
/// 于是「有状态但无原因」在类型上仍可表示，「原因未登记」则不可表示。</para>
/// <para>域分离：各域的状态枚举由域自己声明（面 = Exact/Larger/Smaller；槽 = Resolved/Missing/Undeclared），
/// 本框架只统一结构，不合并语义（不同状态轴不可同型复用）。</para>
/// </summary>
/// <typeparam name="TState">域内闭合状态枚举。</typeparam>
public readonly record struct Verdict<TState>
    where TState : struct, Enum
{
    /// <param name="state">域内状态（闭合枚举）。</param>
    /// <param name="reasonCode">受控原因码（空 ⇒ 无原因，见 <see cref="Verdict.Of{TState}"/>）。</param>
    /// <param name="detail">结构化细节（键序固定；可为 null）。</param>
    public Verdict(TState state, string? reasonCode = null, string? detail = null)
    {
        State = state;
        ReasonCode = reasonCode ?? string.Empty;
        Detail = detail;
    }

    /// <summary>域内状态。</summary>
    public TState State { get; }

    /// <summary>受控原因码（空串 = 该状态不携带原因）。</summary>
    public string ReasonCode { get; }

    /// <summary>结构化细节。</summary>
    public string? Detail { get; }

    /// <summary>状态是否等于给定值（避免调用方各处写 <c>EqualityComparer</c>）。</summary>
    /// <param name="state">待比较状态。</param>
    public bool Is(TState state) => EqualityComparer<TState>.Default.Equals(State, state);

    /// <summary>唯一投影：判定 → 诊断条目（<c>code:key[:detail]</c>）。</summary>
    /// <param name="key">主体键（卡键/槽名/控件名）。</param>
    public DiagnosticItem ToDiagnostic(string key) => new(ReasonCode, key, Detail);
}

/// <summary>判定构造入口（受控码校验只在此发生）。</summary>
public static class Verdict
{
    /// <summary>构造判定；提供 <paramref name="codes"/> 时原因码必须已登记（未登记 ⇒ 抛）。</summary>
    /// <param name="state">域内状态。</param>
    /// <param name="reasonCode">原因码（可空）。</param>
    /// <param name="codes">受控码集（可空 = 不校验，仅用于尚无码表的域）。</param>
    /// <param name="detail">结构化细节。</param>
    /// <typeparam name="TState">域内闭合状态枚举。</typeparam>
    public static Verdict<TState> Of<TState>(
        TState state, string? reasonCode = null, CodeSet? codes = null, string? detail = null)
        where TState : struct, Enum
        => new(state, codes is null || string.IsNullOrEmpty(reasonCode) ? reasonCode : codes.Require(reasonCode), detail);
}
