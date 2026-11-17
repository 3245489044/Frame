#nullable enable

using System;
using System.IO;
using Card.Contract.Ports;
using Share.SurfaceVolume;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 声明 → 四道闸模式的启动期解析（**唯一实现**；失败返回 false，由调用方走 Legacy 并可见化原因）。
/// <para>为什么不读环境变量/注册表：模式只能来自「声明 × 宿主事实」；本类只负责找到唯一产物并翻译，
/// 找不到就是找不到（<c>ui-declaration-not-found</c>），禁凭「可能支持」晋档。</para>
/// </summary>
public static class UiPipelineBootstrap
{
    /// <summary>产物相对仓库根的路径（与 UiDeclarationLoader 同源）。</summary>
    public const string GeneratedRelativePath = @"Config\ui\dist\ui.generated.json";

    /// <summary>
    /// 尝试解析模式：从起点目录上溯寻找唯一产物 → 装载快照 → 构造计划 → 翻译四道闸模式。
    /// </summary>
    /// <param name="mode">解析出的模式（失败时 = <see cref="SurfacePipelineMode.Legacy"/>）。</param>
    /// <param name="reason">失败/降级原因码（成功时为 <c>ok</c>）。</param>
    /// <param name="startDirectory">上溯起点（缺省 = 程序集目录）。</param>
    public static bool TryResolve(out SurfacePipelineMode mode, out string reason, string? startDirectory = null)
        => TryResolve(out mode, out reason, HostEvidence.Conservative, startDirectory);

    /// <summary>
    /// 尝试解析模式（宿主事实由调用方注入；<b>生产装配必须走本重载</b>）。
    /// <para>为什么必须注入：宿主事实决定 <c>presentModel=auto</c> 的裁决结果；用保守常量当生产事实，
    /// 会让「声明驱动」结构上恒真而实际永不合成（ERR-6）。声明显式 <c>composed</c> 时宿主事实不参与。</para>
    /// </summary>
    /// <param name="mode">解析出的模式（失败时 = <see cref="SurfacePipelineMode.Legacy"/>）。</param>
    /// <param name="reason">失败/降级原因码（成功时为 <c>ok</c>）。</param>
    /// <param name="host">宿主事实（由宿主装配处给出，禁在此自行推断）。</param>
    /// <param name="startDirectory">上溯起点（缺省 = 程序集目录）。</param>
    public static bool TryResolve(
        out SurfacePipelineMode mode,
        out string reason,
        HostEvidence host,
        string? startDirectory = null)
    {
        var resolved = TryResolvePlan(out var plan, out reason, host, startDirectory);
        mode = resolved ? UiPipelineModeFactory.ToSurfaceMode(plan) : SurfacePipelineMode.Legacy;
        return resolved;
    }

    /// <summary>
    /// 解析计划并**发布**（唯一写入点 = 本方法）：计划是呈现模型的唯一事实载体，
    /// 宿主/会话/心跳只读 <see cref="UiRenderPlanRuntime.Current"/>，不再各自重判。
    /// </summary>
    /// <param name="plan">裁决结果（失败时 = <see cref="UiRenderPlan.Empty"/>）。</param>
    /// <param name="reason">失败/降级原因码（成功时为 <c>ok</c>）。</param>
    /// <param name="host">宿主事实（由宿主装配处给出，禁在此自行推断）。</param>
    /// <param name="startDirectory">上溯起点（缺省 = 程序集目录）。</param>
    public static bool TryResolvePlan(
        out UiRenderPlan plan,
        out string reason,
        HostEvidence host,
        string? startDirectory = null)
    {
        plan = UiRenderPlan.Empty;
        var probe = startDirectory ?? AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(probe))
        {
            reason = "ui-declaration-not-found";
            return false;
        }

        var path = FindGenerated(probe);
        if (path is null)
        {
            reason = "ui-declaration-not-found";
            return false;
        }

        try
        {
            var snapshot = UiDeclarationLoader.Load(path);
            var built = UiRenderPlanFactory.Build(snapshot, host);
            UiRenderPlanRuntime.Publish(built);
            plan = built;
            reason = "ok";
            return true;
        }
        catch (Exception error)
        {
            // 失败姿态 = 显式降级 + 可指认原因（异常类型 + 消息前缀），禁静默当成功。
            reason = "ui-declaration-load-failed:" + error.GetType().Name;
            plan = UiRenderPlan.Empty;
            return false;
        }
    }

    /// <summary>
    /// 发布 **Card 计划**（呈现模型的唯一权威输入）：本方法仍是 <see cref="UiRenderPlanRuntime.Publish"/> 的唯一调用面。
    /// <para>为什么需要：Frame 侧另行解析 <c>ui.generated.json</c> 会得到与 Card 计划不同的呈现模型；
    /// 同一窗口两个「用哪档」结论会让「计划说 composed、像素路径说 legacy」重新可能（分析 11.17 P0-2）。</para>
    /// </summary>
    /// <param name="plan">Card 计划（<c>CardUiPlanHost.TryPresentation()?.Plan</c>）。</param>
    /// <param name="reason">结果码：<c>ok</c> / <c>card-plan-unusable</c> / <c>card-plan-already-published</c>。</param>
    public static bool TryPublish(UiRenderPlan plan, out string reason)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (string.IsNullOrEmpty(plan.Fingerprint))
        {
            reason = "card-plan-unusable";
            return false;
        }

        if (!UiRenderPlanRuntime.Publish(plan))
        {
            reason = "card-plan-already-published";
            return false;
        }

        reason = "ok";
        return true;
    }

    private static string? FindGenerated(string startDirectory)
    {
        var directory = new DirectoryInfo(startDirectory);
        for (var depth = 0; directory is not null && depth < 12; depth++)
        {
            var candidate = Path.Combine(directory.FullName, GeneratedRelativePath);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        return null;
    }
}
