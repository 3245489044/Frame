using System;
using System.Threading;
using Modules.Threading.Settlement;

namespace Modules.Threading;

/// <summary>
/// 终态写入的**唯一守卫**：弃置/取消/超时之后，一律不允许再写「成功」终态；失败终态至多写一次。
/// <para>反例（修复前）：命令/加载在等待被弃置后仍执行成功写回，命中已失效实体
/// （实测 <c>Entity(51:0)</c> ⇒ <c>UnobservedTaskException</c>）。</para>
/// <para>与 <see cref="Settlement.ICallLease"/> 的分工：租约管**调用登记面**（在飞/结算/抛弃），
/// 本类只回答「这一次等待的结论是否还允许落终态」——不持有调用账本，不做排空。</para>
/// </summary>
public sealed class UiSettlement
{
    private int _written;

    /// <summary>是否允许写「成功」终态（默认允许；<see cref="Seal"/> 后按结局收紧）。</summary>
    public bool AllowsSuccess { get; private set; } = true;

    /// <summary>结局已落定。</summary>
    public bool IsSealed { get; private set; }

    /// <summary>是否已写过终态（恰一次纪律）。</summary>
    public bool HasWritten => Volatile.Read(ref _written) != 0;

    /// <summary>按结局封口：只有真完成允许写成功；弃置/取消/超时/故障一律禁止写成功。</summary>
    public void Seal(CallOutcomeKind outcome)
    {
        IsSealed = true;
        AllowsSuccess = OutcomeMapping.AllowsSuccessWrite(outcome);
    }

    /// <summary>无条件禁止写成功（弃置后无终态归属时的显式出口）。</summary>
    public void SealFailure()
    {
        IsSealed = true;
        AllowsSuccess = false;
    }

    /// <summary>尝试写入（至多一次；失败终态也走这里）。已写过 ⇒ false（不执行）。</summary>
    public bool TryWrite(Action write)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (Interlocked.Exchange(ref _written, 1) != 0) return false;
        write();
        return true;
    }

    /// <summary>尝试写入「成功」终态：必须允许成功且未写过，否则 false（不执行）。</summary>
    public bool TryWriteSuccess(Action write)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (!AllowsSuccess) return false;
        return TryWrite(write);
    }
}

