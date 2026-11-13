using System;
using System.Collections.Generic;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// 结算完成**告知端口**（宿主终态语义的唯一接缝）——框架只回答「这些轮的调用已结算（含被抛弃者）」，
/// **不认识**任何产品的状态机/终态词表；是否推进状态、是否告警、是否落账由实现方决定。
/// <para>
/// 纪律：① <see cref="RunCallSettlementGate"/> 构造期**必填**（null ⇒ 显式失败），未接端口不得静默跳过；
/// ② 只在 <see cref="RunCallSettlementGate.SettleAllAsync"/>（作用域兜底结算）后调用一次，参数是该次全部轮报告；
/// ③ 实现方负责「无终态语义 ⇒ 显式声明 <see cref="IsAttached"/> = false」而不是假装已告知。
/// </para>
/// </summary>
public interface ICallSettlementObserver
{
    /// <summary>是否真正接入了告知目标（false ⇒ 闸门在存在结算事实时发「未接端口」诊断，可见化缺口）。</summary>
    bool IsAttached { get; }

    /// <summary>作用域兜底结算完成（参数 = 本次全部轮的结算报告，可能为空列表）。</summary>
    void OnSettled(IReadOnlyList<CallSettlement> settlements);
}

/// <summary>
/// 显式「无告知目标」实现——用于没有任何终态语义需要告知的宿主提交。
/// <para>它不是「静默跳过」：<see cref="IsAttached"/> = false，闸门据此在存在结算事实时发
/// <c>call-settlement.observer-unattached</c> 诊断（装配缺口 / 语义缺口都可查）。</para>
/// </summary>
public sealed class NullCallSettlementObserver : ICallSettlementObserver
{
    /// <summary>单例。</summary>
    public static NullCallSettlementObserver Instance { get; } = new();

    private NullCallSettlementObserver()
    {
    }

    /// <inheritdoc />
    public bool IsAttached => false;

    /// <inheritdoc />
    public void OnSettled(IReadOnlyList<CallSettlement> settlements)
    {
    }
}
