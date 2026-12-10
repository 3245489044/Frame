namespace UniversalWorkflowFramework.Presence;

/// <summary>
/// 存在性原因码受控词（前缀域 = <see cref="Prefix"/>）。
/// <para>消费方只读此表，禁各处手写字面量；判据载体 = 码 + 结构证据（读面 id / 序号 / 载体名）。</para>
/// </summary>
public static class PresenceReasonCodes
{
    /// <summary>原因码统一前缀（用于「四态不可判」的机器判定）。</summary>
    public const string Prefix = "presence.";

    /// <summary>探针未装配。</summary>
    public const string ProbeUnregistered = Prefix + "probe-unregistered";

    /// <summary>读面异常/超时（异常码随 Evidence 带出，不吞）。</summary>
    public const string ReadFailed = Prefix + "read-failed";

    /// <summary>读模型未覆盖所需序号（hydratedMax / requiredSeq 随 Evidence 带出）。</summary>
    public const string CacheNotCovered = Prefix + "cache-not-covered";

    /// <summary>已证实不存在（读面 id + 查询键）。</summary>
    public const string AbsentConfirmed = Prefix + "absent-confirmed";

    /// <summary>键非法/为空（不可判定；禁折叠为不存在）。</summary>
    public const string InvalidKey = Prefix + "invalid-key";

    /// <summary>该键类型不支持该探针。</summary>
    public const string UnsupportedKind = Prefix + "unsupported-kind";
}
