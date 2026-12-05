#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Strategy.Refresh.Model;
using Strategy.Refresh.Ports;
using UiBackend.Abstractions;

namespace FrontEndDriven.HtmlHosting;

/// <summary>
/// HTML 写落地端口（通用实现）—— 把刷新产出的 <see cref="RenderOutput"/> 交付给 DOM 写协调器。
/// <para>未装配执行器 / 产物非写计划 / Partial/Failed ⇒ 未完整送达（不推进整体 baseline，可重试）；
/// Skipped/Nothing ⇒ 已确认但未变化；只有完整 Applied 才视为内容变化并回调「直接写已落地」。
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
            if (result.Status == UiWriteStatus.Applied)
            {
                _onDelivered?.Invoke(delivery.SlotKey);
                return DeliveryResult.Changed(delivery.Fingerprint);
            }

            // Skipped 兼容面可能同时包含 unchanged + failed；必须看 FailedTargets，
            // 不能仅凭状态名把“全部失败但被聚合成 Skipped”误判为合法无变化。
            var hasFailedTargets = result.FailedTargets is { Count: > 0 };
            return result.Status switch
            {
                UiWriteStatus.Skipped or UiWriteStatus.Nothing when !hasFailedTargets
                    => DeliveryResult.Unchanged(delivery.Fingerprint),
                _ => DeliveryResult.NotDelivered(
                    new InvalidOperationException($"HTML write not fully landed: {result.Status}")),
            };
        }
        catch (Exception ex)
        {
            return DeliveryResult.NotDelivered(ex);
        }
    }
}
