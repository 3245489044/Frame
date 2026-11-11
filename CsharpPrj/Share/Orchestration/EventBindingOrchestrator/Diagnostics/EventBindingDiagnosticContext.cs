
using Modules.DiagnosticContext.Core;

namespace Share.EventBindingOrchestrator.Diagnostics;

public static class EventBindingDiagnosticContext
{
    public static IDisposable BeginScope()
    {
        return new DiagnosticScope("EventBinding");
    }

    /// <summary>
    /// 记录一条事件绑定诊断。
    /// <paramref name="alreadyLogged"/> = true 表示调用方已把同一事实写入结构化文件日志，
    /// 无 scope 时不再重复写 stderr（同一事实单通道，避免重复计数）。
    /// </summary>
    public static void Record(string eventName, object? data = null, bool alreadyLogged = false)
    {
        var scope = DiagnosticScopeStore.GetCurrent();
        if (scope == null)
        {
            if (!alreadyLogged)
                Console.Error.WriteLine($"[EventBinding] {eventName}: {data}");
            return;
        }
        scope.Record(eventName, data);
    }

    public static object CaptureSnapshot()
    {
        var scope = DiagnosticScopeStore.GetCurrent();
        return scope?.Freeze() ?? new object();
    }

    public static string GetSnapshotString()
    {
        var scope = DiagnosticScopeStore.GetCurrent();
        return scope?.ToJson() ?? "{}";
    }
}
