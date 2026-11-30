#nullable enable

using System;
using System.Collections.Generic;

namespace Share.RenderContract;

/// <summary>
/// 渲染相位（L3 相位契约的唯一序列）：三条渲染栈（WinForms / HTML / Surface）共用 P0–P7。
/// <para>相位只回答「哪一段、允不允许 IO、失败走哪个出口」，不携带任何载体语义；
/// 载体原生阶段名只能经 <see cref="RenderPhaseCatalog"/> 映射进来，不得另立第二套相位。</para>
/// <para>依据：Docs/design/2026-11-30-FrontEndDriven-统一UI渲染基础架构设计.md §6。</para>
/// </summary>
public enum RenderPhase
{
    /// <summary>P0 Declare：声明装载、能力声明（读声明；声明缺 = 装配错配，硬失败）。</summary>
    Declare = 0,

    /// <summary>P1 Create/Mount：创建/挂载原生对象（允许 IO；结构非法 = 硬失败）。</summary>
    CreateMount = 1,

    /// <summary>P2 Gather：单次取数（含轮单元；逐域降级；P2 之后禁止 IO）。</summary>
    Gather = 2,

    /// <summary>P3 Model：输入 → 模型（纯函数、无 IO；硬失败）。</summary>
    Model = 3,

    /// <summary>P4 Plan：布局/区域/折叠计划（无 IO；声明缺失 = 硬失败）。</summary>
    Plan = 4,

    /// <summary>P5 Cells/Project：producer/backend 产面（无 IO；逐区降级）。</summary>
    Project = 5,

    /// <summary>P6 Compose/Present：合成 + 所有权移交（无 IO；降级 = 保持上一帧）。</summary>
    ComposePresent = 6,

    /// <summary>P7 Writeback/Publish：产物 → 通道（允许 IO；降级为 Failed，原因可归因）。</summary>
    Writeback = 7,
}

/// <summary>
/// 一个相位的契约（**阶段判据单源**）：是否允许 IO、默认失败出口、降级原因码前缀、判据文本。
/// </summary>
/// <param name="Phase">相位。</param>
/// <param name="Name">稳定名（与设计 §6 表一致，如 <c>P2 Gather</c>）。</param>
/// <param name="AllowsIo">本相位是否允许做 IO（false = 只消费已取到的输入）。</param>
/// <param name="DefaultDisposition">本相位未分类异常的默认出口（硬失败 / 降级）。</param>
/// <param name="DegradeReasonPrefix">降级必须携带的原因码前缀；硬失败相位为空串。</param>
/// <param name="Criteria">阶段判据（可判定的完成条件，单源文本）。</param>
public sealed record RenderPhaseRules(
    RenderPhase Phase,
    string Name,
    bool AllowsIo,
    RenderFaultDisposition DefaultDisposition,
    string DegradeReasonPrefix,
    string Criteria);

/// <summary>
/// 03a 的段（S0–S7）与 P0–P7 的映射载体（**段名与判据单源**）。
/// </summary>
/// <param name="Id">稳定段 id（<c>S0</c>…<c>S7</c>）。</param>
/// <param name="Name">段名（03a §2.1 的称呼）。</param>
/// <param name="Phase">归属相位。</param>
/// <param name="Criteria">段判据（03a §2.1 / §6 的可断言条件）。</param>
public sealed record RenderSegment(
    string Id,
    string Name,
    RenderPhase Phase,
    string Criteria);

/// <summary>
/// 一条既有载体阶段的映射（**阶段名与判据单源**）：只做「旧名 → P0–P7」的别名登记。
/// </summary>
/// <param name="Name">既有阶段类名（WinForms 管线 / Surface 合成链）。</param>
/// <param name="Phase">归属相位。</param>
/// <param name="Criteria">该阶段现有判据（迁移期用于对拍，不得在别处再写一份）。</param>
public sealed record RenderLegacyStage(
    string Name,
    RenderPhase Phase,
    string Criteria);

/// <summary>
/// 相位契约目录（**唯一真源**）：P0–P7 规则、03a S0–S7 段、既有阶段名到相位的映射。
/// <para>纪律：新增阶段/段只能登记在这里；调用点不得自拼相位名或维护第二个映射表。</para>
/// </summary>
public static class RenderPhaseCatalog
{
    private static readonly RenderPhaseRules[] RulesByPhase =
    {
        new(
            RenderPhase.Declare,
            "P0 Declare",
            AllowsIo: true,
            RenderFaultDisposition.HardFail,
            string.Empty,
            "声明装载/能力声明；声明缺失按装配错配硬失败；拍内只读一次声明。"),

        new(
            RenderPhase.CreateMount,
            "P1 Create/Mount",
            AllowsIo: true,
            RenderFaultDisposition.HardFail,
            string.Empty,
            "创建/挂载原生对象；结构非法（容器身份/挂载目标）即硬失败。"),

        new(
            RenderPhase.Gather,
            "P2 Gather",
            AllowsIo: true,
            RenderFaultDisposition.Degrade,
            RenderPhaseReason.ReadUnavailable,
            "单次取数（含轮单元）；逐域降级并携带原因码；拍内每域只读一次，P2 之后禁止 IO。"),

        new(
            RenderPhase.Model,
            "P3 Model",
            AllowsIo: false,
            RenderFaultDisposition.HardFail,
            string.Empty,
            "输入 → 模型；纯函数、无 IO；模型不成立 = 结构错，硬失败。"),

        new(
            RenderPhase.Plan,
            "P4 Plan",
            AllowsIo: false,
            RenderFaultDisposition.HardFail,
            string.Empty,
            "布局/区域/折叠计划；计划容器集必须与声明集全等；声明缺失即硬失败。"),

        new(
            RenderPhase.Project,
            "P5 Cells/Project",
            AllowsIo: false,
            RenderFaultDisposition.Degrade,
            RenderPhaseReason.ProducerFailed,
            "producer/backend 产面；唯一 produce 调用点逐区隔离：可降级异常 ⇒ 该区空态 + 原因码，其余区照常。"),

        new(
            RenderPhase.ComposePresent,
            "P6 Compose/Present",
            AllowsIo: false,
            RenderFaultDisposition.Degrade,
            RenderPhaseReason.ComposeFailed,
            "合成 + 所有权移交；降级 = 保持上一帧；呈现语义只在本相位归属，时间停滞与交付缺失必须分码。"),

        new(
            RenderPhase.Writeback,
            "P7 Writeback/Publish",
            AllowsIo: true,
            RenderFaultDisposition.Degrade,
            RenderPhaseReason.WritebackFailed,
            "产物 → 通道；失败不写、页面保留上一帧，降级统一为 Failed 语义且原因可归因。"),
    };

    /// <summary>03a 的段定义（S0–S7；段名与判据的唯一来源）。</summary>
    public static readonly IReadOnlyList<RenderSegment> Segments = new RenderSegment[]
    {
        new(
            "S0",
            "Snapshot（快照）",
            RenderPhase.Declare,
            "选择态/视图/锚一次读取；store → WorkspaceSelection；无选择 = 无页面（硬失败）；拍内只读一次。"),

        new(
            "S1",
            "Gather（取数）",
            RenderPhase.Gather,
            "各数据域 + 轮单元；端口 → FlowInput；逐域降级且每域一条原因位；禁止渲染期再读。"),

        new(
            "S2",
            "Model（模型）",
            RenderPhase.Model,
            "FlowInput → 页面模型；纯函数、无 IO、无静态态；同输入必得同模型。"),

        new(
            "S3",
            "Plan（计划）",
            RenderPhase.Plan,
            "视图程序/区域计划/布局/折叠；计划与声明集全等（门禁）；声明缺失 ⇒ 抛。"),

        new(
            "S4",
            "Cells（区域内容）",
            RenderPhase.Project,
            "producer → RegionContent；逐区降级；每区必须带 EmptyReason。"),

        new(
            "S5",
            "Shell（壳装配）",
            RenderPhase.Project,
            "cells → 单树/整页；容器集恒等于声明集；缺 key/容器身份非法 ⇒ 抛。"),

        new(
            "S6",
            "Scene（场景发布）",
            RenderPhase.ComposePresent,
            "模型 + 表面 → CardScene；已附着才发，未附着必须留痕（留待发位），不抛。"),

        new(
            "S7",
            "Writeback（写回）",
            RenderPhase.Writeback,
            "产物 → RenderOutput；失败不写、页面保留上一帧；原因可归因。"),
    };

    /// <summary>既有载体阶段 → 相位（迁移期别名；唯一映射表）。</summary>
    public static readonly IReadOnlyList<RenderLegacyStage> LegacyStages = new RenderLegacyStage[]
    {
        new("RenderLoadStage", RenderPhase.Declare, "EcsInputPort.LoadConfig（输入聚拢点①）。"),
        new("RenderCreationStage", RenderPhase.CreateMount, "Capability/Layout/SplitContainer/Style 四系统创建。"),
        new("RenderMountStage", RenderPhase.CreateMount, "宿主物理挂载（AttachRootToHost + TryAttachPending）。"),
        new("RenderCollectStage", RenderPhase.Gather, "CsgEntryPoint.CollectSnapshot（执行聚拢点②）；collectedCount=0 为显式降级。"),
        new("LayoutSystem", RenderPhase.Plan, "布局/基准决议（纯计算，不取数）。"),
        new("RenderVisibilityCheckStage", RenderPhase.Plan, "可见性契约断言（Bounds ⊆ 宿主客户区 && 尺寸>0 && Visible）。"),
        new("RenderApplyStage", RenderPhase.Project, "WinFormsOutputPort.ApplySnapshot（输出聚拢点③）。"),
        new("RenderBindStage", RenderPhase.Project, "EventBindingSystem.Update（事件绑定三聚拢点）。"),
        new("RegionFrame", RenderPhase.Project, "区域 producer 求值（唯一 produce 调用点；逐区隔离）。"),
        new("SurfaceCompositionStage", RenderPhase.ComposePresent, "窗口级合成（Collect/Faces/Window/Present；载体无关）。"),
        new("SurfaceFrameComposer", RenderPhase.ComposePresent, "刷新线程合成 SurfaceFrameSnapshot（Generation 单调）。"),
        new("SurfacePresenter", RenderPhase.ComposePresent, "UI 线程上屏（只贴图，不做重计算）。"),
        new("RenderValidationStage", RenderPhase.Writeback, "渲染结果校验与写回。"),
        new("RenderOutputCoordinator", RenderPhase.Writeback, "RenderOutput 写回协调（Failed/Skip；失败不写）。"),
    };

    private static readonly IReadOnlyDictionary<RenderPhase, IReadOnlyList<RenderSegment>> SegmentsByPhase =
        BuildSegmentsByPhase();

    private static readonly IReadOnlyDictionary<string, RenderPhase> StageIndex =
        BuildStageIndex();

    private static readonly IReadOnlyDictionary<string, RenderPhase> SegmentIndex =
        BuildSegmentIndex();

    /// <summary>全部相位规则（下标 = <see cref="RenderPhase"/> 整数值；不得重排）。</summary>
    public static IReadOnlyList<RenderPhaseRules> All => RulesByPhase;

    /// <summary>取相位规则（未登记 ⇒ 抛，禁静默兜底）。</summary>
    public static RenderPhaseRules Of(RenderPhase phase)
    {
        var index = (int)phase;
        if ((uint)index >= (uint)RulesByPhase.Length)
            throw new ArgumentOutOfRangeException(nameof(phase), phase, "未登记的渲染相位");
        return RulesByPhase[index];
    }

    /// <summary>相位稳定名（如 <c>P2 Gather</c>）。</summary>
    public static string NameOf(RenderPhase phase) => Of(phase).Name;

    /// <summary>本相位是否允许 IO。</summary>
    public static bool AllowsIo(RenderPhase phase) => Of(phase).AllowsIo;

    /// <summary>本相位的默认失败出口。</summary>
    public static RenderFaultDisposition DefaultDisposition(RenderPhase phase) => Of(phase).DefaultDisposition;

    /// <summary>归属某相位的 03a 段（可能 0 个、1 个或多个，如 P5 = S4+S5）。</summary>
    public static IReadOnlyList<RenderSegment> SegmentsOf(RenderPhase phase)
        => SegmentsByPhase.TryGetValue(phase, out var segments) ? segments : Array.Empty<RenderSegment>();

    /// <summary>既有阶段名 → 相位（大小写不敏感；迁移期唯一入口）。</summary>
    public static bool TryFromLegacyStage(string? stageName, out RenderPhase phase)
    {
        if (string.IsNullOrWhiteSpace(stageName))
        {
            phase = default;
            return false;
        }

        return StageIndex.TryGetValue(stageName.Trim(), out phase);
    }

    /// <summary>既有阶段名 → 相位（未登记 ⇒ 抛；用于强制暴露未映射阶段）。</summary>
    public static RenderPhase FromLegacyStage(string stageName)
        => TryFromLegacyStage(stageName, out var phase)
            ? phase
            : throw new ArgumentOutOfRangeException(nameof(stageName), stageName, "阶段未登记到 P0–P7");

    /// <summary>03a 段 id/段名 → 相位（大小写不敏感）。</summary>
    public static bool TryFromSegment(string? segmentId, out RenderPhase phase)
    {
        if (string.IsNullOrWhiteSpace(segmentId))
        {
            phase = default;
            return false;
        }

        return SegmentIndex.TryGetValue(segmentId.Trim(), out phase);
    }

    /// <summary>03a 段 id/段名 → 相位（未登记 ⇒ 抛）。</summary>
    public static RenderPhase FromSegment(string segmentId)
        => TryFromSegment(segmentId, out var phase)
            ? phase
            : throw new ArgumentOutOfRangeException(nameof(segmentId), segmentId, "段未登记到 P0–P7");

    private static IReadOnlyDictionary<RenderPhase, IReadOnlyList<RenderSegment>> BuildSegmentsByPhase()
    {
        var map = new Dictionary<RenderPhase, List<RenderSegment>>();
        foreach (var segment in Segments)
        {
            if (!map.TryGetValue(segment.Phase, out var list))
            {
                list = new List<RenderSegment>(2);
                map[segment.Phase] = list;
            }

            list.Add(segment);
        }

        var result = new Dictionary<RenderPhase, IReadOnlyList<RenderSegment>>(map.Count);
        foreach (var pair in map)
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }

    private static IReadOnlyDictionary<string, RenderPhase> BuildStageIndex()
    {
        var map = new Dictionary<string, RenderPhase>(LegacyStages.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var stage in LegacyStages)
        {
            if (!map.TryAdd(stage.Name, stage.Phase))
            {
                throw new InvalidOperationException($"既有阶段重复登记到相位表：'{stage.Name}'");
            }
        }

        return map;
    }

    private static IReadOnlyDictionary<string, RenderPhase> BuildSegmentIndex()
    {
        var map = new Dictionary<string, RenderPhase>(Segments.Count * 2, StringComparer.OrdinalIgnoreCase);
        foreach (var segment in Segments)
        {
            if (!map.TryAdd(segment.Id, segment.Phase))
            {
                throw new InvalidOperationException($"段 id 重复登记：'{segment.Id}'");
            }

            if (!map.TryAdd(segment.Name, segment.Phase))
            {
                throw new InvalidOperationException($"段名重复登记：'{segment.Name}'");
            }
        }

        return map;
    }
}
