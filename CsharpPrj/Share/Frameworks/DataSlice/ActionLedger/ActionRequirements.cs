using System;
using System.Collections.Generic;

namespace Share.ActionLedger.Audit;

/// <summary>期望/合同要求种类（封闭枚举）。</summary>
public enum ActionRequirementKind
{
    RequireAction = 0,
    RequireGain = 1,
    NoOpenAction = 2,
    NoOrphanAction = 3,
    NoSilentAction = 4,
}

/// <summary>单条要求。未给的维度不参与判定。</summary>
public sealed record ActionRequirement(
    ActionRequirementKind Kind,
    string? Action = null,
    int Min = 1,
    IReadOnlyList<ActionOutcome>? OutcomeIn = null,
    string? Table = null,
    IReadOnlyList<string>? Actions = null);

/// <summary>一个 step 的期望（<see cref="ExpectNone"/> = 显式声明本步无动作）。</summary>
public sealed record ActionExpectation(
    string Step,
    IReadOnlyList<ActionRequirement> Requirements,
    bool ExpectNone = false);

/// <summary>裁决三态（Undecidable 不误绿）。</summary>
public enum ActionVerdictState
{
    Pass = 0,
    Fail = 1,
    Undecidable = 2,
}

/// <summary>裁决结果（缺失/孤儿/开放均点名）。</summary>
public sealed record ActionVerdict(
    ActionVerdictState State,
    IReadOnlyList<string> Violations,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Open,
    IReadOnlyList<string> Orphans)
{
    public bool Ok => State == ActionVerdictState.Pass;
}

/// <summary>运行效果事实（runfacts/run-effect 的载荷）。</summary>
public sealed record RunEffectFacts(
    string RunId,
    string GoalState,
    string RunOutcome,
    int ExpectedActions,
    int ObservedActions,
    IReadOnlyList<string> MissingActions,
    IReadOnlyList<string> OrphanActions,
    IReadOnlyList<string> OpenActions,
    IReadOnlyList<string> OpenLlmCalls,
    IReadOnlyDictionary<string, int> ExpectedGain,
    IReadOnlyDictionary<string, int> ActualGain,
    IReadOnlyDictionary<string, int> Efficiency);
