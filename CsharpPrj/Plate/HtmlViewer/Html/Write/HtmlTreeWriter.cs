#nullable enable

using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 键控对齐写端口（L2 HTML 实现，L1 <see cref="IUiTreeChannel"/> 的 HTML 落地）——把 <see cref="UiNode"/> 树
/// 序列化为 JSON 并交页面 <c>__uiReconcile.applyTree</c> 按稳定键对齐到具名区域根（未变节点不动）。
/// <para>经 <see cref="IHtmlChannel.ExecuteScriptAsync"/> 单通道执行；结果回串映射为 <see cref="UiWriteResult"/>。</para>
/// </summary>
public sealed class HtmlTreeWriter : IUiTreeChannel
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IHtmlChannel _channel;
    private readonly bool _enforceKeyConflict;

    public HtmlTreeWriter(IHtmlChannel channel, bool enforceKeyConflict = false)
    {
        _channel = channel ?? throw new System.ArgumentNullException(nameof(channel));
        _enforceKeyConflict = enforceKeyConflict;
    }

    private readonly DiagnosticPort _diagnostics = new();

    /// <summary>桥链路结构化诊断出口（写失败可见化；未接线为空操作）。</summary>
    public Action<string, string>? Diagnostics { get => _diagnostics.Sink; set => _diagnostics.Sink = value; }

    private void Report(string category, string message) => _diagnostics.Report(category, message);

    /// <summary>结构化序列化（单一口径）：与 <see cref="ReconcileAsync"/> 同 <see cref="JsonOptions"/>——供节批量写入口/去重共用。</summary>
    public static string SerializeTree(UiNode tree) => JsonSerializer.Serialize(tree, JsonOptions);

    /// <summary>交互态序列化（空/无 ⇒ <c>null</c>）。</summary>
    public static string SerializeInteraction(UiInteractionSnapshot? interaction)
        => interaction is null || interaction.IsEmpty ? "null" : JsonSerializer.Serialize(interaction, JsonOptions);

    public async Task<UiWriteResult> ReconcileAsync(string? rootName, UiNode tree, UiInteractionSnapshot? interaction = null, CancellationToken ct = default)
    {
        var name = rootName ?? string.Empty;
        // C2 写边界键唯一性（前置于落地）：同父重复键 + 全局重复具名锚（ERR-6）——两条判据同一实现。
        var conflicts = KeyPathGuard.FindAll(tree);
        if (conflicts.Count > 0)
        {
            // 分键（DUP-11）：本处 = 写边界守卫拦截，JS 回传异常 = Reconcile_anomaly；两者共享一个键则无法区分来源。
            Report("Reconcile_key_conflict",
                $"键控树写回 {name} 键冲突 {conflicts.Count} 处：[{string.Join(";", conflicts)}] shadow={(_enforceKeyConflict ? "false" : "true")}"
                + (_enforceKeyConflict ? " → 整文档拒绝（KeyConflict）" : " → 影子（Enforce 档下才拒绝）"));
            if (_enforceKeyConflict)
                return new UiWriteResult(
                    UiWriteStatus.KeyConflict,
                    System.Array.Empty<string>(),
                    new[] { name },
                    Conflicts: conflicts);
        }
        var nameJson = JsonSerializer.Serialize(name);
        var treeJson = SerializeTree(tree);
        var stateJson = SerializeInteraction(interaction);
        // 目标定位走属性等值匹配（不做 CSS 选择器拼接）：唯一 JS 生成点 = DomOps.LookupFunction。
        var script = "(function(){" + DomOps.LookupFunction + "var h=_wfFind(" + nameJson + ");"
            + "if(!h){return 'NOT_FOUND';}"
            + "if(!(window.__uiReconcile&&window.__uiReconcile.applyTree)){return 'RECONCILE_NOT_READY';}"
            + "return window.__uiReconcile.applyTree(h," + treeJson + "," + stateJson + ");})()";
        var raw = HtmlElementNode.UnwrapString(await _channel.ExecuteScriptAsync(script, ct).ConfigureAwait(false));
        var (status, changed, anomalies) = MapStatus(raw);
        // X-5：对齐异常不构成「成功/放行」依据（判据不合格 ⇒ ⊥，对齐 axioms:AX-FRAME.CriterionWellFormedness）——
        // 提交判据 = 协议状态本身：MapStatus 只在无 anomalies 时产 Applied；Partial/Failed ⇒ 不计入 written（skipped=[name]）。
        var committed = status is UiWriteStatus.Applied;
        // 写失败/异常可见化（治 E-6 静默）：非提交时透出回串原文（截断），供上层定向自愈。
        if (!committed)
            Report("EventBridge_writeback",
                $"键控树写回 {name} 未落地 status={status} raw={(string.IsNullOrEmpty(raw) ? "<empty>" : raw.Length > 160 ? raw.Substring(0, 160) : raw)}");
        return new UiWriteResult(
            status,
            committed ? new[] { name } : System.Array.Empty<string>(),
            committed ? System.Array.Empty<string>() : new[] { name },
            Changed: changed,
            Anomalies: anomalies);
    }

    /// <summary>键控树去重指纹（D-1，单一序列化口径）——与 <see cref="ReconcileAsync"/> 同 <see cref="JsonOptions"/> 序列化，
    /// 供上层写协调器在「同树同交互连续写」时短路（不触 DOM）。</summary>
    public static string Fingerprint(UiNode tree, UiInteractionSnapshot? interaction = null)
        => UiFingerprint.Combine(
            JsonSerializer.Serialize(tree, JsonOptions),
            interaction is null || interaction.IsEmpty ? null : JsonSerializer.Serialize(interaction, JsonOptions));

    /// <summary>回串映射（类型化；失败原因不被抹平）：OK / OK:&lt;changed&gt; / OK:&lt;anomalies 分号分隔&gt; → Applied（携 anomalies）；
    /// NOT_FOUND → NotFound（区域缺失，可定向自愈）；RECONCILE_NOT_READY → NotReady（对齐内核未就绪，可补注入自愈）；其它 → Failed。
    /// anomalies 供上层可见化（不静默）。</summary>
    private static (UiWriteStatus Status, int Changed, IReadOnlyList<string>? Anomalies) MapStatus(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return (UiWriteStatus.Failed, 0, null);
        if (raw == "OK") return (UiWriteStatus.Applied, 0, null);
        if (raw.StartsWith("OK:"))
        {
            var rest = raw.Substring(3);
            if (int.TryParse(rest, out var n)) return (UiWriteStatus.Applied, n, null);
            var anomalies = rest.Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries);
            // X-5：anomalies 非空 ⇒ Partial（不判成功），并透传 anomalies 供上层可见化。
            return anomalies.Length > 0
                ? (UiWriteStatus.Partial, 0, anomalies)
                : (UiWriteStatus.Applied, 0, null);
        }
        if (raw == "NOT_FOUND") return (UiWriteStatus.NotFound, 0, null);
        if (raw == "RECONCILE_NOT_READY") return (UiWriteStatus.NotReady, 0, null);
        return (UiWriteStatus.Failed, 0, null);
    }
}
