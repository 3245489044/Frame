#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;
using UiBackend.Abstractions;

namespace FrontEndDriven.HtmlHosting;

/// <summary>
/// HTML 写落地端口（通用实现）—— 把刷新产出的 <see cref="RenderOutput"/> 交付给 DOM 写协调器。
/// <para>未装配执行器 / 产物非写计划 / 任一原计划目标未写且未确认不变 ⇒ 未完整送达（不推进整体 baseline，可重试）；
/// 全部目标明确未变 ⇒ 未变化；只有原计划全部目标已写且状态为 Applied 才视为完整内容变化并回调「直接写已落地」。
/// 部分成功目标由渲染流水线的逐目标结算自行提交，重试不会无谓重写已成功区域。</para>
/// </summary>
public sealed class HtmlRenderOutputSink : IRefreshSink
{
    private readonly Func<IUiRenderExecutor?> _executor;
    private readonly Action<string>? _onDelivered;

    /// <param name="executor">执行器解析（缺省 = 默认 HTML 宿主槽的运行时；返回 null = 未装配）。</param>
    /// <param name="onDelivered">直接写落地回调（携带 SlotKey，用于按 scope 消除「写已落地仍 push 重算」的回环）。</param>
    public HtmlRenderOutputSink(Func<IUiRenderExecutor?>? executor = null, Action<string>? onDelivered = null)
    {
        _executor = executor ?? (static () => HtmlUiHost.Default.HtmlUi);
        _onDelivered = onDelivered;
    }

    /// <summary>按宿主槽装配（推荐：多插件隔离，不绑全局默认槽；未装配 ⇒ 未送达，可重试）。</summary>
    public HtmlRenderOutputSink(HtmlUiHostSlot host, Action<string>? onDelivered = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _executor = () => host.HtmlUi;
        _onDelivered = onDelivered;
    }

    /// <inheritdoc />
    public async Task<DeliveryResult> DeliverAsync(RefreshDelivery delivery, CancellationToken ct = default)
    {
        if (delivery.Payload is not RenderOutput output || output.Plan is not { } plan)
            return DeliveryResult.NotDelivered();

        var executor = _executor();
        if (executor is null) return DeliveryResult.NotDelivered();

        try
        {
            // 刷新链路的产物来源 = Refresh（计划自述来源仅作对照；漂移由协调器可见化）。
            var result = await executor.ExecuteAsync(plan, UiWriteSource.Refresh, delivery.TraceId, ct).ConfigureAwait(false);
            // 兼容其他 IUiRenderExecutor 实现：运行时通常已用“预算裁剪后的计划”结算；
            // 流水线内部幂等，重复通知不会回退水位。
            plan.OnSettled?.Invoke(plan, result);

            // 状态名不是完整证据：帧预算可能只执行子集，Skipped 兼容面也可能混合 unchanged/failed。
            // 以外层原始计划的每个目标逐一核对，未覆盖目标一律视为未完整送达。
            var written = new HashSet<string>(result.Written, StringComparer.Ordinal);
            var unchanged = new HashSet<string>(
                result.UnchangedTargets ?? Array.Empty<string>(), StringComparer.Ordinal);
            var targets = plan.Targets.Select(t => NormalizeTarget(plan.Kind, t.Name)).ToArray();
            var allCovered = targets.All(name => written.Contains(name) || unchanged.Contains(name));
            var hasFailure = result.FailedTargets is { Count: > 0 }
                             || result.Status is UiWriteStatus.Failed or UiWriteStatus.Partial
                                 or UiWriteStatus.NotFound or UiWriteStatus.NotReady or UiWriteStatus.KeyConflict;
            if (allCovered && !hasFailure)
            {
                // 同一拍可混合“区域 A 未变、区域 B 新写”；只有实际发生写入才向上报告 Changed。
                var anyWritten = targets.Any(written.Contains);
                if (anyWritten)
                {
                    _onDelivered?.Invoke(delivery.SlotKey);
                    return DeliveryResult.Changed(delivery.Fingerprint);
                }

                return DeliveryResult.Unchanged(delivery.Fingerprint);
            }

            // 空计划没有目标，也没有失败 ⇒ 合法未变；非空计划必须被 Written/Unchanged 完整覆盖。
            if (targets.Length == 0 && !hasFailure)
                return DeliveryResult.Unchanged(delivery.Fingerprint);

            return DeliveryResult.NotDelivered(
                new InvalidOperationException($"HTML write not fully landed: {result.Status}"));
        }
        catch (Exception ex)
        {
            return DeliveryResult.NotDelivered(ex);
        }
    }

    /// <summary>整页目标在计划中允许 null；旧/批量写路径统一以 body 报告，比较前必须归一。</summary>
    private static string NormalizeTarget(UiWriteKind kind, string? name)
        => kind == UiWriteKind.FullDocument && string.IsNullOrEmpty(name) ? "body" : name ?? string.Empty;
}
