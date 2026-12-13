using System;

namespace Share.CircuitFramework.Execution;

/// <summary>
/// 电路执行失败的结构化载体：电路、块与原始异常一次携带。
/// <para>外层 runner 只透传本异常（不逐层拼 message），原始栈由 <see cref="Exception.InnerException"/> 保留。</para>
/// </summary>
public sealed class CircuitFailureException : Exception
{
    public CircuitFailureException(string circuitId, string? blockId, Exception inner)
        : base($"circuit '{circuitId}' block '{blockId}' failed: {inner.GetType().Name}: {inner.Message}", inner)
    {
        CircuitId = circuitId;
        BlockId = blockId;
    }

    /// <summary>失败电路 id。</summary>
    public string CircuitId { get; }

    /// <summary>失败块 id（诊断载荷 <c>BlockDiagnostic.BlockName</c>）。</summary>
    public string? BlockId { get; }
}
