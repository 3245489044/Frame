#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ContractFramework.Runtime;
using ECS.Core;
using ECS.Bridge;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.ControlLookup;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS;
using FrontEndDriven.ECS.Systems;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Container;
using FrontEndDriven.ControlRender.Layout;
using FrameworkAbstractions.Framework;
using FrontEndDriven.Shared.Framework;
using FrontEndDriven.WinForms;
using FrontEndDriven.WinForms.Applier;
using Modules.LayoutAnalysis.UIInspector;
using Modules.Pipeline;
using Ports;
using TConfig;
using TConfig.ECS.Components;

namespace FrontEndDriven.Pipeline;

/// <summary>
/// 渲染作用域的唯一表示：<see cref="All"/>（空串）= 全量，其余 = 具名 scope。
/// <para>
/// 空串此前在两层各有一义——队列层当「全量」、管线层当默认 "MainLayout"——使全量兜底退化为只渲染主布局，
/// 且渲染请求另存一个 <c>ScopeAll</c> 布尔（第二表示、只记不读）。本类收敛为单值 + 单谓词：
/// 任何「是不是全量」的判断必须经 <see cref="IsAll"/>，不得再以具名默认值兜底。
/// </para>
/// </summary>
public static class RenderScope
{
    /// <summary>全量（唯一字面量）：必须经 <see cref="IsAll"/> 判定后走全量展开，不得直接当 scope 寻址。</summary>
    public const string All = "";

    public static bool IsAll(string? scope) => string.IsNullOrWhiteSpace(scope);

    public static bool IsNamed(string? scope) => !IsAll(scope);

    /// <summary>日志口径：全量记为 "(all)"，避免空字段与「未赋值」不可区分。</summary>
    public static string Label(string? scope) => IsAll(scope) ? "(all)" : scope!;
}

/// <summary>
/// 渲染管线共享上下文（stage 间传递 + IPipelineContext 组合转发）。
/// IPipelineContext 由内嵌 PipelineContext 承载（组合转发），业务强类型输入字段独立承载三聚拢点输入。
/// 输出收敛为 RenderRunResult 单一回传对象（RD4：消除 ReportCollectedCount/ReportExecuted 双回调碎片化）。
/// </summary>
public sealed class RenderContext : IPipelineContext
{
    // ── 输入字段（RenderStageRunner 执行输入） ──
    public UIConfiguration? Config { get; set; }

    /// <summary>
    /// 渲染作用域（唯一表示见 <see cref="RenderScope"/>）。默认 = 全量：无参 ExecuteRenderStage 的语义本就是全量渲染，
    /// 旧默认 "MainLayout" 会让空 scope 请求静默退化为只渲染主布局（全量兜底失效的成因）。
    /// </summary>
    public string Scope { get; set; } = RenderScope.All;

    public Entity RootEntity { get; set; }

    public WinFormSnapshot? Snapshot { get; set; }

    /// <summary>P7：最近一次渲染区间的挂载结果（RenderApplyStage 回填），供 BuildResult 组装挂载统计。</summary>
    public ApplyResult? ApplyResult { get; set; }

    /// <summary>
    /// R5：宿主真实子控件数——由 RenderMountStage 在宿主物理挂载完成后回填的唯一真值（替代 BuildResult 挂载前预计算 + EcsGate 挂载后二次覆盖的双算）。
    /// null=无宿主或挂载阶段未回填（非状态管理场景），此时 BuildResult 回退 0。
    /// </summary>
    public int? HostActualChildCount { get; set; }

    /// <summary>
    /// root 是否物理挂在宿主上（由 RenderMountStage 在挂载后用 <see cref="HostMountService.IsRootAttached"/> 回填）。
    /// null=未回填。与 <see cref="HostActualChildCount"/> 的区别见后者注释：计数是诊断，本字段才是判据。
    /// </summary>
    public bool? RootAttached { get; set; }

    /// <summary>
    /// S1·布局应用时相信号（单一权威）：RenderApplyStage 成功执行 ApplySnapshot 后置位。
    /// 可见性检查（RenderVisibilityCheckStage）gate 于此信号——布局未应用前不做 inHost/尺寸断言，
    /// 消除「布局未就位 → inHost=false」假阴性（StateSnapshot：可见性检查读取的物理状态在确定时相）。
    /// </summary>
    public bool LayoutApplied { get; set; }

    /// <summary>
    /// 可见性契约结论（E04）：本拍「应可见却不可见」的违规数（0 = 无违规或断言未执行）。
    /// 由 <see cref="RenderVisibilityCheckStage"/> 回填，再经 BuildResult 进入结果契约——违规不再只进日志。
    /// </summary>
    public int VisibilityViolatedCount { get; set; }

    /// <summary>可见性违规中结构类（父链非法/几何永久越界，重渲染不可修）的数量。</summary>
    public int VisibilityStructuralViolatedCount { get; set; }

    // ── 区间控制（ExecuteCore=全量；ExecuteCreationStage=创建；ExecuteRenderStage=渲染） ──
    public bool PartLoad { get; set; }

    public bool PartCreation { get; set; }

    public bool PartRender { get; set; }

    // ── IPipelineContext 组合转发 ──
    private readonly PipelineContext _inner = new() { Mode = "RenderPipeline" };

    public string Mode
    {
        get => _inner.Mode;
        set => _inner.Mode = value;
    }

    public IReadOnlyDictionary<string, bool> StageSuccess => _inner.StageSuccess;

    public IReadOnlyDictionary<string, string?> StageErrors => _inner.StageErrors;

    public IDictionary<string, object?> SharedData => _inner.SharedData;

    public bool HasError => _inner.HasError;

    public string? FirstError => _inner.FirstError;

    public void SetStageResult(string stageName, bool success, string? error = null)
        => _inner.SetStageResult(stageName, success, error);

    public bool GetStageSuccess(string stageName) => _inner.GetStageSuccess(stageName);

    public string? GetStageError(string stageName) => _inner.GetStageError(stageName);

    public void Reset()
    {
        _inner.Reset();
        Config = null;
        Snapshot = null;
        ApplyResult = null;
        RootEntity = default;
        Scope = RenderScope.All;
        PartLoad = false;
        PartCreation = false;
        PartRender = false;
        HostActualChildCount = null;
        RootAttached = null;
        LayoutApplied = false;
        VisibilityViolatedCount = 0;
        VisibilityStructuralViolatedCount = 0;
    }
}

/// <summary>
/// 管线单次执行唯一回传对象（RD4）。由 RenderStageRunner 于 ExecuteCore/ExecuteRenderStage 完成后组装。
/// P7：扩展挂载统计（结果契约闭合）——MountedCount/OrphanCount/SkipReasons 供上层判定「控件已挂载可见」。
/// </summary>
public sealed record RenderRunResult
{
    /// <summary>渲染作用域（唯一表示见 <see cref="RenderScope"/>；默认全量，与 <see cref="RenderContext.Scope"/> 同口径）。</summary>
    public string Scope { get; init; } = RenderScope.All;

    public Entity RootEntity { get; init; }

    public int CollectedCount { get; init; }

    public int AppliedCount { get; init; }

    public long ElapsedMs { get; init; }

    /// <summary>最近一次执行是否包含渲染区间（PartRender）。false=仅 Load/Creation，渲染计数不适用。</summary>
    public bool RenderExecuted { get; init; }

    // ── P7：挂载统计（来自 WinFormApplier.ApplyResult） ──

    /// <summary>
    /// 内容层物理挂载节点数 = 已物理核验的关系挂载数（子节点）+ 已挂上宿主的 root（1，具名渲染且 RootAttached）。
    /// 不是「关系条数」：零父子关系的合法作用域也至少含 root，不得因边数为 0 判未挂载。
    /// </summary>
    public int MountedCount { get; init; }

    /// <summary>
    /// D1：内容层物理核验挂载数的历史别名——与 <see cref="MountedCount"/> 同源（同值双名收敛为单一存储 + 只读投影）。
    /// 仅为既有调用方保留读访问，不再单独赋值；新代码一律读 <see cref="MountedCount"/>。
    /// </summary>
    public int ContentMounted => MountedCount;

    /// <summary>关系挂载跳过数（孤儿控件：父/子未找到、目标面板无效、AddControl 失败、物理核验未入宿主）。</summary>
    public int OrphanCount { get; init; }

    /// <summary>控件级跳过数（Entity 解析失败 / 创建失败）。</summary>
    public int ControlsSkippedCount { get; init; }

    /// <summary>跳过明细（分类：ParseFailed / CreateFailed / ParentNotFound / ChildNotFound / InvalidTargetPanel）。</summary>
    public IReadOnlyList<string>? SkipReasons { get; init; }

    /// <summary>
    /// 宿主真实收到子控件数（诊断投影，**不参与成功判据**）。显式宿主（RootContainer != null）时 = 宿主 Controls.Count；
    /// 无宿主（全量且无可展开 scope）时为 0。
    /// </summary>
    public int HostActualChildCount { get; init; }

    /// <summary>
    /// root 控件是否物理挂在宿主上（<c>rootControl.Parent == host</c> 身份判据，由 <c>HostMountService.IsRootAttached</c> 给出）。
    /// 成功判据只认本字段：子控件数 &gt; 0 不等于本次 root 已挂（宿主可能先挂了骨架或旧 root 残留）。
    /// </summary>
    public bool RootAttached { get; init; }

    /// <summary>
    /// 可见性契约违规数（E04）：本拍「应可见却不可见」的控件数（含语义隐藏类检查通过者不计）。
    /// 是结果契约的一部分，不再只存在于日志里。
    /// </summary>
    public int VisibilityViolatedCount { get; init; }

    /// <summary>
    /// 可见性违规中的结构类数量（父链非法/几何永久越界）：重渲染永不可修，属配置缺陷信号。
    /// 是否影响 <see cref="Succeeded"/> 由 surfacestruct 结构强制开关裁决（默认 shadow 只红不拦）。
    /// </summary>
    public int VisibilityStructuralViolatedCount { get; init; }

    /// <summary>
    /// 失败原因载体（E02）：<see cref="Succeeded"/> 的每个合取项各给一条可判读原因，
    /// 由产出一方写入、消费方直接读取——ScopeLifecycleAdapter / RenderRequestQueue 不再各自反推文案。
    /// 空列表 ⇔ 成功；每条对应一个具体维度，不得再压成「渲染未成功」一句。
    /// </summary>
    public IReadOnlyList<string> Failures
    {
        get
        {
            var failures = new List<string>();
            if (!RenderExecuted) failures.Add("渲染区间未执行（RenderExecuted=false）");
            if (HasError) failures.Add("渲染期异常（HasError=true）");
            if (CollectedCount <= 0) failures.Add("空收集（CollectedCount=0）");
            if (OrphanCount > 0) failures.Add($"关系挂载跳过 {OrphanCount} 项（孤儿控件）");
            if (ControlsSkippedCount > 0) failures.Add($"控件级跳过 {ControlsSkippedCount} 项");
            if (RenderScope.IsNamed(Scope))
            {
                if (!RootAttached) failures.Add("root 未挂上宿主（RootAttached=false）");
                if (MountedCount <= 0) failures.Add("内容层物理未挂载（MountedCount=0：root 未挂宿主且无关系挂载）");
            }

            return failures;
        }
    }

    /// <summary>失败原因单行文本（成功为 null），唯一派生自 <see cref="Failures"/>。</summary>
    public string? FailureReason => Failures.Count == 0 ? null : string.Join("；", Failures);

    /// <summary>
    /// 唯一「渲染成功」判据（E9）：渲染区间实际执行、快照非空（CollectedCount&gt;0）、无异常、无关系/控件跳过，
    /// 且具名作用域下 root 与内容层均物理挂载可见。
    /// ScopeLifecycleAdapter / EcsGate 不再各自复算，统一投影本属性。
    /// false ≠ 抛异常，而是「渲染执行了但结果不可信/UI 不可见」——消除「日志全绿但 UI 空」的假阳性。
    /// 空收集（CollectedCount=0）必须判失败：0 个控件不可能构成一次成功渲染。
    /// 单源形态：成功 ⇔ 无失败原因（判据与原因同源，不再两套）。
    /// </summary>
    public bool Succeeded => Failures.Count == 0;

    /// <summary>
    /// 渲染异常标记（F4.1·fail-stop）：渲染期间抛异常时 EcsGate 落 HasError=true 快照
    /// （作用域 Failed 由 ScopeLifecycleStateMachine 捕获落定），供审计/GetLastRenderStats 可见"渲染失败"。
    /// </summary>
    public bool HasError { get; init; }
}

/// <summary>
/// 输入聚拢 S1：EcsInputPort.LoadConfig → 注册根容器（三聚拢点输入①）。
/// </summary>
public sealed class RenderLoadStage : PipelineStageBase<RenderContext>
{
    private readonly EcsInputPort _inputPort;

    public RenderLoadStage(EcsInputPort inputPort)
        : base("RenderLoadStage", "EcsInputPort.LoadConfig（输入聚拢点①）")
    {
        _inputPort = inputPort ?? throw new ArgumentNullException(nameof(inputPort));
    }

    public override bool CanExecute(RenderContext context) => context.PartLoad;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        var rootEntity = _inputPort.LoadConfig(ctx.Config!, ctx.Scope);

        // 宿主物理挂载已收敛为渲染管线内的框架阶段 RenderMountStage（Apply→Mount→Bind 时相，统一经 HostMountService）。
        // 不再在此用「宿主名映射 root 实体」（历史 D2 残留）——那会以宿主名覆盖 root 实体的名字键，
        // 使挂载解析可能命中宿主自身而短路，且与 RenderMountStage 物理挂载语义重复。
        ctx.RootEntity = rootEntity;
        return Task.CompletedTask;
    }
}

/// <summary>
/// 创建 S2：Capability/Layout/SplitContainer/Style 四系统更新（等价原 ExecuteCreationStage）。
/// </summary>
public sealed class RenderCreationStage : PipelineStageBase<RenderContext>
{
    private readonly EcsCapabilityApplier _capabilityApplier;
    private readonly LayoutSystem _layoutSystem;
    private readonly SplitContainerSystem _splitContainerSystem;
    private readonly StyleSystem _styleSystem;

    public RenderCreationStage(
        EcsCapabilityApplier capabilityApplier,
        LayoutSystem layoutSystem,
        SplitContainerSystem splitContainerSystem,
        StyleSystem styleSystem)
        : base("RenderCreationStage", "Capability/Layout/SplitContainer/Style 四系统创建")
    {
        _capabilityApplier = capabilityApplier ?? throw new ArgumentNullException(nameof(capabilityApplier));
        _layoutSystem = layoutSystem ?? throw new ArgumentNullException(nameof(layoutSystem));
        _splitContainerSystem = splitContainerSystem ?? throw new ArgumentNullException(nameof(splitContainerSystem));
        _styleSystem = styleSystem ?? throw new ArgumentNullException(nameof(styleSystem));
    }

    public override bool CanExecute(RenderContext context) => context.PartCreation;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        _capabilityApplier.Update();
        _layoutSystem.Update();
        _splitContainerSystem.Update();
        _styleSystem.Update();
        return Task.CompletedTask;
    }
}

/// <summary>
/// 收集 S3：CsgEntryPoint.CollectSnapshot（三聚拢点执行②）。
/// collectedCount=0 为显式降级：审计日志 + RenderRunResult.Succeeded=false（空收集不得判成功）。
/// </summary>
public sealed class RenderCollectStage : PipelineStageBase<RenderContext>
{
    private readonly CsgEntryPoint _collector;

    public RenderCollectStage(CsgEntryPoint collector)
        : base("RenderCollectStage", "CsgEntryPoint.CollectSnapshot（执行聚拢点②）")
    {
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));
    }

    public override bool CanExecute(RenderContext context) => context.PartRender;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        // S3：收集器作用域感知——传 ctx.Scope，消除「Side 渲染却收集 MainLayout 全量」的缺陷
        var snapshot = _collector.CollectSnapshot(ctx.Scope);
        ctx.Snapshot = snapshot;

        // 日志口径统一走 RenderScope.Label：全量渲染不再打印空 scope（与「未赋值」不可区分）。
        FrontEndDrivenLog.Log("CsgCollectSnapshot_summary",
            new { scope = RenderScope.Label(ctx.Scope), controlCount = snapshot.Controls.Count, relationCount = snapshot.Relations.Count });

        if (snapshot.Controls.Count == 0)
        {
            FrontEndDrivenLog.Log("RenderCollectStage_zero_count_degraded",
                new { scope = RenderScope.Label(ctx.Scope), note = "collectedCount=0：渲染结果为空，RenderRunResult.Succeeded 将判 false（不再全绿）" });
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 应用 S4：WinFormsOutputPort.ApplySnapshot（三聚拢点输出③）。
/// ECS_MISMATCH 审计（SyncActualContainerSizes）已移至管线（含挂载+挂载后 ECS 重排）完成后，
/// 由 RenderStageRunner 调用 RunMismatchAudit 统一执行（见 RenderStageRunner.ExecuteRenderStage），不在此重复触发。
/// </summary>
public sealed class RenderApplyStage : PipelineStageBase<RenderContext>
{
    private readonly WinFormsOutputPort _outputPort;

    public RenderApplyStage(WinFormsOutputPort outputPort)
        : base("RenderApplyStage", "WinFormsOutputPort.ApplySnapshot（输出聚拢点③）")
    {
        _outputPort = outputPort ?? throw new ArgumentNullException(nameof(outputPort));
    }

    public override bool CanExecute(RenderContext context)
        => context.PartRender && context.Snapshot != null;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        if (ctx.Snapshot == null)
            throw new InvalidOperationException("RenderCollectStage 未产出 Snapshot，无法执行 Apply");

        // P7：挂载结果回填 ctx（ApplyResult → BuildResult 组装 RenderRunResult 挂载统计）
        ctx.ApplyResult = _outputPort.ApplySnapshot(ctx.Snapshot);

        // S1·布局应用时相信号：Apply 阶段成功执行后置位，可见性检查 gate 于此——
        // 布局未应用前不进行 inHost/尺寸断言，消除「布局未就位 → inHost=false」假阴性。
        ctx.LayoutApplied = true;
        return Task.CompletedTask;
    }
}

/// <summary>
/// 挂载 S4.5（宿主物理挂载·框架自动阶段）——在 Apply 之后、Bind 之前执行。
/// 把渲染根控件（root:{scope}）物理 Add 进宿主，保证事件绑定（RenderBindStage）时 root 已在宿主控件树内（EB1 绑定时相）。
/// root 控件由 Apply 阶段（WinFormApplier 创建 root 实体控件 + Register）产生，故挂载必须在其后（M4 挂载前移验证失败：
/// root 未注册时 AttachRootToHost 入待挂队列且无后续补挂，宿主子控件计数为 0 → MarkMounted 不触发 → Side 物理断言 FAIL）。
/// 宿主/根控件寻址依赖 HostMountService（经 ContainerRegistry 解析宿主 + ControlPool 按 root:{scope} 解析根），
/// 根控件暂未入池时由 HostMountService 入待挂队列，本阶段再 TryAttachPending 自愈补挂。
/// 依赖惰性解析：HostMountService 由 StateServiceCollection 在管线装配后注册进 AppServiceProvider。
/// </summary>
public sealed class RenderMountStage : PipelineStageBase<RenderContext>
{
    public RenderMountStage()
        : base("RenderMountStage", "宿主物理挂载（AttachRootToHost + TryAttachPending）")
    {
    }

    public override bool CanExecute(RenderContext context) => context.PartRender;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        var hostMount = AppServiceProvider.Resolve<HostMountService>();
        if (hostMount == null)
            return Task.CompletedTask; // 宿主服务未装配（非状态管理场景），跳过挂载阶段

        // 全量（RenderScope.All）的唯一展开点：枚举「已注册宿主」的 scope，逐 scope 复用同一条
        // 「取样 → 挂载 → 补挂 → 注册 → 重排 → 取证」序列（具名 scope 只含自身，逐值不变）。
        // 空 scope 不得再退化为 MainLayout——那正是「全量兜底只渲染主布局、且全链无日志」的成因。
        var scopes = ResolveRenderScopes(ctx.Scope, hostMount, out bool universeMissing);
        if (universeMissing)
        {
            // 全量请求却没有任何可寻址宿主：兜底出口不得静默变成零渲染（无落笔必须可判定）。
            JudgmentHub.Publish(JudgmentFact.Fail(
                "render", "scope-all", "render-scope-all-no-host",
                "全量渲染请求（空 scope）未解析到任何已注册宿主的 scope：本次兜底不产生布局重排"));
        }

        // 仅凭 scope 驱动：AttachRootToHost 内部经 Registry 解析宿主（无宿主绑定则安全返回）、
        // 经 ControlPool 按 root:{scope} 解析根控件并物理挂载到宿主。
        // 「本次渲染开始时 root 是否已挂」先取样（全部 scope，先于任何挂载/补挂）：布局结算的唯一因果是
        // 「root 新挂上宿主」，不是「每次渲染」。增量重放（function-executed / visibility-self-heal）时
        // root 早已挂好，结算必然 0 产出——日志 44.058 的第二次结算即此形态。
        var rootAlreadyAttached = new bool[scopes.Count];
        for (int i = 0; i < scopes.Count; i++)
            rootAlreadyAttached[i] = hostMount.IsRootAttached(scopes[i]);

        foreach (var scope in scopes)
            hostMount.AttachRootToHost(scope);

        // 自愈：补挂此前因根控件尚未入池而排队的作用域。
        hostMount.TryAttachPending();

        // Phase 1·反应式布局子系统：挂载后注册宿主 Resize 源——宿主容器拉伸 → 独立布局重算 + 差异投影。
        // 惰性解析 LayoutSubsystem（composition 装配后注册）；宿主为 Form 时 RegisterScope 内部跳过订阅。
        var layoutSubsystem = AppServiceProvider.Resolve<LayoutSubsystem>();

        int hostChildTotal = 0;
        // 挂载判据：逐 scope 判定「本次 root 的 Parent == 宿主」（身份判据），与子控件计数无关。
        bool rootAttachedAll = true;
        // 全量是显式「重做一遍」请求，不是增量重放：已挂 root 的 scope 也必须结算，
        // 否则「声明了重绘但没画」在全量路径上依旧成立（挂载态下 rootAlreadyAttached 恒真 ⇒ 零重排）。
        bool fullRender = RenderScope.IsAll(ctx.Scope);
        for (int i = 0; i < scopes.Count; i++)
        {
            var scope = scopes[i];

            var host = hostMount.ResolveHost(scope);
            if (host != null)
            {
                layoutSubsystem?.RegisterScope(scope, host);
            }

            // R3·首渲挂载后同步 ECS 布局重排（ResolveBasis → RecalculateScope → Project）：
            // root 已挂宿主、宿主真实客户区就绪 → 由 ECS 布局真源写入正确 Bounds。
            // 首次加载即走与宿主 Resize 相同的权威路径，消除「内容 Apply 先于挂载用物理父链换算→多重偏移」缺陷。
            // TabPage 基准由 ContainerBasisResolver 在 ReflowNow 内同步推导（父区扣 inset），无需预先捕获几何缓存。
            // 只在「本次渲染确实新挂了 root」时结算：同一 scope 的后续增量重放不产生新的布局输入，
            // 再结算一次只会得到 updated=0（日志 44.060 实测）并额外付出整趟目标遍历。
            // 例外：全量兜底（fullRender）必须逐 scope 结算——它的语义就是「重做一遍」，空转代价由零产出汇总可见。
            bool layoutSettled = layoutSubsystem != null && (fullRender || !rootAlreadyAttached[i]);
            if (layoutSettled)
            {
                layoutSubsystem!.ReflowNow(scope);
            }

            // 首显回归取证 D1（一次性，Info 级）：证明首轮唯一入口是否真的发生，以及入口时宿主几何是多少。
            FrontEndDrivenLog.Log("LayoutFirstShow_mount", new
            {
                scope = RenderScope.Label(scope),
                partRender = ctx.PartRender,
                host = host == null ? "<null>" : (string.IsNullOrEmpty(host.Name) ? "<unnamed>" : host.Name),
                hostClient = host == null ? "null" : $"{host.ClientSize.Width}x{host.ClientSize.Height}",
                layoutSubsystem = layoutSubsystem == null ? "null" : "ok",
                reflowNowInvoked = layoutSettled,
                rootAlreadyAttached = rootAlreadyAttached[i],
            });

            // R5：宿主物理挂载完成后回填真实子控件数（唯一真值），替代 BuildResult 挂载前预计算（恒为 0）
            // 与 EcsGate 挂载后二次覆盖的双算。全量时逐 scope 求和（无宿主贡献 0）。
            hostChildTotal += hostMount.GetDirectChildCount(scope);
            rootAttachedAll &= hostMount.IsRootAttached(scope);
        }

        ctx.HostActualChildCount = hostChildTotal;
        ctx.RootAttached = rootAttachedAll;

        return Task.CompletedTask;
    }

    /// <summary>
    /// 解析本次渲染要处理的作用域：具名 scope 只含自身；全量（<see cref="RenderScope.All"/>）展开为
    /// 所有「在 <see cref="ContainerRegistry"/> 注册且能解析到宿主」的 scope。
    /// 全量而无宿主可展开时置 <paramref name="universeMissing"/>，由调用方显式落笔（不得静默零渲染）。
    /// </summary>
    private static List<string> ResolveRenderScopes(string requestedScope, HostMountService hostMount, out bool universeMissing)
    {
        if (RenderScope.IsNamed(requestedScope))
        {
            universeMissing = false;
            return new List<string>(1) { requestedScope };
        }

        var scopes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var registry = AppServiceProvider.Resolve<ContainerRegistry>();
        if (registry != null)
        {
            foreach (var handle in registry.GetAll())
            {
                var scope = handle.Id.ScopeId;
                if (RenderScope.IsAll(scope) || !seen.Add(scope))
                    continue;
                if (hostMount.ResolveHost(scope) == null)
                    continue;

                scopes.Add(scope);
            }
        }

        universeMissing = scopes.Count == 0;
        return scopes;
    }
}

/// <summary>
/// 绑定 S5：EventBindingSystem.Update（事件绑定三聚拢点 ①输入→②执行→③输出 Gate）。
/// </summary>
public sealed class RenderBindStage : PipelineStageBase<RenderContext>
{
    private readonly EventBindingSystem _eventBindingSystem;

    public RenderBindStage(EventBindingSystem eventBindingSystem)
        : base("RenderBindStage", "EventBindingSystem.Update（事件绑定三聚拢点）")
    {
        _eventBindingSystem = eventBindingSystem ?? throw new ArgumentNullException(nameof(eventBindingSystem));
    }

    public override bool CanExecute(RenderContext context) => context.PartRender;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        _eventBindingSystem.Update();
        return Task.CompletedTask;
    }
}

/// <summary>
/// 可见性契约断言（M5·结果契约）：渲染后断言物理控件「尺寸>0 && Visible && 与宿主客户区相交」。
/// 失败显式 Warning（Info 常开）——「控件在树但屏幕不可见」的物理侧判据（ECS 侧由 LayoutConvergenceReport 对照）。
/// 2026-08-06 重构（E5→M1）：本阶段仅断言 + 显式告警 + **自愈重渲染经 RenderRequestQueue 入队一次**——
/// 违规时入队（reason=visibility-self-heal），渲染由队列唯一入口（阶段2）接管，不在 stage 内递归调用 ExecuteRenderStage；
/// 时间窗（2s）内同 scope 仅入队一次，防止同步 Drain 期间嵌套渲染递归。
/// </summary>
public sealed class RenderVisibilityCheckStage : PipelineStageBase<RenderContext>
{
    private readonly EntityManager _entityManager;
    private readonly ControlPool _controlPool;

    /// <summary>
    /// 自愈请求节流门（集中管理散落的刷新节流）：每 scope 在 2s 窗口内最多自愈入队一次（防重入重渲染风暴）。
    /// 收敛手写 <c>ConcurrentDictionary&lt;string,long&gt;</c> 节流到通用 <see cref="ThrottleGate"/>（统一窗口/上限/重置）。
    /// </summary>
    private readonly ThrottleGate _selfHealGate = new(1, TimeSpan.FromSeconds(2));

    /// <summary>
    /// 上一轮违规控件 id 集（按 scope 分开；只挂 stage 实例，**非 static** —— 多窗口各自一份，绝不串）。
    /// <para>用于把「本轮违规」拆成三态可分辨的事实：stillViolated（与上轮交集＝还没修好）、
    /// cleared（上轮有本轮无＝自愈真的生效了）。单个 healViolated 既不能证明修了、也不能证明还是那一个。</para>
    /// </summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _lastViolationIds = new(StringComparer.Ordinal);

    public RenderVisibilityCheckStage(EntityManager entityManager, ControlPool controlPool)
        : base("RenderVisibilityCheckStage", "可见性契约断言（Bounds ⊆ 宿主客户区 && 尺寸>0 && Visible）")
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
    }

    public override bool CanExecute(RenderContext context) => context.PartRender;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        // S1·布局应用时相 gate：布局未应用（RenderApplyStage 未执行/未完成）→ 跳过检查并记 Debug，
        // 明确「检查延后」而非误报（消除 7 条 inHost=false 假阴性的时相根因）。
        if (!ctx.LayoutApplied)
        {
            FrontEndDrivenLog.Log("RenderVisibilityCheckStage_skipped_not_applied",
                new { scope = ctx.Scope, reason = "LayoutApplied=false（RenderApplyStage 未执行或未完成）" });
            return Task.CompletedTask;
        }

        var hostMount = AppServiceProvider.Resolve<HostMountService>();
        if (hostMount == null)
            return Task.CompletedTask; // 无宿主服务：跳过（非状态管理场景）

        // 全量渲染的可见性断言按 scope 分账（逐 scope 的断言由该 scope 的具名渲染承担）。
        // 此处显式落一条 Debug：旧实现与「无宿主」共用一个静默 return，使全量兜底看不见自己没做断言。
        if (RenderScope.IsAll(ctx.Scope))
        {
            FrontEndDrivenLog.Log("RenderVisibilityCheckStage_skipped_not_applied",
                new { scope = RenderScope.Label(ctx.Scope), reason = "scope-all：全量渲染不在此阶段断言，逐 scope 由具名渲染承担" });
            return Task.CompletedTask;
        }

        var host = hostMount.ResolveHost(ctx.Scope);
        if (host == null)
            return Task.CompletedTask;

        // 检查时机守卫：宿主无句柄时控件树尚未就位，跳过可见性断言
        if (!host.IsHandleCreated)
            return Task.CompletedTask;
        var ownerForm = host.FindForm();
        if (ownerForm == null || !ownerForm.Visible)
            return Task.CompletedTask;

        // P0·宿主就绪门控：宿主客户区 0×0（宿主与父面板均不可用，基准不可建立）→ 布局未就位，
        // 审计延后记 Debug（不计违规、不自愈），消除「宿主未就位 → inHost=false」假阴性风暴。
        // 与 LayoutConvergencePolicy.ClassifyHost 就绪口径一致（clientReady ∨ parentClientReady）。
        // 宿主一旦就位（窗口显示/尺寸化），host.ClientSize 恢复非零 → 门控放行 → 真实违规照常暴露。
        bool hostReady = (host.ClientSize.Width > 0 && host.ClientSize.Height > 0)
            || (host.Parent is { ClientSize.Width: > 0, ClientSize.Height: > 0 });
        if (!hostReady)
        {
            FrontEndDrivenLog.Log("RenderVisibilityCheckStage_deferred_host_zero_client",
                new { scope = ctx.Scope, host = host.Name ?? "<unnamed>", reason = "host_and_parent_zero_client" });
            return Task.CompletedTask;
        }

        // 已删除「HasUiChanges=false 即跳过」判据：它不覆盖 LayoutProjector 的 Bounds 位移
        // （布局写者不经过 ApplyResult），在「布局动了、属性没动」时会把检查整个跳过——
        // 该门既无法在真越界时变红，又制造「零违规」的假象；按裁决删除，恢复每次布局应用后都断言。

        // S2·坐标换算单一出口：统一经 LayoutCoordinateResolver.ToFormRelative（父链 .Location 累加，不含窗体）——
        // 与重叠检测/位置报告同基准（form 相对），不依赖窗体屏幕定位/控件句柄。
        var hostRect = LayoutCoordinateResolver.ToFormRelative(host);
        int checkedCount = 0;
        int violated = 0;
        int healableViolated = 0;  // 瞬态类「应可见却不可见」（ExpectVisible 违规，父链合法且几何可容纳）——可经重渲染自愈
        int structuralViolated = 0;  // 结构类「应可见却不可见」（父链非法/几何永久越界）——重渲染永不可修，升 Error 提示人工修配置
        int structuralParentChain = 0;   // 结构类明细：父链非法/孤立
        int structuralExtent = 0;        // 结构类明细：控件自身尺寸超过宿主客户区（几何永久越界）
        var currentViolationIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entity in _entityManager.GetEntities<ControlInfoComponent>())
        {
            // scope 过滤
            if (!_entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComp)
                || scopeComp.Scope != ctx.Scope)
            {
                continue;
            }

            var control = _controlPool.GetControl(entity);
            if (control == null || control.IsDisposed || ReferenceEquals(control, host))
                continue;

            checkedCount++;

            var controlRect = LayoutCoordinateResolver.ToFormRelative(control);
            bool inHost = hostRect.IntersectsWith(controlRect);
            bool sizeOk = control.Width > 0 && control.Height > 0;
            bool visibleOk = control.Visible;

            // 可见性语义分类校验（替代逐类硬编码豁免）：
            //   ExpectVisible → 要求 Visible=true 且尺寸>0 且 inHost（真违规 → 触发自愈）
            //   SemanticHidden → 合法隐藏（Tab 非选中页），仅断言尺寸/位置，不触发自愈
            //   DeferredHidden → 生命周期空载态（空容器 0x0 合法），仅断言未溢出，不触发自愈
            var intent = ResolveVisibilityIntent(entity, control);
            bool pass = intent switch
            {
                VisibilityIntent.ExpectVisible => sizeOk && visibleOk && inHost,
                VisibilityIntent.SemanticHidden => sizeOk && inHost,
                VisibilityIntent.DeferredHidden => inHost || (control.Width == 0 && control.Height == 0),
                _ => false
            };

            if (intent != VisibilityIntent.ExpectVisible)
            {
                FrontEndDrivenLog.Log("VisibilityContract_semantic_exempt",
                    new { scope = ctx.Scope, controlName = control.Name, intent = intent.ToString() });
            }

            if (pass)
                continue;

            violated++;
            // 违规控件 id（= Name；无名控件带父名与类型）：三态差集的唯一键。
            var violationId = string.IsNullOrEmpty(control.Name)
                ? $"{control.GetType().Name}@{control.Parent?.Name}"
                : control.Name;
            currentViolationIds.Add(violationId);
            bool isStructural = false;
            if (intent == VisibilityIntent.ExpectVisible)
            {
                // M5 根因门：区分「瞬态（可自愈）」与「结构（不可自愈，需人工修配置）」。
                // 结构类判据见 VisibilityViolationClassifier：父链非法/孤立，或控件自身尺寸超过宿主客户区
                // （几何永久越界，重渲染只会复现同一声明尺寸）。
                var kind = ClassifyViolation(control, host);
                isStructural = VisibilityViolationClassifier.IsStructural(kind);
                if (isStructural)
                {
                    structuralViolated++;
                    if (kind == VisibilityViolationKind.ExtentExceedsHost)
                        structuralExtent++;
                    else
                        structuralParentChain++;
                }
                else
                {
                    healableViolated++;
                }
            }

            string ecsLayout = "?";
            if (_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var cl))
                ecsLayout = $"({cl.Left},{cl.Top},{cl.Width}x{cl.Height})";

            FrontEndDrivenLog.Log("VisibilityContract_violated",
                new
                {
                    scope = ctx.Scope,
                    controlName = control.Name,
                    intent = intent.ToString(),
                    size = $"{control.Width}x{control.Height}",
                    visible = control.Visible,
                    inHost,
                    // M5 根因门：结构类（父链非法/孤立，不可自愈）标记，供日志甄别
                    isStructural = isStructural,
                    parent = control.Parent?.Name,
                    // S1 诊断：补打实际 Left/Top + host 尺寸，使「布局未应用 vs 真违规」可判定
                    actualLeft = control.Left,
                    actualTop = control.Top,
                    hostSize = $"{hostRect.Width}x{hostRect.Height}",
                    hostRect = hostRect.ToString(),
                    controlRect = controlRect.ToString(),
                    ecsLayout
                });
        }

        // ── 三态差集（按 scope 保存上一轮违规 id 集，只在本 stage 实例内）──
        // violated = 本轮违规数；stillViolated = 与上轮交集（还没修好）；cleared = 上轮有本轮无（真的消除了）。
        var scopeKey = ctx.Scope ?? string.Empty;
        var previousIds = _lastViolationIds.TryGetValue(scopeKey, out var lastIds) ? lastIds : null;
        var stillViolated = 0;
        var cleared = 0;
        if (previousIds is not null)
        {
            var intersection = new HashSet<string>(currentViolationIds, StringComparer.Ordinal);
            intersection.IntersectWith(previousIds);
            stillViolated = intersection.Count;

            var disappeared = new HashSet<string>(previousIds, StringComparer.Ordinal);
            disappeared.ExceptWith(currentViolationIds);
            cleared = disappeared.Count;
        }

        _lastViolationIds[scopeKey] = currentViolationIds;

        // E04：可见性结论进入结果契约（此前只有日志，Succeeded/事务提交对它不敏感）。
        ctx.VisibilityViolatedCount = violated;
        ctx.VisibilityStructuralViolatedCount = structuralViolated;

        if (violated > 0)
        {
            FrontEndDrivenLog.Log("VisibilityContract_summary_violated",
                new { scope = ctx.Scope, checkedCount, violated, stillViolated, cleared, structuralViolated });

            // M5 根因门：结构类违规（父链非法/孤立，如 tabpage 无 TabControl 宿主）——
            // 重渲染永不可修，**不自愈**，升 Error 标 config-error，提示人工修配置。
            if (structuralViolated > 0)
            {
                FrontEndDrivenLog.Log("VisibilityContract_summary_structural",
                    new
                    {
                        scope = ctx.Scope,
                        checkedCount,
                        structuralViolated,
                        note = "结构类违规不自愈（父链非法=" + structuralParentChain
                            + ", 尺寸越界=" + structuralExtent
                            + "）：父链非法/孤立或控件自身尺寸超过宿主客户区，重渲染永不修复，请检查配置结构（config-error）"
                    });

                // F-07/U-4：结构违规 = Abort 候选。默认 shadow（只红不拦），
                // SURFACE_STRUCTURAL_ENFORCE=1 才翻 enforce（旧配置越界时先修配置，避免直接起不来）。
                if (StructuralEnforceEnabled())
                {
                    throw new InvalidOperationException(
                        $"可见性契约结构类违规 {structuralViolated} 项（父链非法={structuralParentChain}, "
                        + $"尺寸越界={structuralExtent}, scope={ctx.Scope}）：重渲染不可修，启动中止。");
                }
            }

            // M1·可见性自愈接通：仅「瞬态类」（ExpectVisible 违规且父链合法，布局/时序未就位）才请求自愈——
            // 语义隐藏（SemanticHidden）/ 生命周期态（DeferredHidden）属合法状态，不触发多余重渲染；
            // 结构类（VisibilityViolationClassifier 判定）不入队自愈（重渲染无法修复）。
            // 时间窗防重入：2s 内同 scope 仅入队一次（E5 承诺项，由 TryRequestSelfHeal 拦截）。
            // 结构类违规存在时整 scope 不自愈：结构缺陷重渲染永不修复，自愈只会形成「报警 → 重渲染 → 再报警」放大回路。
            if (healableViolated > 0 && structuralViolated == 0 && TryRequestSelfHeal(ctx.Scope))
            {
                var renderQueue = AppServiceProvider.Resolve<RenderRequestQueue>();
                if (renderQueue != null)
                {
                    renderQueue.Enqueue(ctx.Scope, "visibility-self-heal");
                    FrontEndDrivenLog.Log("VisibilityContract_self_heal_requested",
                        new { scope = ctx.Scope, violated, stillViolated, healableViolated });
                }
            }
        }
        else if (checkedCount > 0)
        {
            // cleared>0 = 上一轮有、本轮无：自愈/布局就位真的生效了（不再用"没再报"这种间接推断）。
            FrontEndDrivenLog.Log("VisibilityContract_ok",
                new { scope = ctx.Scope, checkedCount, cleared });
        }
        else
        {
            // 零覆盖 ≠ 全部通过：scope 名写错 / 实体无 ScopeComponent / 控件未入 ControlPool 时
            // 本轮没有断言任何控件，必须与「检查通过」可区分。
            FrontEndDrivenLog.Log("VisibilityContract_zero_coverage",
                new
                {
                    scope = ctx.Scope,
                    reason = "scope 内无可断言控件（scope 名/ScopeComponent/ControlPool 映射可能失配），本轮未做可见性断言"
                });
        }

        return Task.CompletedTask;
    }

    /// <summary>自愈请求节流：时间窗（2s）内同 scope 仅首次违规请求自愈，后续违规不再重复入队。</summary>
    private bool TryRequestSelfHeal(string scope)
        => _selfHealGate.TryEnter(scope);

    /// <summary>结构违规 enforce 开关（默认 shadow：只记 Error 不拦截）。</summary>
    private static bool StructuralEnforceEnabled()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_STRUCTURAL_ENFORCE");
        if (string.IsNullOrEmpty(raw)) return false;
        return raw.Equals("1", StringComparison.OrdinalIgnoreCase)
               || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
               || raw.Equals("on", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 可见性语义判定（替代逐一硬编码豁免）：把「物理不可见」分类为语义意图，校验器按意图走不同断言分支。
    /// 优先级：Tab 运行时结构语义 &gt; 生命周期态(空容器) &gt; 配置声明(VisibilitySemanticsComponent) &gt; 默认 ExpectVisible。
    /// </summary>
    private VisibilityIntent ResolveVisibilityIntent(Entity entity, Control control)
    {
        // 1) Tab 运行时结构语义：位于 TabControl 非选中 TabPage（含子树）→ SemanticHidden；
        //    选中页由 TabControl.SelectedTab 逐帧判定，不依赖配置时点。
        if (IsInNonSelectedTabPage(control))
            return VisibilityIntent.SemanticHidden;

        // 1b) 选中页但宿主尚未 realize（TabControl 未建句柄）→ 瞬态：物理 Visible 尚未被选中语义生效，
        //     判 SemanticHidden 而非 ExpectVisible 违规，避免「选中页但未显示完成」被自愈误报。
        if (control is TabPage selectedPage
            && selectedPage.Parent is TabControl selectedTab
            && ReferenceEquals(selectedPage, selectedTab.SelectedTab)
            && !selectedTab.IsHandleCreated)
        {
            return VisibilityIntent.SemanticHidden;
        }

        // 2) 生命周期态（InitialStateNullity 消费）：EcsConfigContainer 空载时 0x0 为合法初始态 → DeferredHidden。
        if (control is EcsConfigContainer container && !container.IsLoaded)
            return VisibilityIntent.DeferredHidden;

        // 3) 配置声明语义（扩展点，Phase ② 由 config hiddenSemantics 填充）：组件存在则以其为准。
        if (_entityManager.TryGetComponent<VisibilitySemanticsComponent>(entity, out var sem))
            return sem.Intent;

        // 4) 继承性不可见：自身「应可见」但父链上有一层不可见（宿主/面板未显示）——这是父的合法状态，
        //    不是逐控件违规（实测 5 条违规里 4 条是 startPanel 的子控件）。放在配置语义之后，
        //    显式声明仍优先；缺省时才把「继承自父的不可见」判为语义隐藏而非缺陷。
        if (HasHiddenAncestor(control))
            return VisibilityIntent.SemanticHidden;

        // 5) 默认
        return VisibilityIntent.ExpectVisible;
    }

    /// <summary>
    /// 父链（含宿主及更上层）是否存在不可见的一层。WinForms 的 <see cref="Control.Visible"/> 在有句柄时
    /// 等于 IsWindowVisible（含祖先），故子控件报 visible=false 常常只是「继承父的不可见」而非自身缺陷。
    /// </summary>
    private static bool HasHiddenAncestor(Control control)
    {
        for (var node = control.Parent; node != null; node = node.Parent)
        {
            if (!node.Visible)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 位于 TabControl 非选中 TabPage（含其后代）判定：回溯父链，命中未选中 TabPage 即 true。
    /// </summary>
    private static bool IsInNonSelectedTabPage(Control control)
    {
        var child = control;
        var node = control.Parent;
        while (node != null)
        {
            if (node is TabControl tabControl && child is TabPage page)
                return !ReferenceEquals(page, tabControl.SelectedTab);
            child = node;
            node = node.Parent;
        }
        return false;
    }

    /// <summary>
    /// M5 根因门·结构类违规判定：把物理事实喂给 <see cref="VisibilityViolationClassifier"/>，
    /// 由纯判据区分「结构类（重渲染永不可修）」与「瞬态类（可自愈）」。
    /// 结构类 = 父链非法/孤立，或控件自身尺寸超过宿主客户区（几何永久越界）。
    /// </summary>
    private static VisibilityViolationKind ClassifyViolation(Control control, Control host)
    {
        if (control == null || control.IsDisposed)
            return VisibilityViolationKind.Transient;

        bool isTabPage = control is TabPage;

        return VisibilityViolationClassifier.Classify(
            hasParent: control.Parent != null,
            isTabPage: isTabPage,
            tabPageHasTabControlHost: isTabPage && HasTabControlAncestor(control),
            controlWidth: control.Width,
            controlHeight: control.Height,
            hostClientWidth: host.ClientSize.Width,
            hostClientHeight: host.ClientSize.Height);
    }

    /// <summary>TabPage 父链向上是否命中 TabControl 宿主（配置误嵌套的判据）。</summary>
    private static bool HasTabControlAncestor(Control control)
    {
        for (var node = control.Parent; node != null; node = node.Parent)
        {
            if (node is TabControl)
                return true;
        }

        return false;
    }
}