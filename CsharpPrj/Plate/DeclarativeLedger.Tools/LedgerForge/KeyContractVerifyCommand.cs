using System.Text.Json;
using Modules.Declaration;
using Modules.KeySpace.Contract;

namespace BasicMethod.Declarative.Tools.LedgerForge;

/// <summary>
/// 键契约闭合 CLI（KCC）：唯一判据实现 = <see cref="KeyContractClosure"/>，本件只做 IO 接线。
/// <para>退出码：0 clean；1 违规或不可判定；2 输入缺失/不可解析。</para>
/// </summary>
internal static class KeyContractVerifyCommand
{
    internal static int Run(string? dataPath, string? outPath)
    {
        if (string.IsNullOrWhiteSpace(dataPath) || !File.Exists(dataPath))
        {
            Console.Error.WriteLine("[ledger:forge] keycontract-verify 需要 --data <payload.json>（文件须存在）");
            return 2;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(dataPath));
            var root = document.RootElement;

            var catalog = KeyContractCatalog.From(StringOf(root, "id"), ReadDefinitions(root));
            var evidence = new KeyContractEvidence(
                ReadFaces(root),
                ReadSignatures(root),
                ReadStrings(root, "judged"),
                ReadConsumers(root));

            var result = KeyContractClosure.Verify(catalog, evidence);
            Write(result, outPath);
            return result.IsClean ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[ledger:forge] keycontract-verify 输入不可读：{exception.Message}");
            return 2;
        }
    }

    private static void Write(KeyContractVerification result, string? outPath)
    {
        var payload = new
        {
            schema = "key-contract-verify-v1",
            ok = result.IsClean,
            violations = result.Violations.Select(violation => new
            {
                code = violation.Code,
                space = violation.Space?.ToString(),
                key = violation.Key,
                detail = violation.Detail,
            }),
            undecidable = result.Undecidable.Select(item => new
            {
                code = item.Code,
                space = item.Space?.ToString(),
                detail = item.Detail,
            }),
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });

        if (string.IsNullOrWhiteSpace(outPath))
        {
            Console.Out.WriteLine(json);
        }
        else
        {
            File.WriteAllText(outPath, json);
        }
    }

    private static IReadOnlyList<KeyDefinition> ReadDefinitions(JsonElement root)
    {
        var list = new List<KeyDefinition>();
        if (!root.TryGetProperty("declaration", out var declaration) ||
            declaration.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        if (!declaration.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in keys.EnumerateArray())
        {
            list.Add(new KeyDefinition(
                ReadSpace(item),
                StringOf(item, "key") ?? string.Empty,
                StringOf(item, "owner"),
                ReadStringList(item, "scopes")));
        }

        return list;
    }

    private static IReadOnlyList<KeyFaceSnapshot> ReadFaces(JsonElement root)
    {
        var faces = new List<KeyFaceSnapshot>();
        if (!root.TryGetProperty("faces", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return faces;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            var map = new Dictionary<KeySpaceId, IReadOnlyCollection<string>>();
            if (entry.TryGetProperty("keys", out var keys) && keys.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in keys.EnumerateObject())
                {
                    map[ParseSpace(property.Name)] = ReadStringArray(property.Value);
                }
            }

            faces.Add(new KeyFaceSnapshot(ReadFace(entry), map));
        }

        return faces;
    }

    private static ImplementationKeyIndex? ReadSignatures(JsonElement root)
    {
        if (!root.TryGetProperty("signatures", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var index = new ImplementationKeyIndex();
        foreach (var entry in entries.EnumerateArray())
        {
            var function = StringOf(entry, "function");
            if (string.IsNullOrWhiteSpace(function)) continue;

            index.Add(function, new ImplementationSignature(
                StringOf(entry, "scope") ?? string.Empty,
                ReadStringList(entry, "produced"),
                StringOf(entry, "bodyFingerprint")));
        }

        return index;
    }

    private static IReadOnlyDictionary<KeySpaceId, IReadOnlyCollection<string>>? ReadConsumers(JsonElement root)
    {
        if (!root.TryGetProperty("consumers", out var consumers) || consumers.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var map = new Dictionary<KeySpaceId, IReadOnlyCollection<string>>();
        foreach (var property in consumers.EnumerateObject())
        {
            map[ParseSpace(property.Name)] = ReadStringArray(property.Value);
        }

        return map;
    }

    private static IReadOnlyCollection<string>? ReadStrings(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return ReadStringArray(value);
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement element, string name)
        => ReadStrings(element, name) is { } list ? list.ToArray() : Array.Empty<string>();

    private static IReadOnlyList<string> ReadStringArray(JsonElement value)
    {
        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            var text = item.GetString();
            if (!string.IsNullOrWhiteSpace(text)) list.Add(text.Trim());
        }

        return list;
    }

    private static KeySpaceId ReadSpace(JsonElement element)
    {
        var name = StringOf(element, "space");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("declaration.keys[].space 必填");
        }

        return ParseSpace(name);
    }

    private static KeySpaceId ParseSpace(string name)
    {
        if (!Enum.TryParse<KeySpaceId>(name, ignoreCase: true, out var space))
        {
            throw new InvalidOperationException($"未知键空间 '{name}'");
        }

        return space;
    }

    private static ClosureFace ReadFace(JsonElement element)
    {
        var name = StringOf(element, "face");
        if (string.IsNullOrWhiteSpace(name) || !Enum.TryParse<ClosureFace>(name, ignoreCase: true, out var face))
        {
            throw new InvalidOperationException($"未知面 '{name}'");
        }

        return face;
    }

    private static string? StringOf(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
