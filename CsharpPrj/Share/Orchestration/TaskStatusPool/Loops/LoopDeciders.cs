using BasicMethod.Initialization.Errors;

namespace Share.TaskStatusPool.Loops;

/// <summary>
/// 进度维护唯一入口（clinerules formula SM.EvaluateDrivenUpdate）。
/// 依据 eval 更新 ProgressToken：pass → token-1；fail/partial/parse_error → token+1。
/// 本类不写 FailureBudget（其升级由 <see cref="BudgetEscalator"/> 单一裁决），二者职责分离。
/// </summary>
public static class ProgressUpdater
{
    public static void Apply(ILoopState ctx, EvalOutcome eval)
    {
        switch (eval)
        {
            case EvalOutcome.Pass:
                ctx.Token.Retreat();
                break;
            case EvalOutcome.Fail:
            case EvalOutcome.Partial:
            case EvalOutcome.ParseError:
                ctx.Token.Advance();
                break;
        }

        ctx.LastEval = eval;
    }
}

/// <summary>
/// 熔断升降级（clinerules AX.FailureBudgetEscalation）。
/// 裁决执行实例：error 计入（含 compilation_error）→ level 升级；eval=pass → 衰减；
/// irrecoverable → level=3 且 halt=1；partial_output 不升级（"部分可用"严重度低于格式违规）。
/// 本类不写 ProgressToken（其更新由 <see cref="ProgressUpdater"/> 单一入口负责）。
/// </summary>
public static class BudgetEscalator
{
    public static void Apply(ILoopState ctx, ErrorClass? error, EvalOutcome eval)
    {
        if (error == ErrorClass.Irrecoverable)
        {
            // 遥测：不可恢复失败打满记账，终止由 StepOutcome.Fail 直接决定（不再置 ControlFlag）。
            ctx.Budget.Trip();
            return;
        }

        bool escalated = false;
        switch (error)
        {
            case ErrorClass.ExecutionFailure:
            case ErrorClass.Timeout:
            case ErrorClass.CompilationError:
            case ErrorClass.EmptyResult:
            case ErrorClass.ResourceExhausted:
            case ErrorClass.ParseError:
                // 失败/格式违规统一计入熔断预算（含 compilation_error，无 continue 特权）
                ctx.Budget.Escalate();
                escalated = true;
                break;
            case ErrorClass.PartialOutput:
                // 部分可用 → 不升级
                break;
        }

        // 失败升级与成功衰减互斥：仅当本帧未计入失败时才按成功衰减（E5）
        if (!escalated && eval == EvalOutcome.Pass)
            ctx.Budget.Deescalate();
    }
}

/// <summary>
/// 终止判定（二值）：预算/空转计数器已降为遥测，默认不产生终止；
/// 阈值/在途事实由宿主写入 <see cref="ILoopState.Data"/>（键见 <see cref="TerminationKeys"/>）后由
/// <see cref="TerminationPolicy"/> 判定。未声明任何阈值时保持旧行为（恒 false，零回归）。
/// <para>量纲分离（NEXT-ERR-10）：Fatal 读「不可容忍失败次数」而非熔断等级；NoGain 读空转计数
/// 而非进度值。状态宿主实现 <see cref="ITerminationSignals"/> ⇒ 直接取，否则读宿主写入的 Data 键。</para>
/// </summary>
public static class TerminationDecider
{
    /// <summary>是否终止（可判定谓词集合；输入缺省 ⇒ 不终止）。</summary>
    public static bool ShouldTerminate(ILoopState ctx, out LoopDecision decision)
    {
        if (ctx is null)
        {
            decision = LoopDecision.Continue;
            return false;
        }

        var data = ctx.Data;
        var allowIdleComplete = ReadBool(data, TerminationKeys.AllowIdleComplete);
        var signals = ctx as ITerminationSignals;

        var inputs = new TerminationInputs(
            Round: ctx.Round,
            MaxRounds: ReadInt(data, TerminationKeys.MaxRounds),
            Fatal: signals?.Fatal ?? ReadInt(data, TerminationKeys.FatalCount),
            MaxFatal: ReadInt(data, TerminationKeys.MaxFatal),
            WallMs: ReadLong(data, TerminationKeys.WallMs),
            MaxWallMs: ReadLong(data, TerminationKeys.MaxWallMs),
            NoGain: signals?.NoGain ?? ReadInt(data, TerminationKeys.NoGain),
            StagnationLimit: ctx.Token.Max,
            // 缺省视为「有外部输入」⇒ 不因空输入误判完成；显式声明后才启用「无输入且无在途 ⇒ 完成」。
            HasExternalInput: !allowIdleComplete || !string.IsNullOrWhiteSpace(ctx.UserInput),
            UnsettledChildren: ReadInt(data, TerminationKeys.UnsettledChildren),
            Halted: ctx.Flag.Halt);

        return TerminationPolicy.ShouldTerminate(inputs, out decision);
    }

    private static int ReadInt(IDictionary<string, object> data, string key)
        => data.TryGetValue(key, out var value) && value is not null ? Convert.ToInt32(value) : 0;

    private static long ReadLong(IDictionary<string, object> data, string key)
        => data.TryGetValue(key, out var value) && value is not null ? Convert.ToInt64(value) : 0;

    private static bool ReadBool(IDictionary<string, object> data, string key)
        => data.TryGetValue(key, out var value) && value is not null && Convert.ToBoolean(value);
}

/// <summary>终止判据输入键（Data 字典；唯一字符串单源）。</summary>
public static class TerminationKeys
{
    public const string MaxRounds = "termination.max_rounds";
    public const string MaxFatal = "termination.max_fatal";
    public const string WallMs = "termination.wall_ms";
    public const string MaxWallMs = "termination.max_wall_ms";
    public const string UnsettledChildren = "termination.unsettled_children";
    public const string AllowIdleComplete = "termination.allow_idle_complete";

    /// <summary>不可容忍失败次数（宿主写入；0 = 未计入）。与熔断等级不同量纲。</summary>
    public const string FatalCount = "termination.fatal";

    /// <summary>连续无 macro 推进轮次（宿主写入；与进度值不同量纲）。</summary>
    public const string NoGain = "termination.no_gain";
}
