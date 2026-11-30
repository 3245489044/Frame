#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Composition.PortAssembly;

/// <summary>
/// 载体能力清单（设计 L4 <c>CapabilityManifest</c>）：某个载体声明自己<b>提供</b>哪些端口、<b>需要</b>哪些端口。
/// <para>端口期望集只由这些清单求并集得到；宿主不得再持有端口数量或端口名常量（06 F1 的结构修正）。</para>
/// <para>同一端口允许多个载体声明提供（并集语义）；键只做修剪与去重，不做大小写折叠。</para>
/// </summary>
public sealed class CapabilityManifest
{
    /// <summary>造一条载体能力清单。</summary>
    /// <param name="carrier">载体标识（非空；即声明者身份）。</param>
    /// <param name="provides">该载体声明提供的端口键（可为空集）。</param>
    /// <param name="requires">该载体声明需要的端口键（可为空集）。</param>
    /// <exception cref="ArgumentException">载体为空，或任一端口键为空白。</exception>
    public CapabilityManifest(
        string carrier,
        IEnumerable<string> provides,
        IEnumerable<string>? requires = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(carrier);
        Carrier = carrier;
        Provides = Normalize(provides, nameof(provides));
        Requires = Normalize(requires ?? Array.Empty<string>(), nameof(requires));
    }

    /// <summary>声明者（载体内唯一身份）。</summary>
    public string Carrier { get; }

    /// <summary>声明提供的端口键（Ordinal 升序、去重）。</summary>
    public IReadOnlyList<string> Provides { get; }

    /// <summary>声明需要的端口键（Ordinal 升序、去重）。</summary>
    public IReadOnlyList<string> Requires { get; }

    private static IReadOnlyList<string> Normalize(IEnumerable<string> keys, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(keys, parameterName);
        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("端口键不得为空。", parameterName);
            set.Add(key.Trim());
        }

        return set.ToArray();
    }
}

/// <summary>载体声明口：启动期声明一次，装配期只读声明，运行期不得补声明。</summary>
public interface IPortDeclarationSource
{
    /// <summary>声明本载体提供/需要的端口（单次调用，无副作用）。</summary>
    CapabilityManifest DeclareCapabilities();
}

/// <summary>
/// 组合端口契约（设计 L4 <c>ICompositionPort</c>）：声明能力 + 逐端口装配。
/// <para><see cref="Bind"/> 必须返回结构化报告（含逐端口真因），不得以 <c>void</c> 或 <c>bool</c> 作为出口。</para>
/// </summary>
public interface ICompositionPort : IPortDeclarationSource
{
    /// <summary>装配本次声明的端口，返回逐端口结果（单端口失败不推翻其它端口）。</summary>
    PortRegistrationReport Bind();
}
