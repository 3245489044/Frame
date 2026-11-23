using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Operation.ReconcileDriven.Reference;

/// <summary>一条判据码定义（码名 / 默认档 / 自动档 / 判红载体类别；字段意义见码表 JSON）。</summary>
/// <param name="Code">判据号（RD1–RD5）。</param>
/// <param name="Name">稳定名（诊断/文档引用）。</param>
/// <param name="Change">对应变更型（<see cref="ReferenceChangeKind"/> 名）。</param>
/// <param name="Red">默认是否判红。</param>
/// <param name="Auto">是否允许自动处置。</param>
/// <param name="RequiresFlag">自动处置所需显式开关（null = 无需）。</param>
/// <param name="RedKinds">判红载体类别（按 kind 分档；空 = 不分档）。</param>
/// <param name="Description">结构判据描述。</param>
public sealed record ReferenceDriftCode(
    string Code,
    string Name,
    string Change,
    bool Red,
    bool Auto,
    string? RequiresFlag,
    IReadOnlyList<string> RedKinds,
    string Description);

/// <summary>
/// 引用对账判据码表（RD1–RD5）——**单源**：读嵌入的 <c>Semantics/reference_drift_codes.json</c>，
/// PowerShell 门禁读同一文件；禁在 C#/PS 各写一份码表。
/// <para>与信号对账的 <c>ReconcileCodes</c>（C*/R*）分属独立段，互不复用（R5）。</para>
/// </summary>
public static class ReferenceDriftCodes
{
    /// <summary>RD1：悬空（声明有、物理无）。</summary>
    public const string Dangling = "RD1";

    /// <summary>RD2：未登记（物理有、声明无）。</summary>
    public const string Undeclared = "RD2";

    /// <summary>RD3：内容漂移（摘要不符）。</summary>
    public const string ContentDrift = "RD3";

    /// <summary>RD4：身份非法（含路径/盘符成分）。</summary>
    public const string IllegalIdentity = "RD4";

    /// <summary>RD5：撞键（同一身份命中 &gt; 1）。</summary>
    public const string Ambiguous = "RD5";

    /// <summary>嵌入资源逻辑名（csproj 显式声明；改 csproj 时须同步此处）。</summary>
    public const string ResourceName = "Operation.ReconcileDriven.Reference.reference_drift_codes.json";

    private static readonly Lazy<IReadOnlyDictionary<string, ReferenceDriftCode>> Index = new(Load);

    /// <summary>码表（码 → 定义；按码升序）。</summary>
    public static IReadOnlyDictionary<string, ReferenceDriftCode> All => Index.Value;

    /// <summary>取码定义；未知码即抛（判据码不在表内 ⇒ 判据不可判）。</summary>
    public static ReferenceDriftCode Get(string code)
        => All.TryGetValue(code, out var definition)
            ? definition
            : throw new KeyNotFoundException($"未登记的引用对账判据码：'{code}'（码表单源 = {ResourceName}）");

    /// <summary>该码对给定载体类别是否判红（RD3 按 kind 分档；其余码不看 kind）。</summary>
    public static bool IsRed(string code, string? kind = null)
    {
        var definition = Get(code);
        if (definition.Red)
        {
            return true;
        }

        return kind is not null
               && definition.RedKinds.Any(k => string.Equals(k, kind, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>该码是否允许自动处置。</summary>
    public static bool IsAuto(string code) => Get(code).Auto;

    private static IReadOnlyDictionary<string, ReferenceDriftCode> Load()
    {
        var assembly = typeof(ReferenceDriftCodes).Assembly;
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => string.Equals(n, ResourceName, StringComparison.Ordinal))
            ?? assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("reference_drift_codes.json", StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            throw new InvalidOperationException(
                $"引用对账码表资源缺失：{ResourceName}（已嵌入：{string.Join(", ", assembly.GetManifestResourceNames())}）");
        }

        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"引用对账码表资源不可读：{name}");
        using var reader = new StreamReader(stream);
        var dto = JsonSerializer.Deserialize<CodeTableDto>(reader.ReadToEnd(), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? throw new InvalidOperationException($"引用对账码表不是合法 JSON：{name}");

        var codes = dto.Codes ?? new List<CodeDto>();
        if (codes.Count == 0)
        {
            throw new InvalidOperationException($"引用对账码表为空：{name}（判据无标的 ⇒ 假绿）");
        }

        var index = new Dictionary<string, ReferenceDriftCode>(StringComparer.Ordinal);
        foreach (var c in codes)
        {
            if (string.IsNullOrWhiteSpace(c.Code))
            {
                throw new InvalidOperationException($"引用对账码表含空码：{name}");
            }

            index[c.Code.Trim()] = new ReferenceDriftCode(
                c.Code.Trim(),
                c.Name ?? string.Empty,
                c.Change ?? string.Empty,
                c.Red,
                c.Auto,
                c.RequiresFlag,
                c.RedKinds ?? new List<string>(),
                c.Description ?? string.Empty);
        }

        return index;
    }

    private sealed record CodeTableDto(string? Schema, List<CodeDto>? Codes);

    private sealed record CodeDto(
        string? Code,
        string? Name,
        string? Change,
        bool Red,
        bool Auto,
        string? RequiresFlag,
        [property: JsonPropertyName("redKinds")] List<string>? RedKinds,
        string? Description);
}
