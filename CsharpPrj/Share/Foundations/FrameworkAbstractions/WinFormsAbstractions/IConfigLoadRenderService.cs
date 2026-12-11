#nullable enable

using System.Threading;
using System.Threading.Tasks;

namespace FrameworkAbstractions.WinFormsAbstractions;

/// <summary>
/// 加载渲染选项（Phase B·P1 根因）：load/load-config-show 委托 <see cref="IConfigLoadRenderService"/> 时的入参。
/// <see cref="Show"/> 来自命令 modifier=show 的解析（load-config-show 模板置 true）。
/// </summary>
public sealed record LoadRenderOptions
{
    /// <summary>是否展示窗体（来自命令 modifier=show）。缺省 true。</summary>
    public bool Show { get; init; } = true;
}

/// <summary>
/// 加载渲染结果（Phase B·P1 根因）：结构化回传，命令据此 SetSuccess/SetFailure（保留 ResultValue 向后兼容）。
/// </summary>
public sealed class LoadRenderResult
{
    public bool Succeeded { get; set; }

    public string Scope { get; set; } = "";

    public string ConfigPath { get; set; } = "";

    public string? Error { get; set; }

    public int NodeCount { get; set; }

    public int HostChildCount { get; set; }

    /// <summary>失败相位（resolved/render/postload；成功为 null）。原样来自 <c>LoadOutcome</c>，不再由服务层自造。</summary>
    public string? Stage { get; set; }

    /// <summary>受控判据码（如 <c>postload-timeout</c>）；成功为 null。</summary>
    public string? ReasonCode { get; set; }

    /// <summary>物理挂载数（失败时也保留真实值，不因失败清零）。</summary>
    public int MountedCount { get; set; }

    /// <summary>只读退化路径返回的原始配置文本（向后兼容旧 load 返回 JSON 文本）。</summary>
    public string? ConfigText { get; set; }

    /// <summary>同 <c>(配置绝对路径, scope)</c> 已挂载而幂等跳过（未重复渲染）。</summary>
    public bool AlreadyMounted { get; set; }

    /// <summary>渲染结果摘要（写回 CommandResultComponent.ResultValue）。失败时带 stage/reasonCode，便于脚本归因。</summary>
    public string Summary =>
        Succeeded
            ? $"rendered scope={Scope}, nodeCount={NodeCount}, hostChildCount={HostChildCount}"
              + (AlreadyMounted ? ", already-mounted" : string.Empty)
            : $"failed scope={Scope} stage={Stage ?? "unknown"} reason={ReasonCode ?? "unknown"}: {Error}";
}

/// <summary>
/// 「加载即渲染」唯一权威服务（Phase B·P1 根因）：把独立配置（如 ClineBrowser）真正渲染进 ECS 渲染世界，
/// 使命令 get/set/click 可命中真实控件（此前 load 仅读文件返回 JSON 文本，modifier=show 被忽略）。
/// 接口放共享层（BackEndDriven/FrontEndDriven 均引用），实现为 FrontEndDriven.ConfigLoadRenderService
/// （经 AppServiceProvider 解析）——与 IEcsStateAccessor/IScopeContext 同构。
/// </summary>
public interface IConfigLoadRenderService
{
    /// <summary>
    /// 加载并展示配置为独立 scope（含宿主窗体创建/绑定/渲染，见实施文档 §5.1）。
    /// <para><b>A 线契约</b>：命令管线在 UI 线程时必须走 <see cref="LoadAndShowAsync"/>；同步桥只允许非 UI 线程调用，
    /// UI 线程命中未完成任务由等待策略直接违约（Warning + 调试断言 + 抛），不再用 DoEvents 嵌套泵硬等。</para>
    /// </summary>
    LoadRenderResult LoadAndShow(string configPath, LoadRenderOptions? options = null);

    /// <summary>异步入口（UI 线程唯一允许的形态）：等待渲染完成但不阻塞消息循环。
    /// <para>取消贯通（L3）：令牌必须一路传到 <c>ScopeLifecycleAdapter.RenderAsync</c>，
    /// 外层预算放弃/命令取消后，加载链内的 afterLoad 工作收到取消而不是「只放弃等待、工作照跑」。</para></summary>
    Task<LoadRenderResult> LoadAndShowAsync(string configPath, LoadRenderOptions? options = null,
        CancellationToken cancellationToken = default);
}
