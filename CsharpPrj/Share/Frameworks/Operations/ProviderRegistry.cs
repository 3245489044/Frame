namespace Share.Frameworks.Operations;

/// <summary>未声明的操作种类（声明面完整性错误：profile 缺行即抛，禁静默继续）。</summary>
public sealed class UnknownOperationKindException : InvalidOperationException
{
    public UnknownOperationKindException(string kind)
        : base($"未声明的操作种类：{kind}（须在 Config/execution/operation-profiles.json 登记）。") { }
}

/// <summary>
/// 声明面有 kind、但装配面没有注册 Provider（装配缺口）。
/// <para>与 <see cref="UnknownOperationKindException"/> 分离：前者是「profile 缺行」，后者是「Host 漏注册」；
/// 共用异常会把装配缺陷伪装成声明缺陷，门禁与日志都无法归因。</para>
/// </summary>
public sealed class UnregisteredOperationProviderException : InvalidOperationException
{
    public UnregisteredOperationProviderException(string kind)
        : base($"操作种类 {kind} 未注册 Provider（装配面须注册实现或显式 NotWiredProvider）。") { }
}

/// <summary>同一 kind 注册了两个 Provider（违反「一事实一实现」）。</summary>
public sealed class DuplicateOperationProviderException : InvalidOperationException
{
    public DuplicateOperationProviderException(string kind)
        : base($"操作种类 {kind} 已注册 Provider（同 kind 只允许一个实现）。") { }
}

/// <summary>
/// Provider 是唯一需要「领域知识」的地方；Host 只做装配/记账/裁决。
/// </summary>
public interface IOperationProvider
{
    OperationKind Kind { get; }

    /// <summary>能力声明：本宿主实际可执行的能力（非配置里写了什么）。</summary>
    CapabilityDeclaration Declare();

    Task<OperationOutcome> ExecuteAsync(OperationDescriptor descriptor, OperationLease lease, CancellationToken ct);
}

/// <summary>
/// Provider 注册表：Host 只查表，禁 <c>switch (Kind)</c>（否则 Host 长成新上帝对象）。
/// </summary>
public sealed class ProviderRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IOperationProvider> _providers = new(StringComparer.Ordinal);

    public void Register(IOperationProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var key = provider.Kind.Id;

        lock (_gate)
        {
            if (_providers.ContainsKey(key))
                throw new DuplicateOperationProviderException(key);
            _providers[key] = provider;
        }
    }

    public bool TryGet(OperationKind kind, out IOperationProvider provider)
    {
        lock (_gate) return _providers.TryGetValue(kind.Id, out provider!);
    }

    public IOperationProvider Required(OperationKind kind)
    {
        if (TryGet(kind, out var provider)) return provider;
        throw new UnregisteredOperationProviderException(kind.Id);
    }

    public IReadOnlyList<OperationKind> Kinds
    {
        get
        {
            lock (_gate)
            {
                return _providers.Keys
                    .OrderBy(k => k, StringComparer.Ordinal)
                    .Select(k => new OperationKind(k))
                    .ToArray();
            }
        }
    }
}
