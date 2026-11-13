#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Composition.Assembly;

/// <summary>端口实例的唯一来源（二选一）：一个端口键只允许一个来源，禁止「先查 A 再查 B」。</summary>
public enum PortSource
{
    /// <summary>DI 容器（容器不可变，来源由服务注册决定）。</summary>
    Container,

    /// <summary>进程级静态回退表。</summary>
    StaticFallback,
}

/// <summary>一条端口声明：键 + 契约类型 + 唯一来源 + 归属（归属用于诊断与精确回收）。</summary>
public sealed record PortDeclaration(string Key, Type ContractType, PortSource Source, string Owner);

/// <summary>
/// 端口判定结果 —— **「端口存在」的唯一表示**。
/// <para><see cref="Resolvable"/> 即唯一的「存在」判据；<see cref="ShadowedByOtherSource"/> 是双来源信号
/// （另一种来源也有实例 ⇒ 其中一份必然不可达）。</para>
/// </summary>
public readonly record struct PortProbeResult(
    bool Declared,
    PortSource? Source,
    bool Resolvable,
    bool ShadowedByOtherSource,
    string Diagnosis);

/// <summary>声明冲突：同一端口键被第二个来源/契约类型/归属声明。</summary>
public sealed record PortDeclarationConflict(
    string Key,
    PortDeclaration Existing,
    PortDeclaration Incoming,
    string Reason);

/// <summary>端口登记表的一致性失败（装配期可判定的失败出口）。</summary>
public sealed class PortLedgerViolationException : InvalidOperationException
{
    public PortLedgerViolationException(IReadOnlyList<string> violations)
        : base("端口登记表不一致：" + string.Join(" | ", violations))
        => Violations = violations;

    /// <summary>逐条结构事实（可复算；不含执行者叙述）。</summary>
    public IReadOnlyList<string> Violations { get; }
}

/// <summary>
/// 端口登记表 —— 端口「谁声明、从哪个来源解析、是否存在」的唯一裁决面。
/// <para>
/// 存在理由：旧实现有四条互不感知的写路径（编排阶段 / hook / DI 容器 / 扩展层反射）与二段式读取
/// （先查 DI 再查回退表），于是「已注册」有两层语义，回退表里的实例可能永不可达。
/// </para>
/// <para>
/// 本类不持有实例，只持有<b>声明</b>；实例仍由两个既有承载（容器 / 静态回退表）提供，经构造注入的
/// 探针读取。因此不会产生第二份端口存储；单一性体现在「来源裁决」与「存在判据」各恰一个出口。
/// </para>
/// </summary>
public sealed class PortLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<string, PortDeclaration> _declarations = new(StringComparer.Ordinal);
    private readonly List<PortDeclarationConflict> _conflicts = new();
    private readonly Func<Type, object?> _containerLookup;
    private readonly Func<Type, object?> _staticFallbackLookup;

    /// <param name="containerLookup">容器解析探针（等价 <c>IServiceProvider.GetService(Type)</c>；无实例返回 null）。</param>
    /// <param name="staticFallbackLookup">静态回退表探针（**只读回退表**，不得再链到容器，否则仍是最初的二段式）。</param>
    public PortLedger(Func<Type, object?> containerLookup, Func<Type, object?> staticFallbackLookup)
    {
        _containerLookup = containerLookup ?? throw new ArgumentNullException(nameof(containerLookup));
        _staticFallbackLookup = staticFallbackLookup ?? throw new ArgumentNullException(nameof(staticFallbackLookup));
    }

    /// <summary>
    /// 声明一个端口键的来源。
    /// <para>同键同（来源 + 契约类型 + 归属）重复声明是幂等的；任一项不同即记冲突并立即抛错。</para>
    /// </summary>
    /// <exception cref="InvalidOperationException">同一端口键出现第二种来源/契约类型/归属。</exception>
    public void Declare(string key, Type contractType, PortSource source, string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(contractType);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);

        var incoming = new PortDeclaration(key, contractType, source, owner);

        lock (_gate)
        {
            if (!_declarations.TryGetValue(key, out var existing))
            {
                _declarations.Add(key, incoming);
                return;
            }

            if (existing.Source == source
                && existing.ContractType == contractType
                && string.Equals(existing.Owner, owner, StringComparison.Ordinal))
            {
                return;
            }

            var reason = existing.Source != source
                ? $"来源冲突：已声明 {existing.Source}（owner={existing.Owner}），又声明 {source}（owner={owner}）"
                : existing.ContractType != contractType
                    ? $"契约类型冲突：已声明 {existing.ContractType.FullName}，又声明 {contractType.FullName}"
                    : $"归属冲突：已声明 owner={existing.Owner}，又声明 owner={owner}";

            _conflicts.Add(new PortDeclarationConflict(key, existing, incoming, reason));
            throw new InvalidOperationException($"端口 '{key}' 重复声明（{reason}）。");
        }
    }

    /// <summary>按声明来源解析；未声明返回 null（**不**回退到另一来源）。</summary>
    public object? Resolve(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        PortDeclaration? declaration = null;
        lock (_gate)
        {
            if (_declarations.TryGetValue(key, out var found))
                declaration = found;
        }

        return declaration is null ? null : Lookup(declaration.Source, declaration.ContractType);
    }

    /// <summary>按声明来源解析并做类型检查；未声明或类型不符返回 null。</summary>
    public T? Resolve<T>(string key) where T : class => Resolve(key) as T;

    /// <summary>
    /// 唯一判定出口：一次给出「是否声明 / 唯一来源 / 是否可解析 / 是否双来源」。
    /// <para>其余「存在」表示（布尔、owner 清单、摘要字符串）都是本方法结果的投影。</para>
    /// </summary>
    public PortProbeResult Probe(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        PortDeclaration? declaration = null;
        lock (_gate)
        {
            if (_declarations.TryGetValue(key, out var found))
                declaration = found;
        }

        if (declaration is null)
            return new PortProbeResult(false, null, false, false, "未声明：该端口键没有登记，无来源可解析");

        var otherSource = declaration.Source == PortSource.Container
            ? PortSource.StaticFallback
            : PortSource.Container;

        var declaredValue = Lookup(declaration.Source, declaration.ContractType);
        var otherValue = Lookup(otherSource, declaration.ContractType);

        var resolvable = declaredValue is not null;
        var shadowed = otherValue is not null;

        var diagnosis = resolvable
            ? shadowed
                ? $"双来源：声明源 {declaration.Source} 可解析，{otherSource} 亦有实例（后者不可达）"
                : $"来源 {declaration.Source} 可解析"
            : shadowed
                ? $"声明源 {declaration.Source} 无实例，而 {otherSource} 有实例 ⇒ 声明与实例错配"
                : $"来源 {declaration.Source} 无实例";

        return new PortProbeResult(true, declaration.Source, resolvable, shadowed, diagnosis);
    }

    /// <summary>「端口存在」的布尔投影（等价 <c>Probe(key).Resolvable</c>；不另立判据）。</summary>
    public bool Has(string key) => Probe(key).Resolvable;

    /// <summary>某归属声明的端口键（升序）；投影，不参与判定。</summary>
    public IReadOnlyList<string> KeysOf(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        lock (_gate)
        {
            return _declarations.Values
                .Where(declaration => string.Equals(declaration.Owner, owner, StringComparison.Ordinal))
                .Select(declaration => declaration.Key)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public IReadOnlyList<PortDeclaration> Declarations
    {
        get
        {
            lock (_gate)
                return _declarations.Values.OrderBy(declaration => declaration.Key, StringComparer.Ordinal).ToArray();
        }
    }

    /// <summary>已记录的声明冲突（声明处已抛错，此处留可复算的结构事实）。</summary>
    public IReadOnlyList<PortDeclarationConflict> Conflicts
    {
        get { lock (_gate) return _conflicts.ToArray(); }
    }

    /// <summary>摘要投影：所有「人工可读的端口存在性」都从这里生成，不再由各 hook 自拼字符串。</summary>
    public string DescribePresence()
        => string.Join(", ", Declarations.Select(declaration =>
        {
            var presence = Probe(declaration.Key);
            return $"{declaration.Key} owner={declaration.Owner} source={declaration.Source} present={(presence.Resolvable ? "true" : "false")}";
        }));

    /// <summary>
    /// 装配收口的可判定失败出口：声明冲突非空，或任一端口出现双来源，即抛
    /// <see cref="PortLedgerViolationException"/>（逐条列出结构事实）。
    /// </summary>
    public void AssertConsistent()
    {
        var violations = Conflicts
            .Select(conflict => $"{conflict.Key} {conflict.Reason}")
            .ToList();

        foreach (var declaration in Declarations)
        {
            var presence = Probe(declaration.Key);
            if (presence.ShadowedByOtherSource)
                violations.Add($"{declaration.Key} 双来源（{presence.Diagnosis}）");
        }

        if (violations.Count > 0)
            throw new PortLedgerViolationException(violations);
    }

    private object? Lookup(PortSource source, Type contractType)
        => source == PortSource.Container
            ? _containerLookup(contractType)
            : _staticFallbackLookup(contractType);
}
