using System;
using System.Collections.Generic;
using Usharp.Semantics;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// 表/写面投影的可见诊断出口（E41）。旧接口只返回源对象，无法把编译错误带回调用方；
/// 投影在有 error 时返回空源并向本事件发布全部诊断，禁止生成部分列/写面。
/// </summary>
public static class UsharpProjectionDiagnostics
{
    /// <summary>每次失败投影发布一次；参数为完整诊断快照。</summary>
    public static event Action<IReadOnlyList<UsharpDiagnostic>>? ProjectionFailed;

    internal static void Report(IReadOnlyList<UsharpDiagnostic> diagnostics)
    {
        var handlers = ProjectionFailed;
        if (handlers is not null)
        {
            handlers.Invoke(diagnostics);
            return;
        }

        // 旧 ITable*Source 接口没有结果对象；无宿主订阅时至少让错误进入 stderr，不能静默返回空源。
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Severity == UsharpSeverity.Error)
                Console.Error.WriteLine("声明投影已阻止（编译有 error）：" + diagnostic);
        }
    }

    internal static bool HasErrors(UsharpCompilation compilation)
        => compilation.HasErrors;
}
