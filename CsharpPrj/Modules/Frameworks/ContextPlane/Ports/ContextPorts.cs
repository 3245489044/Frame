namespace Modules.Frameworks.ContextPlane;

/// <summary>胶囊写入端口（唯一写入口 = 宿主实现；框架只调它，不直接触库）。</summary>
public interface ICapsuleSink
{
    Task WriteAsync(ContextCapsuleV1 capsule, CancellationToken ct = default);
}

/// <summary>胶囊读取端口（血缘校验与回读）。</summary>
public interface ICapsuleSource
{
    Task<ContextCapsuleV1?> ReadAsync(string capsuleId, CancellationToken ct = default);
}

/// <summary>引用可解析端口（形状判据；实现方可升级为真实解析）。</summary>
public interface IReferenceResolver
{
    bool CanResolve(string reference);
}

/// <summary>验收回执（来源 = 构建/测试/门禁/结果面；缺失即不可判定）。</summary>
public sealed record CapsuleReceipt(string Ref, string Verdict);

/// <summary>回执查询端口（缺件必须返回空集，由判定侧落 ⊥，禁猜）。</summary>
public interface IReceiptSource
{
    Task<IReadOnlyList<CapsuleReceipt>> QueryAsync(string acceptanceId, CancellationToken ct = default);
}

/// <summary>可替换时钟（测试确定性）。</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
