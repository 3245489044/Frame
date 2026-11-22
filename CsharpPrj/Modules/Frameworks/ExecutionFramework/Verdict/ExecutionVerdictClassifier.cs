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

    /// <summary>错误：有证据表明运行管线自身失败（管线级失败 / 预算超时截断）。</summary>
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

    /// <summary>管线级失败（脚本装载 / 解析 / 阶段）。</summary>
    Pipeline,
}

/// <summary>
/// 分类器输入：<b>纯数值 + 纯枚举</b>，不持有执行栈引用，可独立单测。
/// </summary>
/// <param name="ResultAvailable">是否回读到完成结果（false = 连结果都拿不到）。</param>
/// <param name="Completed">运行是否自然走完（false = 中途终止，结论不成立）。</param>
/// <param name="PipelineFailed">管线级失败（装载 / 解析 / 阶段 / 执行异常）。</param>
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
    int Skipped)
{
    /// <summary>退出码唯一派生点：0 通过 / 1 失败 / 2 错误 / 3 全部跳过 / 4 未定性。</summary>
    public int ExitCode => ExecutionVerdictContract.ExitCodeOf(Verdict);

    /// <summary>日志与脚本共用的结论 token（与枚举名同名，PS 侧只搬运不二次分类）。</summary>
    public string VerdictToken => Verdict.ToString();

    /// <summary>是否拿到了可用结论（<see cref="ExecutionVerdict.Error"/> / <see cref="ExecutionVerdict.Inconclusive"/> 即「拿不到」）。</summary>
    public bool HasConclusion => Verdict is ExecutionVerdict.Pass or ExecutionVerdict.Fail or ExecutionVerdict.Skip;
}

/// <summary>
/// 结果分类器：表驱动、纯函数（同一输入恒得同一输出，无 IO / 无时钟 / 无全局状态）。
/// 行序即优先级，首行命中即返回；表尾 <c>case-passed</c> 恒真，不存在「无匹配」出口。
/// </summary>
public static class ExecutionVerdictClassifier
{
    private readonly record struct Rule(
        string Code,
        ExecutionVerdict Verdict,
        Func<ExecutionVerdictFacts, bool> Match);

    private static readonly Rule[] Rules =
    {
        // 1) 管线级失败：脚本装载 / 解析 / 阶段 / 执行异常（有证据的「跑了但错」）
        new("pipeline-failed", ExecutionVerdict.Error, f => f.PipelineFailed),
        // 2) 预算 / 命令超时：结论被截断
        new("timeout-incomplete", ExecutionVerdict.Error, f => f.Fault == ExecutionFault.Timeout),
        // 3) 连结果都拿不到：未产出完成行（启动失败 / 管道未连接 / 卡死）⇒ 未定性
        new("result-unavailable", ExecutionVerdict.Inconclusive, f => !f.ResultAvailable),
        // 4) 拿到了结果但结论不成立：中途终止（关窗 / 取消）⇒ 未定性
        new("incomplete-result", ExecutionVerdict.Inconclusive, f => !f.Completed),
        // 4a) 环境不绿：坏部署上跑强判据 ⇒ 结论指向环境而非被测对象（D8；不得产出 Fail）
        new("environment-degraded", ExecutionVerdict.Inconclusive, f => f.EnvironmentDegraded),
        // 4b) 覆盖坍缩：skipped 超阈值 ⇒ 未执行面掩盖真实结论（D8；不得产出 Fail）
        new("coverage-collapsed", ExecutionVerdict.Inconclusive, f => f.CoverageCollapsed),
        // 5) 有结论且有失败：断言失败保留为 Fail，部分通过不被整体压成 Error
        new("case-failed", ExecutionVerdict.Fail,
            f => f.Failed > 0
                 || f.Errored > 0
                 || f.Fault is ExecutionFault.Assertion or ExecutionFault.Execution),
        // 6) 既无通过也无失败：请求了但没有任何用例被执行（含零命令）
        new("case-skipped", ExecutionVerdict.Skip, f => f.Passed == 0),
        // 7) 全通过（表尾兜底，恒真）
        new("case-passed", ExecutionVerdict.Pass, _ => true),
    };

    /// <summary>按表分类；返回的计数原样搬运输入，不做二次统计。</summary>
    public static ExecutionVerdictReport Classify(in ExecutionVerdictFacts facts)
    {
        var rule = Rules[^1];
        foreach (var candidate in Rules)
        {
            if (!candidate.Match(facts)) continue;
            rule = candidate;
            break;
        }

        return new ExecutionVerdictReport(
            rule.Verdict,
            rule.Code,
            facts.Passed,
            facts.Failed,
            facts.Errored,
            facts.Skipped);
    }

    /// <summary>已登记的原因码（自检 / 文档复算用；顺序与表一致）。</summary>
    public static IReadOnlyList<string> ReasonCodes { get; } =
        Array.ConvertAll(Rules, rule => rule.Code);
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
