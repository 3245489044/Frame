using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>账本操作结果。文案由宿主决定，Frame 只给状态与事实。</summary>
public enum PassLedgerStatus
{
    Ok = 0,

    /// <summary>未 BeginFrame 就执行帧内操作。</summary>
    FrameNotBegun,

    /// <summary>上一帧未 EndFrame 就再次 BeginFrame。</summary>
    FrameAlreadyBegun,

    /// <summary>该步骤不在声明序的当前位置（含声明已结束）。</summary>
    StepNotDeclared,

    /// <summary>尚无已进入的 pass 就记录 draw 数。</summary>
    NoEnteredPass,

    /// <summary>draw 数非法（负数）。</summary>
    InvalidDrawCount,

    /// <summary>违反宿主声明的顺序不变量。</summary>
    OrderViolation,
}

/// <summary>账本操作结果：状态 + 对账事实。</summary>
public readonly record struct PassLedgerOutcome(
    PassLedgerStatus Status,
    int StepIndex = 0,
    PassStep Expected = default,
    PassStep Actual = default,
    PassOrderViolation? Violation = null)
{
    public bool IsOk => Status == PassLedgerStatus.Ok;

    public static PassLedgerOutcome Ok { get; } = new(PassLedgerStatus.Ok);
}

/// <summary>
/// 执行序账本：记录本帧实际提交的 pass 序列与逐 pass draw 数，并与声明序逐项对账。
/// <para>不抛异常：违规以返回值交给宿主；绑定 <see cref="PassSequence"/> 时才做漂移比对。</para>
/// </summary>
public sealed class PassExecutionLedger
{
    private readonly PassSequence? _declared;
    private readonly IPassOrderPolicy? _policy;
    private readonly List<PassKey> _executed = new(4);
    private readonly List<PassStep> _executedSteps = new(4);
    private readonly List<int> _drawCalls = new(4);
    private int _declaredStep;
    private bool _begun;
    private bool _resourcesReset;
    private int _frameCount;
    private PassKey[] _lastFrame = Array.Empty<PassKey>();
    private int[] _lastFrameDrawCalls = Array.Empty<int>();

    /// <summary>构造账本；传入声明时启用逐项对账，未传声明时只判传入的策略。</summary>
    public PassExecutionLedger(PassSequence? declared = null, IPassOrderPolicy? policy = null)
    {
        _declared = declared;
        _policy = policy ?? declared?.Policy;
    }

    /// <summary>已完成的帧数（EndFrame 成功时递增）。</summary>
    public int FrameCount => _frameCount;

    /// <summary>上一帧执行序（按进入顺序）。</summary>
    public IReadOnlyList<PassKey> LastFramePasses => _lastFrame;

    /// <summary>上一帧逐 pass draw 数，与 <see cref="LastFramePasses"/> 逐项对齐。</summary>
    public IReadOnlyList<int> LastFrameDrawCalls => _lastFrameDrawCalls;

    /// <summary>本帧已执行的 pass 序（违规文案用）。</summary>
    public IReadOnlyList<PassKey> CurrentFramePasses => _executed;

    /// <summary>开始新的一帧（重置执行序与逐 pass draw 计数）。</summary>
    public PassLedgerOutcome BeginFrame()
    {
        if (_begun)
        {
            return new PassLedgerOutcome(PassLedgerStatus.FrameAlreadyBegun);
        }

        _begun = true;
        _resourcesReset = false;
        _declaredStep = 0;
        _executed.Clear();
        _executedSteps.Clear();
        _drawCalls.Clear();
        return PassLedgerOutcome.Ok;
    }

    /// <summary>进入一个 pass：先判策略，再与声明序比对当前步。</summary>
    public PassLedgerOutcome Enter(PassKey pass)
    {
        if (!_begun)
        {
            return new PassLedgerOutcome(PassLedgerStatus.FrameNotBegun, Actual: PassStep.For(pass));
        }

        if (_policy is not null)
        {
            var view = new PassOrderView(_executedSteps, _resourcesReset);
            if (_policy.CheckPass(pass, in view) is { } violation)
            {
                return new PassLedgerOutcome(
                    PassLedgerStatus.OrderViolation,
                    Violation: violation,
                    Actual: PassStep.For(pass));
            }
        }

        if (_declared is not null)
        {
            var stepIndex = _declaredStep;
            var hasExpected = stepIndex < _declared.Steps.Count;
            var expected = hasExpected ? _declared.Steps[stepIndex] : PassStep.ResetBoundary;
            if (!hasExpected || expected.Kind != PassStepKind.Pass || expected.Pass != pass)
            {
                return new PassLedgerOutcome(
                    PassLedgerStatus.StepNotDeclared,
                    stepIndex,
                    expected,
                    PassStep.For(pass));
            }

            _declaredStep++;
        }

        _executed.Add(pass);
        _executedSteps.Add(PassStep.For(pass));
        _drawCalls.Add(0);
        return PassLedgerOutcome.Ok;
    }

    /// <summary>把 draw 次数累加到当前已进入的 pass。</summary>
    public PassLedgerOutcome RecordDrawCalls(int drawCalls)
    {
        if (!_begun)
        {
            return new PassLedgerOutcome(PassLedgerStatus.FrameNotBegun);
        }

        if (drawCalls < 0)
        {
            return new PassLedgerOutcome(PassLedgerStatus.InvalidDrawCount);
        }

        if (_drawCalls.Count == 0)
        {
            return new PassLedgerOutcome(PassLedgerStatus.NoEnteredPass);
        }

        _drawCalls[^1] += drawCalls;
        return PassLedgerOutcome.Ok;
    }

    /// <summary>标记资源复位边界：先判策略，再与声明序比对当前步。</summary>
    public PassLedgerOutcome MarkResourcesReset()
    {
        if (!_begun)
        {
            return new PassLedgerOutcome(PassLedgerStatus.FrameNotBegun);
        }

        if (_policy is not null)
        {
            var view = new PassOrderView(_executedSteps, _resourcesReset);
            if (_policy.CheckResourceReset(in view) is { } violation)
            {
                return new PassLedgerOutcome(
                    PassLedgerStatus.OrderViolation,
                    Violation: violation,
                    Actual: PassStep.ResetBoundary);
            }
        }

        if (_declared is not null)
        {
            var stepIndex = _declaredStep;
            var hasExpected = stepIndex < _declared.Steps.Count;
            var expected = hasExpected ? _declared.Steps[stepIndex] : PassStep.ResetBoundary;
            if (!hasExpected || expected.Kind != PassStepKind.ResourceReset)
            {
                return new PassLedgerOutcome(
                    PassLedgerStatus.StepNotDeclared,
                    stepIndex,
                    expected,
                    PassStep.ResetBoundary);
            }

            _declaredStep++;
        }

        _resourcesReset = true;
        return PassLedgerOutcome.Ok;
    }

    /// <summary>收口当前帧：固化上一帧执行序与逐 pass draw 计数。</summary>
    public PassLedgerOutcome EndFrame()
    {
        if (!_begun)
        {
            return new PassLedgerOutcome(PassLedgerStatus.FrameNotBegun);
        }

        _begun = false;
        _frameCount++;
        _lastFrame = _executed.Count == 0 ? Array.Empty<PassKey>() : _executed.ToArray();
        _lastFrameDrawCalls = _drawCalls.Count == 0 ? Array.Empty<int>() : _drawCalls.ToArray();
        return PassLedgerOutcome.Ok;
    }
}
