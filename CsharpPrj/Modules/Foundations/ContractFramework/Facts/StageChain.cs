#nullable enable

using System;
using System.Threading;

namespace ContractFramework.Facts;

/// <summary>阶段身份：名称 + 唯一生产者。事实只能由声明的生产者写入。</summary>
public readonly record struct StageId(string Name, string Producer)
{
    public static StageId Of(string name, string producer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(producer);
        return new StageId(name, producer);
    }
}

/// <summary>
/// 阶段计数：由 <see cref="StageId.Producer"/> 独占写入的单调计数。
/// <para>每个管线阶段各持一本账。不同阶段的计数**不可直接相减或比较**——
/// 它们由不同生产者在不同时刻写入，跨阶段比较正是「合成 8 帧 / 交付 0 帧」假矛盾的来源。</para>
/// </summary>
public sealed class StageCounter
{
    private long _value;

    public StageCounter(StageId stage) => Stage = stage;

    public StageId Stage { get; }

    public long Value => Interlocked.Read(ref _value);

    /// <summary>仅由本阶段生产者调用；调用方身份由约定保证（StageId.Producer）。</summary>
    public long Increment() => Interlocked.Increment(ref _value);

    public void Reset() => Interlocked.Exchange(ref _value, 0);
}

/// <summary>
/// 跨阶段链路结论。**唯一**允许表达「上游有产出、下游没接上」的结构化事实。
/// </summary>
public readonly record struct StageChainState(
    string Chain,
    string State,
    string UpstreamStage,
    long UpstreamCount,
    string DownstreamStage,
    long DownstreamCount,
    string TerminalStage,
    long TerminalCount,
    string? BreakStage,
    string? BreakReason);

/// <summary>阶段链结论的受控词表（禁止各域自造状态串）。</summary>
public static class StageChainStates
{
    public const string NotStarted = "not-started";
    public const string DownstreamNotEntered = "downstream-not-entered";
    public const string DownstreamEnteredNotTerminal = "downstream-entered-not-terminal";
    public const string Linked = "linked";
}

/// <summary>
/// 阶段链求值器：把「多本独立账」投影为**一条可判定链路**，而不是把计数并列摆放。
/// <para>设计约束：<list type="bullet">
/// <item>上游计数 &gt; 0 且下游计数 == 0 ⇒ <see cref="StageChainStates.DownstreamNotEntered"/>，
/// 明确断在下游入口，绝不表述成「下游做了但失败」。</item>
/// <item>下游计数 &gt; 0 但终态计数 == 0 ⇒ <see cref="StageChainStates.DownstreamEnteredNotTerminal"/>，
/// 明确断在下游出口。</item>
/// <item>只有终态计数 &gt; 0 才是 <see cref="StageChainStates.Linked"/>。</item>
/// </list></para>
/// </summary>
public static class StageChain
{
    /// <summary>
    /// 三段链求值：upstream → downstream → terminal。每段计数必须来自各自的 StageCounter。
    /// </summary>
    public static StageChainState Evaluate(
        string chain,
        StageCounter upstream,
        StageCounter downstream,
        StageCounter terminal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chain);
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(downstream);
        ArgumentNullException.ThrowIfNull(terminal);

        var up = upstream.Value;
        var down = downstream.Value;
        var term = terminal.Value;

        if (up == 0)
        {
            return new StageChainState(
                chain, StageChainStates.NotStarted,
                upstream.Stage.Name, up, downstream.Stage.Name, down, terminal.Stage.Name, term,
                upstream.Stage.Name, "上游阶段尚无产出");
        }

        if (down == 0)
        {
            return new StageChainState(
                chain, StageChainStates.DownstreamNotEntered,
                upstream.Stage.Name, up, downstream.Stage.Name, down, terminal.Stage.Name, term,
                downstream.Stage.Name, "上游有产出，但下游入口从未进入（不是下游执行失败）");
        }

        if (term == 0)
        {
            return new StageChainState(
                chain, StageChainStates.DownstreamEnteredNotTerminal,
                upstream.Stage.Name, up, downstream.Stage.Name, down, terminal.Stage.Name, term,
                terminal.Stage.Name, "下游已执行，但终态从未达成");
        }

        return new StageChainState(
            chain, StageChainStates.Linked,
            upstream.Stage.Name, up, downstream.Stage.Name, down, terminal.Stage.Name, term,
            null, null);
    }

    /// <summary>三段链求值（计数为投影值时使用，例如从既有计数器只读投影的场景）。</summary>
    public static StageChainState Evaluate(
        string chain,
        StageId upstream, long upstreamCount,
        StageId downstream, long downstreamCount,
        StageId terminal, long terminalCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chain);

        if (upstreamCount == 0)
        {
            return new StageChainState(
                chain, StageChainStates.NotStarted,
                upstream.Name, upstreamCount, downstream.Name, downstreamCount, terminal.Name, terminalCount,
                upstream.Name, "上游阶段尚无产出");
        }

        if (downstreamCount == 0)
        {
            return new StageChainState(
                chain, StageChainStates.DownstreamNotEntered,
                upstream.Name, upstreamCount, downstream.Name, downstreamCount, terminal.Name, terminalCount,
                downstream.Name, "上游有产出，但下游入口从未进入（不是下游执行失败）");
        }

        if (terminalCount == 0)
        {
            return new StageChainState(
                chain, StageChainStates.DownstreamEnteredNotTerminal,
                upstream.Name, upstreamCount, downstream.Name, downstreamCount, terminal.Name, terminalCount,
                terminal.Name, "下游已执行，但终态从未达成");
        }

        return new StageChainState(
            chain, StageChainStates.Linked,
            upstream.Name, upstreamCount, downstream.Name, downstreamCount, terminal.Name, terminalCount,
            null, null);
    }

    /// <summary>两段链求值（无独立终态计数，下游被进入即视为终态）。</summary>
    public static StageChainState Evaluate(string chain, StageCounter upstream, StageCounter downstream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chain);
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(downstream);

        var up = upstream.Value;
        var down = downstream.Value;

        if (up == 0)
        {
            return new StageChainState(
                chain, StageChainStates.NotStarted,
                upstream.Stage.Name, up, downstream.Stage.Name, down, downstream.Stage.Name, down,
                upstream.Stage.Name, "上游阶段尚无产出");
        }

        if (down == 0)
        {
            return new StageChainState(
                chain, StageChainStates.DownstreamNotEntered,
                upstream.Stage.Name, up, downstream.Stage.Name, down, downstream.Stage.Name, down,
                downstream.Stage.Name, "上游有产出，但下游入口从未进入");
        }

        return new StageChainState(
            chain, StageChainStates.Linked,
            upstream.Stage.Name, up, downstream.Stage.Name, down, downstream.Stage.Name, down,
            null, null);
    }

    /// <summary>链路是否真正贯通。只有 <see cref="StageChainStates.Linked"/> 为真。</summary>
    public static bool IsLinked(StageChainState state)
        => string.Equals(state.State, StageChainStates.Linked, StringComparison.Ordinal);
}
