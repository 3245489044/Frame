namespace Share.Frameworks.Operations;

/// <summary>
/// 「声明面有 kind、实现尚未接线」的显式 Provider（B0.5）。
/// <para>为什么必须存在：空 Registry 下翻档会在首次提交时抛「未声明操作种类」，把**装配缺口**伪装成**声明缺口**；
/// 注册本类后，未接线 kind 的提交落一条可见的 <c>skip:provider-not-wired</c>，既不改旧行为，也不静默。</para>
/// </summary>
public sealed class NotWiredProvider : IOperationProvider
{
    /// <summary>受控原因码（账本 detail 与门禁共用）。</summary>
    public const string Reason = "provider-not-wired";

    public NotWiredProvider(OperationKind kind)
    {
        // OperationKind 是 record struct（非引用类型）：禁 ?? / ThrowIfNull；以 Id 非空作 fail-closed 判据。
        if (string.IsNullOrWhiteSpace(kind.Id))
            throw new ArgumentException("OperationKind.Id 不能为空", nameof(kind));
        Kind = kind;
    }

    public OperationKind Kind { get; }

    /// <summary>未接线 ⇒ 不声明任何可执行能力（能力据不得冒充）。</summary>
    public CapabilityDeclaration Declare() => CapabilityDeclaration.Empty;

    public Task<OperationOutcome> ExecuteAsync(OperationDescriptor descriptor, OperationLease lease, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.ReportStage("provider-not-wired", Kind.Id);
        return Task.FromResult<OperationOutcome>(
            CompletedOutcome.Of(lease.OperationId, OperationVerdicts.Skip, detail: Reason));
    }
}
