#nullable enable

using System;

namespace UiBackend.Html;

/// <summary>
/// 桥链路诊断出口（category, message 两元）——各桥组件（事件桥 / 脚本执行器 / 脚本宿主 / 写回运行时）
/// 共用的轻量实现，消除「Diagnostics 字段 + Report 方法」多份重复。未接线为空操作（宿主接线到日志门面）。
/// </summary>
internal sealed class DiagnosticPort
{
    /// <summary>
    /// 全局兜底接收端口：实例未接线时使用（宿主可在组合根一次性接线，避免各组件逐个漏接）。
    /// </summary>
    public static Action<string, string>? Fallback { get; set; }

    /// <summary>诊断接收端口（未接线为 null）。</summary>
    public Action<string, string>? Sink;

    /// <summary>
    /// 上报一条诊断。**不再静默丢弃**：Sink → Fallback → Trace 三级兜底，
    /// 保证「写回未落地 / 脚本失败」这类出口即使漏接线也能被取证。
    /// </summary>
    public void Report(string category, string message)
    {
        var sink = Sink ?? Fallback;
        if (sink is not null)
        {
            sink(category, message);
            return;
        }

        System.Diagnostics.Trace.WriteLine($"[HtmlViewer/{category}] {message}");
    }
}
