using System;
using System.Collections.Generic;

namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 身份词表端口：判定 <c>kind</c> 是否属于已声明词表（**拒绝内建词表**，防词表双源）。
/// <para>唯一真源 = 声明面（<c>Config\nodes\reference.ushar</c> 的 <c>[Node]</c> 词表），由 Agent 侧实现注入。</para>
/// </summary>
public interface IReferenceVocabulary
{
    /// <summary>已声明的 kind 集合（按声明序；空 = 词表未装载，调用方须显式失败）。</summary>
    IReadOnlyList<string> Kinds { get; }

    /// <summary>该 kind 是否已声明（大小写不敏感）。</summary>
    bool IsDeclared(string kind);
}

/// <summary>
/// 空词表实现（仅在「词表未装载」的显式降级路径使用；判定恒 false，不得当作通过）。
/// </summary>
public sealed class EmptyReferenceVocabulary : IReferenceVocabulary
{
    /// <summary>单例。</summary>
    public static readonly EmptyReferenceVocabulary Instance = new();

    /// <inheritdoc />
    public IReadOnlyList<string> Kinds => Array.Empty<string>();

    /// <inheritdoc />
    public bool IsDeclared(string kind) => false;
}
