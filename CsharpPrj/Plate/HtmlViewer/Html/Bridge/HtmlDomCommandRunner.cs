#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Plate.HtmlViewer;

namespace UiBackend.Html;

/// <summary>
/// DOM 脚本白名单执行器（通用件，唯一实现）—— 04-json-script 命令（set/get/click/realclick/measure/sleep）
/// 对指定 htmlviewer 直接经 <see cref="HtmlViewer.ExecuteDomAsync"/> 执行；不装配运行时、不接管消息桥。
/// <para>命令解析经 <see cref="HtmlScriptBridge.ParseCommands"/>（单一真源）；命令级失败抛型（不把判据失败写成成功文本）。</para>
/// </summary>
public static class HtmlDomCommandRunner
{
    /// <summary>执行整脚本；返回逐条结果行（失败抛 <see cref="InvalidOperationException"/>，含已执行行上下文）。</summary>
    public static async Task<string> ExecuteAsync(HtmlViewer viewer, string scriptJson)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        var commands = HtmlScriptBridge.ParseCommands(scriptJson);
        if (commands.Count == 0)
            return "（脚本为空或解析失败）";

        var lines = new List<string>();
        foreach (var cmd in commands)
        {
            var action = cmd.Action?.Trim().ToLowerInvariant() ?? string.Empty;
            switch (action)
            {
                case DomOps.Set:
                {
                    var status = await viewer.ExecuteDomAsync(DomOps.Set, cmd.Target ?? string.Empty, cmd.Value)
                        .ConfigureAwait(false);
                    var text = HtmlElementNode.UnwrapString(status);
                    if (!DomOps.IsOk(text))
                        throw new InvalidOperationException($"[set] {cmd.Target} → {text}");
                    lines.Add($"[set] {cmd.Target} = {cmd.Value}");
                    break;
                }

                case DomOps.Get:
                {
                    var raw = await viewer.ExecuteDomAsync(DomOps.Get, cmd.Target ?? string.Empty, null)
                        .ConfigureAwait(false);
                    lines.Add($"[get] {cmd.Target} = {HtmlElementNode.UnwrapString(raw)}");
                    break;
                }

                case DomOps.Click:
                case DomOps.RealClick:
                {
                    var raw = await viewer.ExecuteDomAsync(action, cmd.Target ?? string.Empty, null)
                        .ConfigureAwait(false);
                    var text = HtmlElementNode.UnwrapString(raw);
                    lines.Add($"[{action}] {cmd.Target} → {text}");
                    var failed = action == DomOps.RealClick
                        ? ClickOutcomes.IsFailure(ClickOutcomes.Parse(text))
                        : !DomOps.IsOk(text);
                    if (failed)
                    {
                        // 失败出口结构化（唯一出口）：明确「目标不属于当前可寻址锚空间」，
                        // 并对退役的 viewType-* 断言给出专用原因，避免被误读成「没渲染完」。
                        var target = cmd.Target ?? string.Empty;
                        var kind = target.StartsWith("viewType-", StringComparison.OrdinalIgnoreCase)
                            ? "retired-view-anchor"
                            : "anchor-not-found";
                        var note = kind == "retired-view-anchor"
                            ? "；单视图模型已无 viewType-* 渲染出口（锚点由声明视图键派生为 view-{key}）"
                            : string.Empty;
                        lines.Add($"[{action}] kind={kind}{note} outcome={text}");
                        throw new InvalidOperationException(string.Join(Environment.NewLine, lines));
                    }
                    break;
                }

                // 几何测量（L6 屏幕自证取证）：只读回执，不参与 pass/fail 判定（判定 = LayoutAssert）。
                case DomOps.Measure:
                {
                    var raw = await viewer.ExecuteDomAsync(DomOps.Measure, cmd.Target ?? string.Empty, null)
                        .ConfigureAwait(false);
                    lines.Add($"[measure] {cmd.Target} = {HtmlElementNode.UnwrapString(raw)}");
                    break;
                }

                case "sleep":
                {
                    var ms = int.TryParse(cmd.Target ?? cmd.Value, out var parsed) && parsed > 0 ? parsed : 200;
                    await Task.Delay(ms).ConfigureAwait(false);
                    lines.Add($"[sleep] {ms}ms");
                    break;
                }

                default:
                    throw new InvalidOperationException(
                        $"[{cmd.Action}] 不支持（DOM 桥白名单：set/get/click/realclick/measure/sleep）");
            }
        }

        return string.Join(Environment.NewLine, lines);
    }
}
