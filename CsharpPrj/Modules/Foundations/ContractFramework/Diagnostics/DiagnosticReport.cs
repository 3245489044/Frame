namespace ContractFramework.Diagnostics;

/// <summary>
/// 诊断严重度（结构化通道的唯一级别语言）。
/// <para>落盘时经 <see cref="DiagnosticSeverityText.ToLogLevel"/> 映射到既有字符串级别，
/// 避免各发射点手写 "INFO"/"WARN"/"WARNING" 造成同级别多种拼写（级别漂移）。</para>
/// </summary>
public enum DiagnosticSeverity
{
    /// <summary>逐调用明细（默认不打印）。</summary>
    Trace = 0,

    /// <summary>诊断明细（默认不打印）。</summary>
    Debug = 1,

    /// <summary>正常运行事实。</summary>
    Info = 2,

    /// <summary>异常但可继续。</summary>
    Warning = 3,

    /// <summary>失败（需归因与处置）。</summary>
    Error = 4,
}

/// <summary>严重度 → 落盘级别串（唯一映射点）。</summary>
public static class DiagnosticSeverityText
{
    /// <summary>映射到日志门面使用的级别串（与既有 LogFilterLoader 口径一致）。</summary>
    public static string ToLogLevel(this DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Trace => "TRACE",
        DiagnosticSeverity.Debug => "DEBUG",
        DiagnosticSeverity.Warning => "WARNING",
        DiagnosticSeverity.Error => "ERROR",
        _ => "INFO",
    };
}

/// <summary>
/// 结构化诊断上报契约（唯一形状）：MsgId + 级别 + 折叠键 + 结构化字段 + 窗口 + 异常。
/// <para>为什么不是 <c>(category, message)</c>：二元串天然无法表达「同一模板的多种结局」
/// （13 类结局共用一个 msgId）、无法携带折叠键（Info 不折叠）、无法结构化复算（只能正则）；
/// 结果就是三套既有抑制能力（窗口/折叠/节流）在热路径上全部接不上。</para>
/// <para>约束：<see cref="MsgId"/> 与 <see cref="Module"/> 必填（禁裸输出），<see cref="CollapseKey"/>
/// 缺省时按 msgId 折叠；<see cref="Fields"/> 只放结构事实（计数/键/枚举），不放自由文案。</para>
/// </summary>
public readonly record struct DiagnosticReport
{
    /// <param name="msgId">站点标识（模板/判据关联键；必填）。</param>
    /// <param name="severity">严重度（闭集）。</param>
    /// <param name="module">来源模块（必填）。</param>
    /// <param name="message">单行正文（首实例正文；参数差异由 <paramref name="fields"/> 承载）。</param>
    /// <param name="collapseKey">折叠维度（缺省 = msgId；同键在窗口内折叠成「首条 + 计数」）。</param>
    /// <param name="fields">结构化字段（键 = 结构事实名；落盘为 <c>f.&lt;key&gt;</c>）。</param>
    /// <param name="windowMs">限频窗口（≤0 = 不限频；命中窗口时抑制并把条数回填为 <c>f.suppressed</c>）。</param>
    /// <param name="exception">可选异常（失败归因必须带，禁把致命错误伪装成可重试空结果）。</param>
    public DiagnosticReport(
        string msgId,
        DiagnosticSeverity severity,
        string module,
        string message,
        string? collapseKey = null,
        IReadOnlyDictionary<string, object?>? fields = null,
        int windowMs = 0,
        Exception? exception = null)
    {
        MsgId = msgId ?? string.Empty;
        Severity = severity;
        Module = module ?? string.Empty;
        Message = message ?? string.Empty;
        CollapseKey = collapseKey;
        Fields = fields;
        WindowMs = windowMs;
        Exception = exception;
    }

    /// <summary>站点标识（必填）。</summary>
    public string MsgId { get; }

    /// <summary>严重度。</summary>
    public DiagnosticSeverity Severity { get; }

    /// <summary>来源模块（必填）。</summary>
    public string Module { get; }

    /// <summary>单行正文。</summary>
    public string Message { get; }

    /// <summary>折叠维度（null = msgId）。</summary>
    public string? CollapseKey { get; }

    /// <summary>结构化字段（null = 无）。</summary>
    public IReadOnlyDictionary<string, object?>? Fields { get; }

    /// <summary>限频窗口毫秒（≤0 = 不限频）。</summary>
    public int WindowMs { get; }

    /// <summary>可选异常。</summary>
    public Exception? Exception { get; }

    /// <summary>实际折叠键（未显式给出时回落到 msgId）。</summary>
    public string EffectiveCollapseKey => string.IsNullOrWhiteSpace(CollapseKey) ? MsgId : CollapseKey!;

    /// <summary>限频键（msgId + 折叠键；禁把时间戳/易变值放进键）。</summary>
    public string WindowKey => MsgId + "|" + EffectiveCollapseKey;

    /// <summary>形状是否合格（MsgId/Module 非空；默认构造的 report 不合格）。</summary>
    public bool IsWellFormed =>
        !string.IsNullOrWhiteSpace(MsgId) && !string.IsNullOrWhiteSpace(Module);

    /// <summary>形状断言（不合格 ⇒ 抛；裸输出不得经本通道静默落地）。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(MsgId))
        {
            throw new ArgumentException("[diagnostic] MsgId 不能为空：无站点标识的上报无法被折叠/判据/复算识别", nameof(MsgId));
        }

        if (string.IsNullOrWhiteSpace(Module))
        {
            throw new ArgumentException("[diagnostic] Module 不能为空：无来源的上报无法归因", nameof(Module));
        }
    }
}
