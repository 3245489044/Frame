#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modules.Leveling.Registry;

/// <summary>
/// 一份登记闭合声明文件：<see cref="Spec"/> 是求差用的唯一声明面，
/// <see cref="RequiredKeys"/> 是各载体的必需键（消费者把它转成 <see cref="RegistryRequirement"/>）。
/// <para>必需键与范围分开声明：范围回答"枚举到哪"，必需键回答"必须有什么"；两者写在同一份文件里才不会漂移。</para>
/// </summary>
/// <param name="Spec">声明面（载体 + 覆盖范围 + 外部登记表）。</param>
/// <param name="RequiredKeys">载体 id → 必需键（缺失即无必需键，不静默补全）。</param>
/// <param name="Path">声明文件绝对路径（诊断与 file:line 坐标）。</param>
public sealed record RegistryDeclaration(
    RegistrySpec Spec,
    IReadOnlyDictionary<string, IReadOnlyList<string>> RequiredKeys,
    string Path)
{
    /// <summary>取某载体的必需键；未声明 = 空（调用方自行决定是否视为非法）。</summary>
    public IReadOnlyList<string> RequiredFor(string carrierId)
        => RequiredKeys.TryGetValue(carrierId, out var keys) ? keys : Array.Empty<string>();

    /// <summary>必须存在的见证项：与必需键同一清单时直接复用，避免两处手写。</summary>
    public IReadOnlyList<string> WitnessFor(string carrierId)
    {
        var carrier = Spec.Carriers.FirstOrDefault(c => string.Equals(c.Id, carrierId, StringComparison.Ordinal));
        return carrier?.Scope.EffectiveWitnessKeys ?? Array.Empty<string>();
    }
}

/// <summary>
/// 登记闭合声明解析（**唯一**读 <c>registry-closure-v1</c> 的地方）。
/// <para>
/// 失败姿态与 <see cref="LevelingSpecLoader"/> 一致：schema 不符、缺字段、枚举非法、必需键指向未声明载体
/// ⇒ 立即抛 <see cref="FormatException"/>。禁静默空集——空声明会让"必需集 − 实际集"假通过。
/// </para>
/// </summary>
public static class RegistrySpecLoader
{
    /// <summary>读取并解析声明文件。</summary>
    public static RegistryDeclaration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        return Parse(File.ReadAllText(full), full);
    }

    /// <summary>从文本解析；相对路径基准 = <paramref name="origin"/> 所在目录。</summary>
    public static RegistryDeclaration Parse(string json, string origin)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        JsonObject rootNode;
        try
        {
            rootNode = JsonNode.Parse(
                json,
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                }) as JsonObject
                ?? throw new FormatException($"登记闭合声明根节点必须是 JSON 对象：{origin}");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"登记闭合声明不是合法 JSON：{origin}（{ex.Message}）", ex);
        }

        var schema = GetString(rootNode, "schema")
            ?? throw new FormatException($"登记闭合声明缺 'schema'：{origin}");
        if (!string.Equals(schema, RegistrySpec.SupportedSchema, StringComparison.Ordinal))
        {
            throw new FormatException(
                $"登记闭合声明 schema 不支持：'{schema}'（仅支持 '{RegistrySpec.SupportedSchema}'）：{origin}");
        }

        var baseDir = BaseDirectoryOf(origin);
        var rootText = GetString(rootNode, "root")
            ?? throw new FormatException($"登记闭合声明缺 'root'（锚点）：{origin}");
        var root = Path.GetFullPath(rootText, baseDir);

        var carrierArray = rootNode["carriers"] as JsonArray
            ?? throw new FormatException($"登记闭合声明缺 'carriers' 数组：{origin}");

        var carriers = new List<RegistryCarrier>();
        var requiredKeys = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var node in carrierArray)
        {
            var obj = node as JsonObject
                ?? throw new FormatException($"'carriers' 元素必须是对象：{origin}");

            var id = GetString(obj, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new FormatException($"载体缺 'id'：{origin}");
            }

            var title = GetString(obj, "title") ?? id!;
            var carrierOrigin = GetString(obj, "origin") ?? origin;

            var scopeObj = obj["scope"] as JsonObject
                ?? throw new FormatException($"载体 '{id}' 缺 'scope'（范围不可靠扫描推导）：{origin}");

            var scopeId = GetString(scopeObj, "id");
            if (string.IsNullOrWhiteSpace(scopeId))
            {
                throw new FormatException($"载体 '{id}' 的 scope 缺 'id'：{origin}");
            }

            var scopeRoot = GetString(scopeObj, "root");
            if (string.IsNullOrWhiteSpace(scopeRoot))
            {
                throw new FormatException($"载体 '{id}' 的 scope 缺 'root'：{origin}");
            }

            var scope = new CoverageScope(
                scopeId!,
                ParseEnum<ScopeKind>(GetString(scopeObj, "kind"), $"载体 '{id}' 的 scope.kind", origin),
                scopeRoot!,
                ParseEnum<ScopeTraversal>(
                    GetString(scopeObj, "traversal"), $"载体 '{id}' 的 scope.traversal", origin,
                    ScopeTraversal.Recursive),
                GetInt(scopeObj, "expectedMinimum"),
                GetStringArray(scopeObj, "witnessKeys", origin),
                GetString(scopeObj, "origin") ?? carrierOrigin);

            var carrier = new RegistryCarrier(
                id!,
                title,
                scope,
                ParseEnum<RegistryClosureMode>(
                    GetString(obj, "mode"), $"载体 '{id}' 的 mode", origin, RegistryClosureMode.Closed),
                ParseEnum<RegistryKeyComparison>(
                    GetString(obj, "comparison"), $"载体 '{id}' 的 comparison", origin, RegistryKeyComparison.Ordinal),
                ParseWaivers(obj, id!, carrierOrigin, origin),
                carrierOrigin);

            carriers.Add(carrier);

            var keys = GetStringArray(obj, "requiredKeys", origin);
            if (keys is not null)
            {
                requiredKeys[id!] = keys;
            }
        }

        var external = ParseExternal(rootNode, origin);

        var spec = new RegistrySpec(schema, root, carriers, external, origin);

        // 必需键必须指向已声明载体：否则"写错 id"会被当成"该载体没有必需项"而假通过。
        foreach (var carrierId in requiredKeys.Keys)
        {
            if (carriers.All(c => !string.Equals(c.Id, carrierId, StringComparison.Ordinal)))
            {
                throw new FormatException($"requiredKeys 指向未声明的载体 '{carrierId}'：{origin}");
            }
        }

        return new RegistryDeclaration(spec, requiredKeys, Path.GetFullPath(origin));
    }

    private static List<RegistryWaiver>? ParseWaivers(JsonObject carrier, string carrierId, string carrierOrigin, string origin)
    {
        if (carrier["waivers"] is not JsonArray array)
        {
            return null;
        }

        var waivers = new List<RegistryWaiver>();
        foreach (var node in array)
        {
            var obj = node as JsonObject
                ?? throw new FormatException($"载体 '{carrierId}' 的 waivers 元素必须是对象：{origin}");
            var pattern = GetString(obj, "keyPattern")
                ?? throw new FormatException($"载体 '{carrierId}' 的豁免缺 'keyPattern'：{origin}");
            var reason = GetString(obj, "reason")
                ?? throw new FormatException($"载体 '{carrierId}' 的豁免 '{pattern}' 缺 'reason'：{origin}");
            var maxUses = GetInt(obj, "maxUses")
                ?? throw new FormatException($"载体 '{carrierId}' 的豁免 '{pattern}' 缺 'maxUses'：{origin}");
            waivers.Add(new RegistryWaiver(
                GetString(obj, "carrierId") ?? carrierId, pattern, reason, maxUses));
        }

        return waivers;
    }

    private static List<ExternalRegistryDeclaration>? ParseExternal(JsonObject rootNode, string origin)
    {
        if (rootNode["external"] is not JsonArray array)
        {
            return null;
        }

        var external = new List<ExternalRegistryDeclaration>();
        foreach (var node in array)
        {
            var obj = node as JsonObject
                ?? throw new FormatException($"'external' 元素必须是对象：{origin}");
            var id = GetString(obj, "id");
            var carrierId = GetString(obj, "carrierId");
            var file = GetString(obj, "file");
            var key = GetString(obj, "key");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(carrierId)
                || string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(key))
            {
                throw new FormatException($"'external' 元素缺 id/carrierId/file/key：{origin}");
            }

            external.Add(new ExternalRegistryDeclaration(
                id!,
                carrierId!,
                file!,
                key!,
                ParseEnum<RegistryExternalFormat>(
                    GetString(obj, "format"), $"外部登记表 '{id}' 的 format", origin, RegistryExternalFormat.Psd1Array),
                GetString(obj, "origin") ?? origin));
        }

        return external;
    }

    private static T ParseEnum<T>(string? text, string label, string origin, T? fallback = null)
        where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback ?? throw new FormatException($"{label} 缺省（必须显式声明）：{origin}");
        }

        if (!Enum.TryParse<T>(text, ignoreCase: true, out var value))
        {
            throw new FormatException(
                $"{label} 非法：'{text}'（允许：{string.Join(" / ", Enum.GetNames<T>())}）：{origin}");
        }

        return value;
    }

    private static IReadOnlyList<string>? GetStringArray(JsonObject obj, string name, string origin)
    {
        if (obj[name] is not JsonArray array)
        {
            return null;
        }

        var values = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            {
                values.Add(text);
            }
            else
            {
                throw new FormatException($"'{name}' 元素必须是非空字符串（{origin}）");
            }
        }

        return values;
    }

    private static string? GetString(JsonObject obj, string name)
    {
        var node = obj[name];
        if (node is null)
        {
            return null;
        }

        try
        {
            return node.GetValue<string>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            throw new FormatException($"字段 '{name}' 必须是字符串", ex);
        }
    }

    private static int? GetInt(JsonObject obj, string name)
    {
        var node = obj[name];
        if (node is null)
        {
            return null;
        }

        try
        {
            return node.GetValue<int>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            throw new FormatException($"字段 '{name}' 必须是整数", ex);
        }
    }

    private static string BaseDirectoryOf(string origin)
    {
        if (origin.StartsWith('<') && origin.EndsWith('>'))
        {
            return Directory.GetCurrentDirectory();
        }

        var full = Path.GetFullPath(origin);
        return Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
    }
}
