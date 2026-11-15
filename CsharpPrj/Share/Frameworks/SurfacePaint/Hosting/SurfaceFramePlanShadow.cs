#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint.FramePlan;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 帧计划影子账（F0 过渡件）：**只记录、不消费、不改绘制结论**。
/// <para>开关：环境变量 <c>SURFACE_FRAME_PLAN_SHADOW</c>。取值 = 输出目录；取 <c>1/true/on</c> 时落到
/// <c>AppContext.BaseDirectory\frame-plan-shadow</c>；空/0/false/off = 关闭（默认，零行为变化）。</para>
/// <para>用途：在接入 L2 Planner 之前，逐卡冻结现状 {slot, materialId, tier, rendered, reason}，
/// 供「face==null 的卡在影子中必须有原因」对账。写盘失败只计数（不吞成正常态、也不打断合成）。</para>
/// </summary>
public static class SurfaceFramePlanShadow
{
    private const string SwitchName = "SURFACE_FRAME_PLAN_SHADOW";

    private static readonly object SyncRoot = new();
    private static readonly Lazy<string?> Directory = new(ResolveDirectory, LazyThreadSafetyMode.ExecutionAndPublication);
    private static long _records;
    private static long _writeFailures;
    private static long _planFailures;

    /// <summary>影子是否启用。</summary>
    public static bool Enabled => Directory.Value is not null;

    /// <summary>已写记录数（进程级累计）。</summary>
    public static long Records => Interlocked.Read(ref _records);

    /// <summary>写盘失败次数（进程级累计；只作可见化，不改变合成）。</summary>
    public static long WriteFailures => Interlocked.Read(ref _writeFailures);

    /// <summary>计划构建失败次数（进程级累计；影子是旁证，构建失败只可见化，不改变合成）。</summary>
    public static long PlanFailures => Interlocked.Read(ref _planFailures);

    /// <summary>记录一张已产面（成功或失败）的卡：写入真实帧计划结论（steps/stepCount/reason/fingerprint）。</summary>
    /// <param name="request">本卡后端请求（含槽/计划/窗口）。</param>
    /// <param name="composition">宿主合成能力（能力协商的唯一输入）。</param>
    /// <param name="rendered">最终是否出像素。</param>
    /// <param name="kind">最终出像素的后端。</param>
    /// <param name="reason">失败原因（成功 ⇒ 空串）。</param>
    public static void Record(
        SurfaceBackendRequest request, SurfaceCompositionCapability composition,
        bool rendered, SurfaceBackendKind kind, string reason)
    {
        if (!Enabled) return;

        var slot = request.Decor.MaterialSlot;
        var resolution = request.Plan.FaceResolutions.Of(slot);
        var plan = TryBuild(request, composition, kind, out var facePlan, out var planFailure);
        Write(new
        {
            window = request.WindowId,
            view = resolution?.View ?? string.Empty,
            slot,
            card = request.Card.Key,
            depth = request.Decor.Depth,
            materialId = resolution?.Plan.MaterialId ?? string.Empty,
            tier = resolution?.Plan.Tier.TierId ?? string.Empty,
            tierState = resolution?.Plan.TierState.ToString() ?? string.Empty,
            planReason = facePlan?.Reason ?? resolution?.Reason ?? string.Empty,
            rendered,
            backend = kind.ToString(),
            reason,
            inherited = false,
            stepCount = facePlan?.Steps.Count ?? 0,
            steps = StepsOf(facePlan),
            fingerprint = plan?.Fingerprint ?? string.Empty,
            planIssues = plan?.Issues.Count ?? 0,
            planFailure = planFailure ?? string.Empty,
            // 背板事实（B0）：影子必须能区分「无来源」与「来源不可采样」，否则 E5 无法归因。
            backdropAvailable = request.Backdrop is { Available: true },
            backdropKind = request.Backdrop?.Kind.ToString() ?? "none",
            backdropReason = request.Backdrop?.Reason ?? string.Empty,
        });
    }

    /// <summary>记录一张继承卡（不产面；像素来自父面）。</summary>
    /// <param name="plan">计划产物（取逐面结论）。</param>
    /// <param name="card">卡片几何。</param>
    /// <param name="entry">装饰条目。</param>
    /// <param name="windowId">窗口 id。</param>
    public static void RecordInherited(
        SurfacePlanBundle plan, SurfaceCardGeometry card, SurfaceDecorEntry entry, string windowId)
    {
        if (!Enabled) return;

        var resolution = plan.FaceResolutions.Of(entry.MaterialSlot);
        Write(new
        {
            window = windowId,
            view = resolution?.View ?? string.Empty,
            slot = entry.MaterialSlot,
            card = card.Key,
            depth = entry.Depth,
            materialId = resolution?.Plan.MaterialId ?? string.Empty,
            tier = resolution?.Plan.Tier.TierId ?? string.Empty,
            tierState = resolution?.Plan.TierState.ToString() ?? string.Empty,
            planReason = resolution?.Reason ?? string.Empty,
            rendered = false,
            backend = "inherit",
            reason = "face-inherited",
            inherited = true,
            stepCount = 0,
            steps = Array.Empty<string>(),
            fingerprint = string.Empty,
            planIssues = 0,
            planFailure = string.Empty,
        });
    }

    /// <summary>
    /// 构建本卡计划并取首面（**F3-1 裁决读点**）：失败 ⇒ null（调用方必须保持旧路径，像素不变）。
    /// </summary>
    /// <param name="request">本卡后端请求。</param>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="kind">将出像素的后端（决定「可采样」口径；缺省按 CPU）。</param>
    public static SurfaceFaceDrawPlan? TryPlanFace(
        SurfaceBackendRequest request, SurfaceCompositionCapability composition,
        SurfaceBackendKind kind = SurfaceBackendKind.Cpu)
    {
        var plan = TryBuild(request, composition, kind, out var facePlan, out _);
        return plan is null ? null : facePlan;
    }

    /// <summary>构建本卡计划（异常隔离：影子是旁证，失败只计数并落可见字段）。</summary>
    private static SurfaceFramePlan? TryBuild(
        SurfaceBackendRequest request, SurfaceCompositionCapability composition, SurfaceBackendKind kind,
        out SurfaceFaceDrawPlan? facePlan, out string? failure)
    {
        facePlan = null;
        failure = null;
        try
        {
            // 先读本帧已执行的计划（**执行发布、诊断读取**）：影子不得自算第二份。
            if (request.Plans is { } session
                && session.TryLatest(request.Card.Key, kind, out var executed)
                && executed is not null)
            {
                facePlan = executed.Faces.Count > 0 ? executed.Faces[0] : null;
                return executed;
            }

            // 尚无执行结果（合成前置闸阶段）：读本帧已发布的背板事实；未发布才按执行前口径推导。
            // 影子不得发布事实（发布 = 执行侧单点），否则会把「未执行」的估计固化成执行事实。
            var sampled = request.Plans is { } factPlans
                          && factPlans.TryFact(request.Card.Key, kind, out var publishedFact)
                ? publishedFact.Sampled
                : SurfaceBackdropFactResolver.ResolvePreExecution(kind, request.Backdrop).Sampled;
            var plan = request.Plans is { } plans
                ? plans.Plan(request, kind, sampled, composition)
                : SurfaceFramePlanner.Build(SurfaceFramePlanRequestFactory.FromCard(
                    request, SurfaceOpCapability.Full,
                    SurfaceFramePlanRequestFactory.BackdropFact(request, sampled)));
            facePlan = plan.Faces.Count > 0 ? plan.Faces[0] : null;
            return plan;
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _planFailures);
            failure = exception.GetType().Name;
            return null;
        }
    }

    /// <summary>步骤投影（诊断用：算子 + 层标识；不参与任何判定）。</summary>
    private static string[] StepsOf(SurfaceFaceDrawPlan? facePlan)
    {
        if (facePlan is null || facePlan.Steps.Count == 0) return Array.Empty<string>();

        var steps = new string[facePlan.Steps.Count];
        for (var i = 0; i < steps.Length; i++)
        {
            steps[i] = SurfaceDrawOpVocabulary.CanonicalName(facePlan.Steps[i].Op)
                + ":" + facePlan.Steps[i].LayerId;
        }

        return steps;
    }

    /// <summary>统计入口（诊断/测试读点；不参与任何绘制判定）。</summary>
    public static (long Records, long Failures) Snapshot() => (Records, WriteFailures);

    private static void Write(object record)
    {
        var directory = Directory.Value;
        if (directory is null) return;

        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var path = Path.Combine(
                directory, "shadow-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
            var line = JsonSerializer.Serialize(record) + Environment.NewLine;
            lock (SyncRoot)
            {
                File.AppendAllText(path, line);
                Interlocked.Increment(ref _records);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 影子是旁证：写盘失败必须可见（计数），但不得把诊断设施变成合成失败源。
            Interlocked.Increment(ref _writeFailures);
        }
    }

    private static string? ResolveDirectory()
    {
        var value = Environment.GetEnvironmentVariable(SwitchName);
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Equals("0", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase)
            || value.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (value.Equals("1", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(AppContext.BaseDirectory, "frame-plan-shadow");
        }

        return value;
    }
}
