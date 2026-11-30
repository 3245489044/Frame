#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Composition.PortAssembly;

/// <summary>
/// 端口期望集（唯一求值点）：由各载体 <see cref="CapabilityManifest"/> 的并集得到。
/// <para>期望集 ≡ 声明集：宿主不再写 <c>4</c> 或四个端口名，桥增减端口只改声明。</para>
/// <para>需求集 − 期望集 = 声明期缺口（有需求但无任何提供方），由装配事实层记为缺件。</para>
/// </summary>
public sealed class PortExpectation
{
    private PortExpectation(
        IReadOnlyList<string> expected,
        IReadOnlyList<string> required,
        IReadOnlyList<string> unprovided,
        IReadOnlyList<string> carriers)
    {
        Expected = expected;
        Required = required;
        Unprovided = unprovided;
        Carriers = carriers;
    }

    /// <summary>空期望集（无载体声明）。</summary>
    public static PortExpectation Empty { get; } = new(
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>());

    /// <summary>期望装配的端口集（各载体 Provides 的并集；Ordinal 升序）。</summary>
    public IReadOnlyList<string> Expected { get; }

    /// <summary>声明所需端口集（各载体 Requires 的并集；Ordinal 升序）。</summary>
    public IReadOnlyList<string> Required { get; }

    /// <summary>需求 − 期望：声明了需要、但没有任何载体声明提供的端口（声明期缺口）。</summary>
    public IReadOnlyList<string> Unprovided { get; }

    /// <summary>参与声明的载体标识（Ordinal 升序；空集 = 无载体，装配不可判定）。</summary>
    public IReadOnlyList<string> Carriers { get; }

    /// <summary>按声明求期望集（唯一实现；空/空元素声明按无载体处理，不伪造端口）。</summary>
    /// <param name="declarations">各载体能力清单。</param>
    public static PortExpectation FromDeclarations(IEnumerable<CapabilityManifest>? declarations)
    {
        var list = declarations?.ToArray() ?? Array.Empty<CapabilityManifest>();
        if (list.Length == 0)
            return Empty;

        var expected = new HashSet<string>(StringComparer.Ordinal);
        var required = new HashSet<string>(StringComparer.Ordinal);
        var carriers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var declaration in list)
        {
            carriers.Add(declaration.Carrier);
            foreach (var port in declaration.Provides) expected.Add(port);
            foreach (var port in declaration.Requires) required.Add(port);
        }

        var unprovided = required.Where(port => !expected.Contains(port)).ToArray();

        return new PortExpectation(
            Sorted(expected),
            Sorted(required),
            Sorted(unprovided),
            Sorted(carriers));
    }

    /// <summary>是否声明了该端口为应提供。</summary>
    /// <param name="port">端口键。</param>
    public bool Expects(string port)
        => !string.IsNullOrWhiteSpace(port)
           && Expected.Any(value => string.Equals(value, port, StringComparison.Ordinal));

    private static IReadOnlyList<string> Sorted(IEnumerable<string> values)
        => values.OrderBy(static value => value, StringComparer.Ordinal).ToArray();
}
