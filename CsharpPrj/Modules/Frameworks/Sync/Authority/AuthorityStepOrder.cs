namespace Modules.Sync.Authority;

/// <summary>
/// 九步的<b>名字与数量</b>（诊断/计时下标的唯一来源）。
/// <para>执行顺序仍由 <see cref="AuthorityTickLoop.StepDecision"/> 的调用序给出（协议契约）；
/// 本表只回答「第 i 步叫什么、一共几步」，避免诊断侧再写一份字符串数组 + 硬编码 <c>9</c>。</para>
/// <para>新增第 10 步时：先改调用序，再在 <see cref="Names"/> 追加；<see cref="Count"/> 随数组自动变化。</para>
/// </summary>
public static class AuthorityStepOrder
{
    public static readonly string[] Names =
    {
        "applyTakeovers",
        "regenerateSync",
        "chargeAtb",
        "regeneratePp",
        "computeTelegraph",
        "evaluateRules",
        "resolveEnemyAttack",
        "expireGuard",
        "reportEvaluation",
    };

    public static int Count => Names.Length;
}
