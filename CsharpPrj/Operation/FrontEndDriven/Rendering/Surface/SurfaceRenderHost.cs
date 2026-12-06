#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.HtmlViewerBridge.Surface;
using FrontEndDriven.Surface;
using FrontEndDriven.WinForms.Applier;
using FrontEndDriven.WinForms.Paint;
using FrontEndDriven.WinForms.Paint.Carrier.Planning;
using FrontEndDriven.WinForms.Projector;
using Share.Conversation.Rendering;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Gather;
using Share.Conversation.Rendering.Surface.Selection;
using Share.SurfacePaint.Appearance;
using Share.SurfacePaint;
using Share.SurfacePaint.Materials;
using UiBackend.Abstractions;
using SurfaceProgram = Share.Conversation.Rendering.Surface.SurfaceProgram;

namespace FrontEndDriven.SurfaceRender;

/// <summary>一次载体渲染的产物（计划 + 类型化载体产物 + 可见降级清单）。</summary>
public sealed record SurfaceRenderResult(
    RenderPlan Plan,
    RenderArtifact Artifact,
    IReadOnlyList<string> Failures);

/// <summary>宿主提供的渲染声明闭包（不含任何载体/日志词表）。</summary>
/// <param name="Declarations">声明闭包（UI/映射/字段/呈现/kind 字段 + 行事实名/强调规则）。</param>
/// <param name="Surface">表面程序声明（载体计划解析输入；未声明 ⇒ Empty）。</param>
/// <param name="Failures">声明装配期已可见的失败清单（禁静默）。</param>
public sealed record SurfaceRenderDeclarations(
    SurfaceDeclarations Declarations,
    SurfaceProgramDeclaration Surface,
    IReadOnlyList<string> Failures);

/// <summary>
/// 载体渲染宿主的诊断端口：Frame 只发语义事件，宿主映射到自己的 msgId/字段集。
/// </summary>
public interface ISurfaceRenderHostObserver
{
    /// <summary>声明闭包装配失败（可见降级，调用方按不可用处理）。</summary>
    void OnDeclarationsFailed(string message);

    /// <summary>WinForms 外观接线跳过（保持上一次快照）。</summary>
    void OnWinFormsSkinSkipped(string reason, long retainedRevision, bool retainedEnabled);

    /// <summary>WinForms 外观接线失败（已回滚本次发布）。</summary>
    void OnWinFormsSkinFailed(string message, bool rolledBack, long retainedRevision);
}

/// <summary>
/// 载体渲染宿主的宿主端口（唯一注入点 = <see cref="SurfaceRenderHost.Configure"/>）：
/// 声明来源、选择视图键、资源根与诊断词表全部由宿主提供，机制侧零 <c>Agent.*</c> 引用。
/// </summary>
public interface ISurfaceRenderHostContext
{
    /// <summary>表面选择视图键（声明面键；宿主提供，Frame 不写死）。</summary>
    string SelectionViewId { get; }

    /// <summary>资源根（资产 <c>src</c> 的相对基准；空 ⇒ 关闭磁盘装载）。</summary>
    string AssetRoot { get; }

    /// <summary>取当前渲染声明闭包（禁止在宿主声明 Lazy 值工厂内回读）。</summary>
    SurfaceRenderDeclarations ReadDeclarations();

    /// <summary>诊断端口（宿主实现；非空）。</summary>
    ISurfaceRenderHostObserver Observer { get; }
}

/// <summary>HTML 载体产物：节点树为根（<c>Node</c> 即载体根；禁再暴露同义 <c>Root</c> 别名）。</summary>
internal sealed record NodeRenderArtifact(
    UiNode Node, RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);

/// <summary>WinForms 载体产物（宿主侧形态；不进 Share，避免 Share→FrontEndDriven 反向依赖）。</summary>
internal sealed record WinFormsRenderArtifact(
    WinFormSnapshot Snapshot, RenderPlan Plan, RenderDiagnostics Diagnostics, IReadOnlyList<string> Failures)
    : RenderArtifact(Plan, Diagnostics, Failures);

/// <summary>
/// 载体渲染宿主（**聚拢点 B 的消费者**）：声明闭合 → 合成（唯一实现）→ 载体投影 → 出口票据。
/// <para>
/// 说明：Gather 的 stage 依赖只表达执行序、不传值（<c>IGatherProducer</c> 只收 need），
/// 故「合成」由本宿主在取数之后执行一次（唯一 compose 实现 = <see cref="FrameComposer"/>），
/// 各载体只做投影（纯函数）。
/// </para>
/// <para>宿主差异（声明来源、选择视图键、资源根、诊断词表）全部经 <see cref="ISurfaceRenderHostContext"/> 注入；
/// 本类零 <c>Agent.*</c> 引用。</para>
/// </summary>
public static class SurfaceRenderHost
{
    /// <summary>载体 id（声明面 carrier 键）。</summary>
    public const string HtmlCarrier = "html";
    public const string WinFormsCarrier = "winforms";
    public const string TextCarrier = "text";
    public const string HeadlessCarrier = "headless";

    private static ISurfaceRenderHostContext? _context;

    /// <summary>未注册事实的可见化门闩（进程内只发一条）。</summary>
    private static int _unboundLogged;

    /// <summary>重复注册事实的可见化门闩（只对「不同实例被忽略」记一条）。</summary>
    private static int _duplicateLogged;

    /// <summary>宿主端口注册（幂等，首次胜；须在任何渲染调用之前完成）。</summary>
    public static void Configure(ISurfaceRenderHostContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var current = Interlocked.CompareExchange(ref _context, context, null);
        if (current is null || ReferenceEquals(current, context)) return;

        // 首次胜语义不变；不同实例被忽略是装配缺陷 ⇒ 可见化（同实例重复注册保持静默）。
        if (Interlocked.Exchange(ref _duplicateLogged, 1) == 0)
        {
            FrontEndDrivenLog.Log(
                "surface-render-host-context-duplicate", new { sameInstance = false });
        }
    }

    /// <summary>
    /// 宿主端口单一读取出口（**所有入口共用**）：未注册 ⇒ 发一条可见事实并返回 false，
    /// 调用方按各自契约做同一降级（null / Empty / no-op），禁再各自 catch 异常。
    /// </summary>
    /// <param name="context">已注册的宿主端口（false 时为 null）。</param>
    private static bool TryGetContext([NotNullWhen(true)] out ISurfaceRenderHostContext? context)
    {
        context = Volatile.Read(ref _context);
        if (context is not null) return true;

        if (Interlocked.Exchange(ref _unboundLogged, 1) == 0)
        {
            FrontEndDrivenLog.Log(
                "surface-render-host-context-unbound", new { caller = nameof(SurfaceRenderHost) });
        }

        return false;
    }

    /// <summary>载体管线（**唯一生产路径**：合成 → 载体投影；新增载体 = 注册一行）。</summary>
    /// <remarks>家族路径（scene 等）共用**同一**管线实例与同一 <c>ProjectionHost</c>：禁另建宿主。</remarks>
    private static readonly SurfaceRenderPipeline Pipeline = BuildPipeline();

    private static SurfaceRenderPipeline BuildPipeline()
        => new SurfaceRenderPipeline()
            .Register(HtmlCarrier, declarations => new HtmlSurfaceBackend(declarations.Map, HtmlCarrier, declarations.Ui, surface: declarations.Resolved))
            .Register(TextCarrier, declarations => new TextSurfaceBackend(declarations.Map, TextCarrier, declarations.Ui))
            .Register(WinFormsCarrier, declarations => new WinFormsSurfaceBackend(declarations.Map, WinFormsCarrier, declarations.Ui, surface: declarations.Resolved))
            .Register(HeadlessCarrier, declarations => new HeadlessSurfaceBackend(declarations.Ui));

    /// <summary>载体产物 → 类型化产物（唯一转换点；载体产物形态不泄漏为 object?）。</summary>
    private static RenderArtifact ToRenderArtifact(
        string carrier, SurfacePipelineResult result, IReadOnlyList<string> failures)
        => result.Artifact switch
        {
            UiNode node => new NodeRenderArtifact(node, result.Plan, result.Plan.Diagnostics, failures),
            WinFormSnapshot snapshot => new WinFormsRenderArtifact(snapshot, result.Plan, result.Plan.Diagnostics, failures),
            string text when string.Equals(carrier, HeadlessCarrier, StringComparison.Ordinal)
                => new HeadlessRenderArtifact(text, result.Plan, result.Plan.Diagnostics, failures),
            string text => new TextRenderArtifact(text, result.Plan, result.Plan.Diagnostics, failures),
            // 家族路径（scene 等）的唯一产物形态：载荷由家族纯投影给出，禁落空态丢弃。
            _ => new FamilyRenderArtifact(carrier, result.Artifact, result.Plan, result.Plan.Diagnostics, failures),
        };

    /// <summary>
    /// 家族路径渲染（**同一宿主实例**）：调用方已合成计划，载体由唯一注册表解析。
    /// <para>折叠键随上下文传递；折叠本身已在计划内由唯一实现 <c>FoldPlanner</c> 完成。</para>
    /// </summary>
    /// <param name="family">家族名（scene 等；= 注册键）。</param>
    /// <param name="plan">已合成的渲染计划。</param>
    /// <param name="foldViewKey">折叠视图键（仅入上下文供下游诊断）。</param>
    public static SurfaceRenderResult? Render(
        string family, RenderPlan plan, string? foldViewKey = null)
    {
        var result = Pipeline.RenderFamily(family, plan, foldViewKey);
        if (result is null) return null;

        var failures = new List<string>();
        if (TryGetContext(out var context))
        {
            try
            {
                failures.AddRange(context.ReadDeclarations().Failures);
            }
            catch (Exception ex)
            {
                context.Observer.OnDeclarationsFailed(ex.Message);
            }
        }

        failures.AddRange(result.Failures);
        return new SurfaceRenderResult(result.Plan, ToRenderArtifact(family, result, failures), failures);
    }

    /// <summary>登记家族载体（唯一注册面；幂等）。</summary>
    /// <param name="family">家族键（= 载体 id）。</param>
    /// <param name="projector">计划 → 产物（纯函数）。</param>
    public static void RegisterFamily(string family, Func<RenderPlan, object?> projector)
        => Pipeline.RegisterFamily(family, projector);

    /// <summary>合成计划（家族路径共用；折叠由唯一实现 <c>FoldPlanner</c> 完成）。</summary>
    /// <param name="items">渲染项（源序）。</param>
    /// <param name="policy">帧语义策略（可空）。</param>
    /// <param name="fold">折叠策略（**由调用方本拍求值一次**；本层禁再解析视图键）。</param>
    /// <param name="viewKey">视图键（进计划指纹）。</param>
    public static RenderPlan? Compose(
        IReadOnlyList<ConversationRenderItem> items, FramePolicy? policy,
        FoldPolicy? fold, string viewKey)
    {
        var declarations = DeclarationsForCompose();
        if (declarations is null) return null;
        return SurfaceRenderPipeline.Compose(items, policy, declarations, viewKey, fold, 0, false);
    }

    /// <summary>合成计划（含聚类阈值；概览计数与展示共用同一阈值口径）。</summary>
    /// <param name="items">渲染项（源序，已按视角过滤）。</param>
    /// <param name="policy">帧语义策略（可空）。</param>
    /// <param name="fold">折叠策略（本拍求值一次）。</param>
    /// <param name="viewKey">视图键。</param>
    /// <param name="cluster">聚类声明（空聚类 ⇒ 不启用阈值折叠）。</param>
    public static RenderPlan? Compose(
        IReadOnlyList<ConversationRenderItem> items, FramePolicy? policy,
        FoldPolicy? fold, string viewKey, ClusterSpec cluster)
    {
        var declarations = DeclarationsForCompose();
        if (declarations is null) return null;
        return SurfaceRenderPipeline.Compose(
            items, policy, declarations, viewKey, fold, 0, false,
            cluster.CollapseAt, cluster.BytesAt,
            cluster.IsDeclared ? cluster.DefaultOpen : null);
    }

    /// <summary>
    /// 合并当前载体在全部表面视图上的解析结果（容器键去重，声明序优先）。
    /// <para>渲染视图键（render-surface-*）与表面视图键（history/task/node）不同坐标：M4a 以容器键寻址，故合并后按 Id 去重。</para>
    /// </summary>
    public static ResolvedSurface? ResolveForCarrier(
        string carrier,
        SurfaceProgramDeclaration? declaration = null)
    {
        if (!TryGetContext(out var context)) return null;
        try
        {
            declaration ??= context.ReadDeclarations().Surface;
            return ResolveCarrierMerged(context, carrier, declaration);
        }
        catch (Exception ex)
        {
            // 可见降级：解析失败保留既有调用路径（null），但事实必须可见（禁静默）。
            FrontEndDrivenLog.Log(
                "surface-render-host-resolve-failed", new { carrier, message = ex.Message });
            return null;
        }
    }

    /// <summary>当前载体在全部表面视图上的聚拢产物（HTML 侧消费；含令牌与角色槽）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="declaration">表面声明（可空 ⇒ 当前聚拢结果）。</param>
    public static SurfacePlanBundle ResolvePlanForCarrier(
        string carrier,
        SurfaceProgramDeclaration? declaration = null)
    {
        if (!TryGetContext(out var context)) return SurfacePlanBundle.Empty;
        declaration ??= context.ReadDeclarations().Surface;
        return ResolvePlan(context, carrier, declaration);
    }

    /// <summary>载体合并视图：唯一解析路径 = <see cref="SurfacePlanBuilder.Build"/> 的 Views 派生。</summary>
    private static ResolvedSurface? ResolveCarrierMerged(
        ISurfaceRenderHostContext context, string carrier, SurfaceProgramDeclaration? declaration)
    {
        if (declaration is null || !declaration.IsDeclared) return null;
        return ResolvePlan(context, carrier, declaration).Merged();
    }

    private static SurfacePlanBundle ResolvePlan(
        ISurfaceRenderHostContext context, string carrier, SurfaceProgramDeclaration? declaration)
    {
        if (declaration is null || !declaration.IsDeclared) return SurfacePlanBundle.Empty;

        var program = SurfaceProgram.From(declaration);
        var selection = SurfaceSelectionProvider.Current.Select(context.SelectionViewId, carrier);
        return SurfacePlanBuilder.Build(
            program,
            carrier,
            selection,
            decisions: static () => UiSurfaceDecisionAccess.Current,
            inputFacts: SurfacePlanInputFacts.FromHostFacts(
                null,
                declarationFingerprint: program.Fingerprint,
                catalogRevision: SurfaceMaterialCatalog.Revision,
                pageRevision: PageColorSource.Revision));
    }

    /// <summary>
    /// HTML 渲染声明闭包（载体面）：聚拢结果 → 管线声明（可空 = 未装配/异常 ⇒ 旧投影器路径）。
    /// <para>装配期不可用不得抛出到渲染器构造点（可见降级优先）。</para>
    /// </summary>
    public static SurfaceDeclarations? DeclarationsForHtml()
        => DeclarationsForCarrier(HtmlCarrier);

    /// <summary>
    /// 合成用声明闭包（不含载体解析）：只返回声明本体，`Resolved` 保持 null。
    /// <para>Compose 只消费 <see cref="SurfaceDeclarations.ComposerOptions"/>；在此求值载体表面会把
    /// 「合成一次」放大成「合成 + 载体全视图解析」（R6/R7 的重复计算）。</para>
    /// </summary>
    public static SurfaceDeclarations? DeclarationsForCompose()
    {
        if (!TryGetContext(out var context)) return null;
        try
        {
            return context.ReadDeclarations().Declarations;
        }
        catch (Exception ex)
        {
            context.Observer.OnDeclarationsFailed(ex.Message);
            return null;
        }
    }

    /// <summary>载体面声明闭包（含 <c>Resolved</c>）：唯一载体解析入口。</summary>
    /// <param name="carrier">载体 id。</param>
    public static SurfaceDeclarations? DeclarationsForCarrier(string carrier)
    {
        if (!TryGetContext(out var context)) return null;
        try
        {
            var set = context.ReadDeclarations();
            return set.Declarations with { Resolved = ResolveCarrierMerged(context, carrier, set.Surface) };
        }
        catch (Exception ex)
        {
            // 可见降级：异常入宿主诊断 + 调用方按「声明不可用」判 ⊥（禁静默 null 冒充未装配）。
            context.Observer.OnDeclarationsFailed(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// WinForms 外观接线（**唯一装配点**）：winforms 载体解析 → 材质目录 → 资源根 → owner-draw 开关。
    /// <para>声明不可用 ⇒ 跳过本次接线并保持上一次快照（回落上一次的着色状态，零回归）；
    /// 异常 ⇒ 只回滚本次发布，不清空全局目录；两者均可见化。</para>
    /// </summary>
    /// <param name="declaration">已解析的表面程序；显式传入以避免在声明值工厂内回读宿主聚合值（Lazy 重入）。</param>
    public static void EnsureWinFormsSkin(SurfaceProgramDeclaration? declaration = null)
    {
        // 未注册 = 组合根缺陷：与其它入口同一出口（一条可见事实 + no-op），
        // 禁让异常穿出到主题侧的通用 catch（会被误归因为主题绑定失败）。
        if (!TryGetContext(out var context)) return;

        // 本次写入前的整份快照（失败路径只回滚自己这一份，绝不清空全进程目录）。
        var priorPublication = SurfaceMaterialCatalog.Current;
        var published = false;
        try
        {
            declaration ??= context.ReadDeclarations().Surface;
            var resolved = ResolveCarrierMerged(context, WinFormsCarrier, declaration);
            if (resolved is null || resolved.Containers.Count == 0)
            {
                // 单写入口纪律：本根「无声明」≠ 全进程「无材质」。失败即保持上一次快照，只做可见化。
                context.Observer.OnWinFormsSkinSkipped(
                    resolved is null ? "declaration-unresolved" : "no-containers",
                    SurfaceMaterialCatalog.Revision,
                    SurfaceAppearanceSwitch.IsInstalled);
                return;
            }

            // 容器目录由单一实现构建（与装配器同一规则）：禁在此重写一遍键规则。
            var byKey = SurfaceMaterialIndex.Build(resolved.Containers);

            // 单写入口（P3）：本根只换绘制容器目录，其余面（属性通道/族槽/全局/页面底色）原样保留。
            // 整份快照一次发布 ⇒ 不会留下「容器已换、族槽仍旧」的半发布，也不会清掉装配器的属性通道。
            SurfaceMaterialCatalog.Publish(new SurfaceMaterialPublication(
                Containers: byKey,
                PropertyContainers: SurfaceMaterialCatalog.SnapshotProperty,
                FamilyDraw: SurfaceFamilyMaterialIndex.Build(
                    SurfaceControlFamilyRegistry.Families, SurfaceMaterialCatalog.FamilyDraw),
                FamilyProperty: SurfaceFamilyMaterialIndex.Build(
                    SurfaceControlFamilyRegistry.Families, SurfaceMaterialCatalog.FamilyProperty),
                Global: SurfaceMaterialCatalog.Global,
                GlobalProperty: SurfaceMaterialCatalog.GlobalProperty,
                PageBackground: SurfaceMaterialCatalog.PageBackground));
            published = true;

            // 资源根 = 宿主声明的共享资源根（asset src 相对基准）；空 ⇒ 关闭磁盘装载（由宿主可见化）。
            var assetRoot = context.AssetRoot;
            if (!string.IsNullOrWhiteSpace(assetRoot))
            {
                SkinPaintEngine.ConfigureAssetRoot(assetRoot);
            }
        }
        catch (Exception ex)
        {
            // 只回滚本次写入（已发布则恢复上一次快照），不清空全局目录。
            var rolledBack = published;
            if (rolledBack)
            {
                SurfaceMaterialCatalog.Publish(priorPublication);
            }

            context.Observer.OnWinFormsSkinFailed(
                ex.Message, rolledBack, SurfaceMaterialCatalog.Revision);
        }
    }
}



