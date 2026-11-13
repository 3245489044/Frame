using BasicMethod.Initialization.Errors;
using BasicMethod.Initialization.Ports;

namespace Share.TaskStatusPool.Loops;

/// <summary>
/// 评估结果（clinerules AX.EvaluationOutcomeSet：pass/partial/fail/parse_error）。
/// Pass ↦ T；Partial ↦ ⊥；Fail/ParseError ↦ F。
/// </summary>
public enum EvalOutcome
{
    None,
    Pass,        // ↦ T
    Partial,     // ↦ ⊥
    Fail,        // ↦ F
    ParseError,  // ↦ F
}

/// <summary>熔断等级 level∈{0..3}。升降级由 <see cref="BudgetEscalator"/> 单一裁决（FailureBudgetEscalation，clinerules axioms §5）。</summary>
public sealed class FailureBudget : IFailureBudget
{
    public const int MinLevel = 0;
    public const int MaxLevel = 3;

    public int Level { get; private set; }

    /// <summary>错误升级：level=min(level+1,3)。</summary>
    public void Escalate() => Level = Math.Min(Level + 1, MaxLevel);

    /// <summary>成功衰减：level=max(0,level-1)。</summary>
    public void Deescalate() => Level = Math.Max(Level - 1, MinLevel);

    /// <summary>irrecoverable 直接打满。</summary>
    public void Trip() => Level = MaxLevel;

    public bool IsTripped => Level >= MaxLevel;

    public void Reset() => Level = MinLevel;

    /// <summary>失败账本端口实现（BasicMethod.Initialization.Ports.IFailureBudget）：fatal 升级 level；tolerated 只记账不升级（当前模型仅 level，tolerated 为记账占位）。</summary>
    public void Apply(ErrorTolerance tolerance)
    {
        if (tolerance == ErrorTolerance.Fatal) Escalate();
    }
}

/// <summary>轮次进度 value∈{0..Max}。更新唯一入口 = <see cref="ProgressUpdater"/>（EvaluateDrivenUpdate，formula §4.5）。</summary>
public sealed class ProgressToken
{
    public int Value { get; private set; }

    /// <summary>上限，对应 MAX_PROGRESS；默认对齐 Profile.SAFE(MAX_PROGRESS=1) 语义取 3。</summary>
    public int Max { get; set; } = 3;

    public bool IsExhausted => Value >= Max;

    /// <summary>失败递增：value=min(value+1,Max)。</summary>
    public void Advance() => Value = Math.Min(Value + 1, Max);

    /// <summary>成功回退：value=max(value-1,0)。</summary>
    public void Retreat() => Value = Math.Max(Value - 1, 0);

    public void Reset() => Value = 0;
}

/// <summary>控制位掩码。halt 由 irrecoverable 或 FailureBudget.level=3 触发。</summary>
public sealed class ControlFlag
{
    public bool Halt { get; private set; }

    public void SetHalt() => Halt = true;

    public void Clear() => Halt = false;
}

/// <summary>
/// 循环状态契约（clinerules axioms §2 统一上下文）。把「通用逻辑」与「状态」分离：
/// 算法层（BudgetEscalator/ProgressUpdater/TerminationDecider…）只依赖本接口、不持有任何具体状态类型；
/// 状态宿主由实现方提供。
/// </summary>
public interface ILoopState
{ 
    /// <summary>熔断等级 level∈{0..3}。升降级由 BudgetEscalator 单一裁决（FailureBudgetEscalation）。</summary>
    FailureBudget Budget { get; }

    /// <summary>轮次进度 value∈{0..Max}。更新唯一入口 = ProgressUpdater（EvaluateDrivenUpdate）。</summary>
    ProgressToken Token { get; }

    /// <summary>控制位掩码。halt 由 irrecoverable 或 FailureBudget.level=3 触发。</summary>
    ControlFlag Flag { get; }

    /// <summary>当前轮次号（从 1 起）。</summary>
    int Round { get; set; }

    /// <summary>用户输入（主循环入口参数）。</summary>
    string? UserInput { get; set; }

    /// <summary>上一轮执行结果文本（供 Adjust 阶段生成下一步提示）。</summary>
    string? LastResultText { get; set; }

    /// <summary>上一轮评估结果。</summary>
    EvalOutcome LastEval { get; set; }

    /// <summary>纯数据存储（history / last / lastFileHash 等），非状态机输入。</summary>
    IDictionary<string, object> Data { get; }
}

/// <summary>
/// 终止判据的独立信号（量纲分离，NEXT-ERR-10）：<see cref="Fatal"/> 是「不可容忍失败次数」，
/// 与 <see cref="ILoopState.Budget"/> 的熔断等级（level∈{0..3}）不同量纲；<see cref="NoGain"/> 是
/// 「连续无 macro 推进轮次」，与 <see cref="ILoopState.Token"/> 的进度值不同量纲。
/// <para>状态宿主实现本接口后，<see cref="TerminationDecider"/> 直接读；未实现 ⇒ 读
/// <see cref="TerminationKeys"/> 的宿主写入值（缺省 0 = 不限，零回归）。</para>
/// </summary>
public interface ITerminationSignals
{
    /// <summary>不可容忍失败累计（0 = 未知/未计入）。</summary>
    int Fatal { get; }

    /// <summary>连续无 macro 推进轮次（空转；只可见化，不终止）。</summary>
    int NoGain { get; }
}

/// <summary>
/// 循环决策域（clinerules AX.DecisionOutputSet：{TS,TO,TM,switch_strategy,continue}）。
/// 作为状态机/裁决器的一等产出，替代把终止条件硬编码为迭代计数的做法。
/// </summary>
public enum LoopDecision
{
    None,

    /// <summary>二值终止：成功完成（Ok）。</summary>
    Complete,

    /// <summary>二值终止：失败即终止（Fail；原因见 Failure / Facts）。</summary>
    Abort,

    /// <summary>continue —— 循环级继续决策，不受 Scope 约束。</summary>
    Continue,

    /// <summary>TS —— 成功（SUCCESS_CRITERIA: pass ∧ n≥1 达成）。</summary>
    Success,

    /// <summary>TO —— 超限终止（ProgressToken.IsExhausted）。</summary>
    Timeout,

    /// <summary>TM —— 熔断终止（ControlFlag.Halt）。</summary>
    TripTerminated,

    /// <summary>switch_strategy —— 切换策略（需 Scope 允许）。</summary>
    SwitchStrategy,
}

// ErrorClass 不在此定义：单一物理定义 = BasicMethod.Initialization.Errors.ErrorClass
// （layer 1、零工程引用，且 ErrorOutcome/FailSink/IErrorClassifier 已钉在该类型上）。
// 本文件首行已 using BasicMethod.Initialization.Errors；此前同命名空间的第二份枚举遮蔽了它，
// 造成「两份定义、成员逐字相同」的漂移温床（Strategy.SingleImplementation）。
