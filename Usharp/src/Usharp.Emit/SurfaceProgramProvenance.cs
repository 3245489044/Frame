#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Plate.JsonMethod.Utilities;

namespace Usharp.Emit;

/// <summary>单个源输入的指纹（路径 = 相对仓库根，<c>/</c> 分隔；sha256 = 文件文本 UTF-8 摘要）。</summary>
/// <param name="Path">相对仓库根的路径。</param>
/// <param name="Sha256">文件内容摘要（小写 hex）。</param>
public sealed record SurfaceProgramProvenanceSource(string Path, string Sha256);

/// <summary>
/// 表面产物的**源输入摘要**（覆盖「自洽 ≠ 新鲜」）：产物内部自哈希只能证明没被手改，
/// 只有把「生成本产物时读到的源文件 + 各自摘要 + 聚合摘要」写进产物，运行期才能发现
/// 「改了 <c>appearance.ushar</c> 但没重生成」的陈旧产物。
/// </summary>
/// <param name="Algorithm">摘要算法（当前恒 <c>sha256</c>）。</param>
/// <param name="Digest">输入清单聚合摘要（<see cref="CanonicalJson.HashOfManifest"/>）。</param>
/// <param name="Sources">源输入清单（路径序）。</param>
public sealed record SurfaceProgramProvenance(
    string Algorithm,
    string Digest,
    IReadOnlyList<SurfaceProgramProvenanceSource> Sources)
{
    /// <summary>产物键名（根级；参与正文自哈希）。</summary>
    public const string PropertyName = "provenance";

    /// <summary>由「相对路径 + 文本」构造（路径去重后按序；聚合摘要同源计算）。</summary>
    /// <param name="inputs">相对路径 + 文本。</param>
    public static SurfaceProgramProvenance Build(IEnumerable<(string Path, string Text)> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var sources = inputs
            .Where(static i => !string.IsNullOrWhiteSpace(i.Path))
            .Select(i => new SurfaceProgramProvenanceSource(
                i.Path.Replace('\\', '/'),
                CanonicalJson.HashUtf8(i.Text ?? string.Empty)))
            .GroupBy(static s => s.Path, StringComparer.Ordinal)
            .Select(static g => g.First())
            .OrderBy(static s => s.Path, StringComparer.Ordinal)
            .ToArray();

        var digest = CanonicalJson.HashOfManifest(
            sources.Select(static s => new KeyValuePair<string, string>(s.Path, s.Sha256)));

        return new SurfaceProgramProvenance(CanonicalJson.Algorithm, digest, sources);
    }

    /// <summary>产物 JSON 形态。</summary>
    public JsonObject ToJson()
    {
        var array = new JsonArray();
        foreach (var source in Sources)
        {
            array.Add(new JsonObject
            {
                ["path"] = source.Path,
                ["sha256"] = source.Sha256,
            });
        }

        return new JsonObject
        {
            ["algorithm"] = Algorithm,
            ["digest"] = Digest,
            ["sources"] = array,
        };
    }
}
