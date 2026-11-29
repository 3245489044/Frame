using System;
using System.Collections.Generic;
using System.Linq;
using Usharp.Emit;
using Usharp.Semantics;

namespace Usharp.Adapters.Declarations;

/// <summary>
/// 帧解释产物构建器（唯一入口）：<c>Config</c> 声明闭包 → 一次编译 → <see cref="UsharpInterpretationEmitter"/>。
/// <para>
/// 纪律：① 编译一律经 <see cref="UsharpCompilationHost"/>（声明单源）；② 本类零领域字面量；
/// ③ error &gt; 0 ⇒ 不产出（失败姿态由门禁裁决，不写半成品）。
/// </para>
/// </summary>
public static class InterpretationBundleBuilder
{
    /// <summary>产物文件名（<c>Config\generated</c> 下的唯一落点）。</summary>
    public const string FileName = "context-interpretation.generated.json";

    /// <summary>由配置根构建解释产物（<see cref="DeclaredBundleArtifacts"/> 之外的专用产物）。</summary>
    /// <param name="configRoot">配置根（含 <c>nodes</c> / <c>keyspaces</c> 等角色目录）。</param>
    public static (string? Json, string Fingerprint, int Errors, IReadOnlyList<UsharpDiagnostic> Diagnostics)
        Build(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);

        var closure = DeclarationClosures.Resolve(DeclarationLayout.FromRoot(configRoot).Spec("core", configRoot));
        var compilation = UsharpCompilationHost.Shared.Resolve(closure);
        var emitted = UsharpInterpretationEmitter.Emit(
            compilation, closure.Fingerprint, DeclaredBundleBuilder.GeneratorVersion);

        // E-13：只有解释面自身诊断可阻断产出；无关声明错误记可见但不得使解释产物整体不可产出
        // （与 Usharp.Bundle 既有「生成 = 机械操作」口径一致）。
        var blocking = compilation.Errors.Count(IsInterpretationDiagnostic)
                       + emitted.Diagnostics.Count(d => d.Severity == UsharpSeverity.Error);
        var diagnostics = compilation.Diagnostics.Concat(emitted.Diagnostics).ToArray();
        return (blocking > 0 ? null : emitted.Json, emitted.Fingerprint, blocking, diagnostics);
    }

    /// <summary>解释面诊断码段（US8501..US8506；权威 = <see cref="UsharpDiagnosticCatalog"/>）。</summary>
    private static bool IsInterpretationDiagnostic(UsharpDiagnostic diagnostic)
        => diagnostic.Code.StartsWith("US85", StringComparison.Ordinal);
}
