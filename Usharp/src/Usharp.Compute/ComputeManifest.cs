using System.Diagnostics.CodeAnalysis;
using Plate.DslMethod.Model;

namespace Usharp.Compute;

/// <summary>
/// 独立计算清单（<c>compute.manifest.json</c>）：只描述含 <c>[Compute]</c> 的文件，
/// 不写入既有诊断流/既有报告，因此纯声明文件的判定与产物零变化。
/// </summary>
public static class ComputeManifest
{
    public const string FileName = "compute.manifest.json";
    public const int ManifestVersion = 1;

    /// <summary>
    /// 规范化 JSON（键序固定、无时间戳/GUID；同一输入两次产出字节相同）。
    /// <para>计算诊断非空时拒绝序列化，避免把失败编译静默表现为空 programs 的“成功”清单。
    /// 需要自行输出诊断并控制流程的调用方应使用 <see cref="TryToCanonicalJson"/>。</para>
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="result"/> 含诊断。</exception>
    public static string ToCanonicalJson(IReadOnlyList<DslDocument> documents,
        ComputeCompileResult result)
    {
        if (!TryToCanonicalJson(documents, result, out var json, out var errors))
            throw new InvalidOperationException(FailureMessage(errors));
        return json;
    }

    /// <summary>兼容旧调用名；失败语义与 <see cref="ToCanonicalJson"/> 相同。</summary>
    public static string ToJson(IReadOnlyList<DslDocument> documents, ComputeCompileResult result)
        => ToCanonicalJson(documents, result);

    /// <summary>尝试生成规范化清单；有任何计算诊断时返回 false、null JSON 和诊断快照，不生成半成品。</summary>
    public static bool TryToCanonicalJson(IReadOnlyList<DslDocument> documents, ComputeCompileResult result,
        [NotNullWhen(true)] out string? json, out IReadOnlyList<ComputeDiagnostic> errors)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(result);

        if (result.Diagnostics.Count > 0)
        {
            json = null;
            errors = result.Diagnostics.ToArray();
            return false;
        }

        errors = Array.Empty<ComputeDiagnostic>();
        var root = Cj.Obj()
            .Add("manifestVersion", ManifestVersion)
            .Add("files", FileEntries(documents, result));
        json = CjWriter.Write(root);
        return true;
    }

    private static string FailureMessage(IReadOnlyList<ComputeDiagnostic> diagnostics)
    {
        var first = diagnostics.Count == 0
            ? ""
            : " 首条：" + diagnostics[0];
        return $"计算编译有 {diagnostics.Count} 条诊断，不能生成 compute manifest；"
               + "请先处理错误或使用 TryToCanonicalJson 获取诊断。" + first;
    }

    private static CjArray FileEntries(IReadOnlyList<DslDocument> documents,
        ComputeCompileResult result)
    {
        var array = Cj.Arr();
        foreach (var document in documents
                     .Where(UsharpComputeClassifier.HasComputation)
                     .OrderBy(d => d.FilePath, StringComparer.Ordinal))
        {
            var units = UsharpComputeClassifier.ComputeUnits(document);
            var behavior = UsharpComputeClassifier.BehaviorUnits(document);
            var entry = Cj.Obj()
                .Add("file", document.FilePath)
                .Add("usharp.purity", PurityLabel(document, behavior))
                .Add("usharp.compute.units", units.Count)
                .Add("usharp.compute.behaviorUnits", behavior)
                .Add("compute.programs", ProgramsFor(result, document.FilePath));
            array.Add(entry);
        }

        return array;
    }

    private static CjArray ProgramsFor(ComputeCompileResult result, string file)
    {
        var array = Cj.Arr();
        foreach (var program in result.Programs)
        {
            var root = program.FindUnit(program.RootId);
            if (root is null || !string.Equals(root.SourceFile, file, StringComparison.Ordinal)) continue;
            array.Add(Cj.Obj().Add("calcId", program.RootId).Add("hash", program.Hash));
        }

        return array;
    }

    private static string PurityLabel(DslDocument document, int behaviorUnits)
        => behaviorUnits > 0 ? "computation-mixed" : "computation-isolated";
}
