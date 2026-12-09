using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Usharp.Semantics;

/// <summary>
/// 静态契约**豁免/欠账登记层**（baseline）。
/// <para>
/// 为什么框架必须有这一层：没有豁免时，框架只有「全开（被既有欠账淹没）」与「全关（等于没有门禁）」
/// 两个档位 —— 92 条 US1020 就是这种二值困境的产物，不是代码问题，是框架缺一层可审计的登记。
/// </para>
/// <para>
/// 三条纪律（缺一条豁免层就会退化成「永久静音」）：
/// ① 每条豁免必须带 <c>reason</c> 与 <c>expires</c>（到期即失效，过期不抑制并且报错）；
/// ② 匹配键 = <c>code + file(可省) + line(可省) + factId(可省)</c>，**不含 actual/detail**
///    （否则实现一改就换指纹，豁免与诊断漂移成两套坐标）；
/// ③ 未命中任何诊断的豁免要报出来（欠账已修好却还挂着豁免，等于留下永久盲区）。
/// </para>
/// <para>
/// 开启方式：环境变量 <c>USHARP_CONTRACT_BASELINE</c> 指向文件（与 <c>USHARP_IMPL_FACTS</c> 同一种显式开法）。
/// 未设 ⇒ 无豁免，判据照常报出。
/// </para>
/// </summary>
internal sealed class StaticContractBaseline
{
    /// <summary>缺省文件名（供 CI 文档与本层自述引用；本层不自行发现文件，必须显式给路径）。</summary>
    public const string FileName = "contract-baseline.json";

    /// <summary>当前支持的 schema 版本（不匹配 ⇒ 显式报错，不猜旧格式）。</summary>
    public const int SchemaVersion = 1;

    private static readonly StaticContractBaseline Empty = new(Array.Empty<Waiver>(), "(none)");

    private StaticContractBaseline(IReadOnlyList<Waiver> waivers, string sourcePath)
    {
        Waivers = waivers;
        SourcePath = sourcePath;
    }

    /// <summary>全部豁免条目（声明序）。</summary>
    public IReadOnlyList<Waiver> Waivers { get; }

    /// <summary>登记文件路径（诊断归因）。</summary>
    public string SourcePath { get; }

    /// <summary>无豁免。</summary>
    public static StaticContractBaseline None => Empty;

    /// <summary>装载登记文件；路径 null/空/不存在 ⇒ <see cref="None"/>（非错误）。</summary>
    public static StaticContractBaseline Load(string? path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Empty;

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            error = $"契约豁免文件不可读：{path}（{ex.Message}）";
            return Empty;
        }

        return Parse(text, path, out error);
    }

    /// <summary>解析登记文本（<paramref name="origin"/> 仅用于归因）。</summary>
    public static StaticContractBaseline Parse(string text, string origin, out string? error)
    {
        error = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            error = $"契约豁免文件不是合法 JSON（{origin}）：{ex.Message}";
            return Empty;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"契约豁免文件顶层须为对象（{origin}）";
                return Empty;
            }

            if (!root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number
                || version.GetInt32() != SchemaVersion)
            {
                error = $"契约豁免文件的 schemaVersion 须为 {SchemaVersion}（{origin}）";
                return Empty;
            }

            if (!root.TryGetProperty("waivers", out var array) || array.ValueKind != JsonValueKind.Array)
            {
                error = $"契约豁免文件缺 waivers 数组（{origin}）";
                return Empty;
            }

            var list = new List<Waiver>();
            var index = 0;
            foreach (var item in array.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = $"契约豁免文件 waivers 第 {index} 项须为对象（{origin}）";
                    return Empty;
                }

                var code = ReadString(item, "code");
                var reason = ReadString(item, "reason");
                var expiresText = ReadString(item, "expires");
                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(reason))
                {
                    error = $"契约豁免文件 waivers 第 {index} 项缺 code 或 reason（豁免必须可解释）（{origin}）";
                    return Empty;
                }

                DateOnly? expires = null;
                if (!string.IsNullOrWhiteSpace(expiresText))
                {
                    if (!DateOnly.TryParseExact(expiresText, "yyyy-MM-dd", out var date))
                    {
                        error = $"契约豁免文件 waivers 第 {index} 项的 expires 须为 yyyy-MM-dd（{origin}）";
                        return Empty;
                    }

                    expires = date;
                }

                list.Add(new Waiver(
                    code.Trim(),
                    (ReadString(item, "file") ?? string.Empty).Trim(),
                    ReadInt(item, "line"),
                    (ReadString(item, "factId") ?? string.Empty).Trim(),
                    reason.Trim(),
                    expires));
            }

            return new StaticContractBaseline(list, origin);
        }
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int ReadInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt32(out var number)
            ? number
            : 0;

    /// <summary>
    /// 一条豁免。匹配规则：<c>code</c> 必须相等；<c>file</c> 非空时按「路径后缀」比较（兼容绝对/相对与分隔符差异），
    /// <c>line</c> 为 0 表示不限行，<c>factId</c> 为空表示不限事实。
    /// </summary>
    internal sealed record Waiver(
        string Code,
        string File,
        int Line,
        string FactId,
        string Reason,
        DateOnly? Expires)
    {
        public bool Matches(StaticViolation violation)
        {
            if (!string.Equals(Code, violation.Code, StringComparison.Ordinal)) return false;
            if (Line != 0 && Line != violation.Line) return false;
            if (FactId.Length > 0 && !string.Equals(FactId, violation.FactId, StringComparison.Ordinal)) return false;
            return File.Length == 0 || PathMatches(violation.File);
        }

        private bool PathMatches(string candidate)
        {
            var left = Normalize(File);
            var right = Normalize(candidate);
            return right.EndsWith(left, StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string path) => path.Replace('\\', '/');

        public bool IsExpired(DateOnly today) => Expires is not null && Expires < today;

        public string Describe()
            => $"{Code} file='{(File.Length == 0 ? "*" : File)}' line={(Line == 0 ? "*" : Line.ToString())}"
               + $" fact='{(FactId.Length == 0 ? "*" : FactId)}' expires={Expires?.ToString("yyyy-MM-dd") ?? "*"}";
    }
}
