namespace CommandFramework.Abstractions;

/// <summary>
/// 命令结果的**事实/视图分面信封**（M1 OutcomeEnvelope 的契约单源）。
/// <para>出口只有一个信封；<c>Facts</c> 是唯一可断言面，<c>View</c> 只给 UI/日志展示。
/// Frame（断言层）与 Agent（产出层）共用本常量，避免两处各写一份 schema 名。</para>
/// </summary>
public static class CommandResultSchema
{
    /// <summary>信封 schema 名（事实面契约版本）。</summary>
    public const string Name = "command-result-v1";
}

/// <summary>信封 verdict 受控词（缺一即不可判；禁自由文本）。</summary>
public static class CommandResultVerdicts
{
    /// <summary>成功。</summary>
    public const string Ok = "Ok";

    /// <summary>部分成功（有失败项但主体成立）。</summary>
    public const string Degraded = "Degraded";

    /// <summary>失败（已判定为否定）。</summary>
    public const string Failed = "Failed";

    /// <summary>不可判定（无事实 / 连接点未装配 / 解析失败）。</summary>
    public const string Unknown = "Unknown";
}
