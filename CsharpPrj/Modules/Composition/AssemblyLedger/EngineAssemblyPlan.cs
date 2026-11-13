#nullable enable

using System.Collections.Generic;
using Modules.Composition.Assembly;

namespace GameEditor.Scene.Pipeline.Assembly;

/// <summary>装配入口档：同一套步骤，不同子集；差异只允许出现在本枚举 + 计划表。</summary>
public enum EngineAssemblyProfile
{
    Host,
    Standalone,
    Perf,
}

/// <summary>步骤种类：种类决定“执行体是谁”（共享步骤 / 入口钩子 / 账本簿记）。</summary>
public enum EngineAssemblyStepKind
{
    Prepare,
    Declaration,
    StagePipeline,
    StreamOptions,
    HingeBind,
    RecoveryWiring,
    FrameTiming,
    DataRoot,
    Persist,
    SliceCamera,
    AfterBind,
    ViewportSession,
    MarkRunning,
    CardAttach,
}

/// <summary>
/// 三入口装配计划：**顺序、致命性与种类的唯一声明面**（行表只此一份，位于 Modules 层）。
/// <para>装配骨架按本表逐行登记（种类 → 执行体），因此不存在第二份「顺序/致命性/种类」清单。
/// 执行体由入口绑定器给出，本表不引用任何执行体。</para>
/// </summary>
public static class EngineAssemblyPlan
{
    private static readonly AssemblyPlan<EngineAssemblyProfile, EngineAssemblyStepKind> Plan = new(
        new Dictionary<EngineAssemblyProfile, IReadOnlyList<AssemblyStepDefinition<EngineAssemblyStepKind>>>
        {
            [EngineAssemblyProfile.Host] = new AssemblyStepDefinition<EngineAssemblyStepKind>[]
            {
                new("prepare", true, EngineAssemblyStepKind.Prepare),
                new("voxel-declaration", true, EngineAssemblyStepKind.Declaration),
                new("run-stage-pipeline", true, EngineAssemblyStepKind.StagePipeline),
                new("chunk-stream-options", true, EngineAssemblyStepKind.StreamOptions),
                new("hinge-bind", true, EngineAssemblyStepKind.HingeBind),
                new("recovery-wiring", true, EngineAssemblyStepKind.RecoveryWiring),
                new("frame-timing", true, EngineAssemblyStepKind.FrameTiming),
                new("data-root-resolve", false, EngineAssemblyStepKind.DataRoot),
                new("persistence", false, EngineAssemblyStepKind.Persist),
                new("slice-camera", true, EngineAssemblyStepKind.SliceCamera),
                new("viewport-session", true, EngineAssemblyStepKind.ViewportSession),
                new("mark-running", true, EngineAssemblyStepKind.MarkRunning),
                new("card-attach", false, EngineAssemblyStepKind.CardAttach),
            },
            [EngineAssemblyProfile.Standalone] = new AssemblyStepDefinition<EngineAssemblyStepKind>[]
            {
                new("voxel-declaration", true, EngineAssemblyStepKind.Declaration),
                new("run-stage-pipeline", true, EngineAssemblyStepKind.StagePipeline),
                new("chunk-stream-options", true, EngineAssemblyStepKind.StreamOptions),
                new("hinge-bind", true, EngineAssemblyStepKind.HingeBind),
                new("standalone-smoke", false, EngineAssemblyStepKind.AfterBind),
                new("slice-camera", true, EngineAssemblyStepKind.SliceCamera),
                new("frame-timing", true, EngineAssemblyStepKind.FrameTiming),
            },
            [EngineAssemblyProfile.Perf] = new AssemblyStepDefinition<EngineAssemblyStepKind>[]
            {
                new("voxel-declaration", true, EngineAssemblyStepKind.Declaration),
                new("run-stage-pipeline", true, EngineAssemblyStepKind.StagePipeline),
                new("chunk-stream-options", true, EngineAssemblyStepKind.StreamOptions),
                new("hinge-bind", true, EngineAssemblyStepKind.HingeBind),
            },
        });

    public static IReadOnlyList<AssemblyStepDefinition<EngineAssemblyStepKind>> For(EngineAssemblyProfile profile)
        => Plan.For(profile);
}
