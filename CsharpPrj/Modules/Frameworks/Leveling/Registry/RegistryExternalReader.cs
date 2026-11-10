#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modules.Leveling.Registry;

/// <summary>
/// 外部登记表续读器：把既有登记表里的一个键展开成键集合。
/// <para>
/// 只读不写；**缺失/缺键/格式不符一律抛**（禁静默空集——空集会让"必需集 − 实际集"假通过）。
/// </para>
/// </summary>
public interface IExternalKeyReader
{
    /// <summary>读取 <paramref name="path"/> 中 <paramref name="key"/> 的键集合；失败抛异常。</summary>
    /// <param name="path">已解析为绝对路径的登记表。</param>
    /// <param name="key">键名（不能为空）。</param>
    /// <param name="origin">诊断来源（登记声明 id）。</param>
    IReadOnlyList<string> ReadKeys(string path, string key, string origin);
}

/// <summary>psd1 数组续读：直接复用 <see cref="ConstraintWallRegistry.ReadArray"/>，不另写解析。</summary>
public sealed class Psd1ArrayKeyReader : IExternalKeyReader
{
    /// <inheritdoc />
    public IReadOnlyList<string> ReadKeys(string path, string key, string origin)
        => ConstraintWallRegistry.ReadArray(path, key);
}

/// <summary>
/// JSON 键集合续读：<c>key</c> 为空取顶层属性名；为数组取字符串元素；为对象取属性名。
/// 空数组/空对象同样抛（空登记表不能当"没有缺口"的依据）。
/// </summary>
public sealed class JsonKeySetReader : IExternalKeyReader
{
    /// <inheritdoc />
    public IReadOnlyList<string> ReadKeys(string path, string key, string origin)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"外部登记表不存在：{path}（登记声明 '{origin}'；缺失即抛，禁静默空集）", path);
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(
                File.ReadAllText(path),
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
        }
        catch (JsonException ex)
        {
            throw new FormatException($"外部登记表不是合法 JSON：{path}（{ex.Message}）", ex);
        }

        if (root is not JsonObject obj)
        {
            throw new FormatException($"外部登记表根节点必须是 JSON 对象：{path}");
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            var top = obj.Select(p => p.Key).ToArray();
            return EnsureNotEmpty(top, origin, "<top-level>", path);
        }

        var node = obj[key]
            ?? throw new InvalidOperationException($"登记表 '{origin}' 缺键 '{key}'（{path}；缺失即抛，禁静默空集）");

        if (node is JsonArray array)
        {
            var keys = new List<string>(array.Count);
            foreach (var item in array)
            {
                if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                {
                    keys.Add(text);
                }
                else
                {
                    throw new FormatException($"'{origin}' 的 '{key}' 数组元素必须是非空字符串（{path}）");
                }
            }

            return EnsureNotEmpty(keys, origin, key, path);
        }

        if (node is JsonObject map)
        {
            return EnsureNotEmpty(map.Select(p => p.Key).ToArray(), origin, key, path);
        }

        throw new FormatException($"'{origin}' 的 '{key}' 既不是字符串数组也不是对象（{path}）");
    }

    private static IReadOnlyList<string> EnsureNotEmpty(List<string> keys, string origin, string key, string path)
    {
        if (keys.Count == 0)
        {
            throw new InvalidOperationException($"登记表 '{origin}' 的 '{key}' 为空（{path}；空清单不可作为登记依据）");
        }

        return keys;
    }

    private static IReadOnlyList<string> EnsureNotEmpty(string[] keys, string origin, string key, string path)
        => EnsureNotEmpty(keys.ToList(), origin, key, path);
}
