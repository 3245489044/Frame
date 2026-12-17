using System.Collections.Generic;

namespace Modules.Frameworks.Terms;

/// <summary>
/// 一条词：<see cref="Id"/> 是代码侧名字，<see cref="Value"/> 是线上值。
/// <see cref="CrossRefs"/> 承载「同值异义」的另一侧 id（正交事实分别登记、不得合并）。
/// </summary>
public sealed record Term(
    string Id,
    string Value,
    string? Note = null,
    IReadOnlyList<string>? CrossRefs = null);

/// <summary>
/// 一个词域：域名是单源键（如 <c>agent.tool.fault</c>），域内 id 必须唯一。
/// <see cref="CaseSensitive"/> 只影响按值查找（id 恒按 Ordinal 比较）。
/// </summary>
public sealed record TermDomain(
    string Name,
    IReadOnlyList<Term> Terms,
    bool CaseSensitive = true);
