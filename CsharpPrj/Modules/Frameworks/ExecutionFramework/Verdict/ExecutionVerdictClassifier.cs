namespace ExecutionFramework.Verdict;

/// <summary>
/// 用例级结论：四类互斥。退出码不在别处另行定义，唯一派生点是
/// <see cref="ExecutionVerdictContract.ExitCodeOf"/>。
/// </summary>
public enum ExecutionVerdict
{
    /// <summary>通过：拿到了结论，无失败，且至少有一条命令通过。</summary>
    Pass,

    /// <summary>失败：拿到了结论，但存在断言/命令级失败（部分通过一并保留，不压成 Error）。</summary>
    Fail,

    /// <summary>错误：有证据表明启动初始化或运行管线自身失败（初始化 / 管线级失败 / 预算超时截断）。</summary>
    Error,

    /// <summary>跳过：拿到了结论，但没有任何用例被执行。</summary>
    Skip,

    /// <summary>
    /// 未定性：连可用结论都拿不到，且没有证据指向产品断言失败
    /// （无完成行 / 中途终止）。与 <see cref="Error"/> 分码：前者「没跑出结论」，后者「跑了但管线错」。
    /// </summary>
    Inconclusive,
}

/// <summary>
/// 失败来源分型。<b>只允许由结构化字段填充，禁止由错误消息文本推断</b>
/// （消息文案一改归类就翻转，不构成可复算判据）。
/// </summary>
public enum ExecutionFault
{
    None,

    /// <summary>断言 / 命令判据失败。</summary>
    Assertion,

    /// <summary>产品代码执行异常。</summary>
    Execution,

    /// <summary>总预算 / 命令超时（结论被截断）。</summary>
    Timeout,

    /// <summary>宿主终止（关窗 / 取消）。</summary>
    ExternalStop,

    /// <summary>真实管线级失败（脚本装载 / 解析 / 阶段 / 执行管线异常）。</summary>
    Pipeline,

    /// <summary>脚本管线建立前的 UI / 宿主初始化等待超时。</summary>
    InitializationTimeout,

    /// <summary>脚本管线建立前的 UI / 宿主初始化失败。</summary>
    InitializationFailure,
}

/// <summary>
/// 分类器输入：<b>纯数值 + 纯枚举</b>，不持有执行栈引用，可独立单测。
/// </summary>
/// <param name="ResultAvailable">是否回读到完成结果（false = 连结果都拿不到）。</param>
/// <param name="Completed">运行是否自然走完（false = 中途终止，结论不成立）。</param>
/// <param name="PipelineFailed">真实管线级失败（装载 / 解析 / 阶段 / 执行管线异常）；初始化故障不得填入。</param>
/// <param name="Fault">失败来源分型。</param>
/// <param name="Passed">命令级通过数。</param>
/// <param name="Failed">命令级判据失败数。</param>
/// <param name="Errored">命令级执行异常数。</param>
/// <param name="Skipped">熔断 / 短路跳过数。</param>
public readonly record struct ExecutionVerdictFacts(
    bool ResultAvailable,
    bool Completed,
    bool PipelineFailed,
    ExecutionFault Fault,
    int Passed,
    int Failed,
    int Errored,
    int Skipped,
    /// <summary>环境不绿（acceptance-envelope.environment ∈ {degraded,red}）：用例结论不得冒充 Fail。</summary>
    bool EnvironmentDegraded = false,
    /// <summary>覆盖坍缩（跳过占比超阈值）：未执行部分不得被「少量失败」掩盖。</summary>
    bool CoverageCollapsed = false);

/// <summary>
/// 分类结果：结论 + 受控原因码 + 原样保留的四类命令账（passed / failed / errored / skipped 各自保留）。
/// </summary>
public readonly record struct ExecutionVerdictReport(
    ExecutionVerdict Verdict,
    string ReasonCode,
    int Passed,
    int Failed,
    int Errored,
    int Skipped,
    IReadOnlyList<string>? SuppressedCodes = null)
{
    /// <summary>退出码唯一派生点：0 通过 / 1 失败 / 2 错误 / 3 全部跳过 / 4 未定性。</summary>
    public int ExitCode => ExecutionVerdictContract.ExitCodeOf(Verdict);

    /// <summary>日志与脚本共用的结论 token（与枚举名同名，PS 侧只搬运不二次分类）。</summary>
    public string VerdictToken => Verdict.ToString();

    /// <summary>是否拿到了可用结论（<see cref="ExecutionVerdict.Error"/> / <see cref="ExecutionVerdict.Inconclusive"/> 即「拿不到」）。</summary>
    public bool HasConclusion => Verdict is ExecutionVerdict.Pass or ExecutionVerdict.Fail or ExecutionVerdict.Skip;

    /// <summary>被压制原因码（可见化；不改变结论）。真实失败不得因环境/覆盖/完成度被折叠成未定性。</summary>
    public IReadOnlyList<string> Suppressed => SuppressedCodes ?? Array.Empty<string>();

    /// <summary>压制原因码的日志投影（逗号分隔；无压制为空串）。</summary>
    public string SuppressedText => Suppressed.Count == 0 ? string.Empty : string.Join(",", Suppressed);
}

/// <summary>
/// 结果分类器：表驱动、纯函数（同一输入恒得同一输出，无 IO / 无时钟 / 无全局状态）。
/// 行序即优先级，首行命中即返回；表尾 <c>case-passed</c> 恒真，不存在「无匹配」出口。
/// </summary>
public static class ExecutionVerdictClassifier
{
    /// <summary>
    /// 两轴合成（禁止一条分支吞并另一轴）：
    /// <para>管线轴 = 能否拿到结论（pipeline / initialization / timeout / unavailable / incomplete）；用例轴 = 拿到后是否有失败证据。</para>
    /// <para>用例失败证据优先于「环境降级 / 覆盖坍缩 / 中途终止」；后者进入 <see cref="ExecutionVerdictReport.Suppressed"/> 可见化，
    /// 不再把真实失败折叠成未定性（TH-23 / ANTI-NO-SILENT-SWALLOW）。</para>
    /// </summary>
    public static ExecutionVerdictReport Classify(in ExecutionVerdictFacts facts)
    {
        var suppressed = new List<string>(4);
        if (!facts.ResultAvailable) suppressed.Add("result-unavailable");
        if (!facts.Completed) suppressed.Add("incomplete-result");
        if (facts.EnvironmentDegraded) suppressed.Add("environment-degraded");
        if (facts.CoverageCollapsed) suppressed.Add("coverage-collapsed");
        var caseFailed = facts.Failed > 0
                         || facts.Errored > 0
                         || facts.Fault is ExecutionFault.Assertion or ExecutionFault.Execution;
        if (caseFailed) suppressed.Add("case-failed");

        // 管线级错误：跑了但管线自身错（有证据的 Error，不与用例失败互斥，失败计数仍原样保留）。
        if (facts.PipelineFailed)
            return Report("pipeline-failed", ExecutionVerdict.Error, facts, suppressed);
        if (facts.Fault == ExecutionFault.InitializationTimeout)
            return Report("initialization-timeout", ExecutionVerdict.Error, facts, suppressed);
        if (facts.Fault == ExecutionFault.InitializationFailure)
            return Report("initialization-failed", ExecutionVerdict.Error, facts, suppressed);
        if (facts.Fault == ExecutionFault.Timeout)
            return Report("timeout-incomplete", ExecutionVerdict.Error, facts, suppressed);

        // 用例轴：有失败证据即 Fail（环境/覆盖/终止只做压制可见化）。
        if (caseFailed)
            return Report("case-failed", ExecutionVerdict.Fail, facts, suppressed);

        // 无失败证据时才允许未定性。
        if (!facts.ResultAvailable)
            return Report("result-unavailable", ExecutionVerdict.Inconclusive, facts, suppressed);
        if (!facts.Completed)
            return Report("incomplete-result", ExecutionVerdict.Inconclusive, facts, suppressed);
        if (facts.EnvironmentDegraded)
            return Report("environment-degraded", ExecutionVerdict.Inconclusive, facts, suppressed);
        if (facts.CoverageCollapsed)
            return Report("coverage-collapsed", ExecutionVerdict.Inconclusive, facts, suppressed);
        if (facts.Passed == 0)
            return Report("case-skipped", ExecutionVerdict.Skip, facts, suppressed);
        return Report("case-passed", ExecutionVerdict.Pass, facts, suppressed);
    }

    private static ExecutionVerdictReport Report(
        string reasonCode, ExecutionVerdict verdict, in ExecutionVerdictFacts facts, List<string> suppressed)
    {
        List<string>? visible = null;
        foreach (var code in suppressed)
        {
            if (string.Equals(code, reasonCode, StringComparison.Ordinal)) continue;
            (visible ??= new List<string>()).Add(code);
        }

        return new ExecutionVerdictReport(
            verdict, reasonCode, facts.Passed, facts.Failed, facts.Errored, facts.Skipped, visible);
    }

    /// <summary>已登记的原因码（自检 / 文档复算用；顺序与合成分支一致）。</summary>
    public static IReadOnlyList<string> ReasonCodes { get; } = new[]
    {
        "pipeline-failed", "initialization-timeout", "initialization-failed", "timeout-incomplete",
        "case-failed", "result-unavailable", "incomplete-result", "environment-degraded",
        "coverage-collapsed", "case-skipped", "case-passed",
    };
}

/// <summary>
/// 退出码契约：用例级结论 → 进程退出码的唯一映射。
/// 与 <c>运行测试GUI模式.ps1</c> 头部的契约注释同值；PS 侧只保留一张 token→码 的表用于多例聚合。
/// </summary>
public static class ExecutionVerdictContract
{
    public static int ExitCodeOf(ExecutionVerdict verdict) => verdict switch
    {
        ExecutionVerdict.Pass => 0,
        ExecutionVerdict.Fail => 1,
        ExecutionVerdict.Error => 2,
        ExecutionVerdict.Skip => 3,
        ExecutionVerdict.Inconclusive => 4,
        // 未命名枚举值 = 非法输入（不可由 Classify 产出）：按 Error 处理，禁静默成 0/Pass。
        _ => 2,
    };
}
