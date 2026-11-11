#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modules.Leveling;

/// <summary>
/// 声明解析入口（**唯一**读声明的地方）。
/// <para>
/// 时序约定：
/// </para>
/// <list type="bullet">
/// <item><b>编译期/门禁</b>：门禁脚本调用 <see cref="Load"/> + <see cref="LevelCatalog.ScanDirectory"/>，
/// 以非零违规阻断；</item>
/// <item><b>装配期</b>：组合根调用一次 <see cref="Load"/> → <see cref="LevelCatalog.Build"/>，
/// 得到不可变快照注入守卫；</item>
/// <item><b>运行期</b>：<see cref="LevelGuard"/> 只读快照，<b>不再</b>读文件/JSON/环境变量。</item>
/// </list>
/// <para>失败姿态：schema 不符、规则非法、外部登记表缺失、键缺失 ⇒ 立即抛（禁静默降级）。</para>
/// </summary>
public static class LevelingSpecLoader
{
    /// <summary>读取并解析声明文件；语义非法时抛 <see cref="LevelingViolationException"/>。</summary>
    public static LevelSpec Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var text = File.ReadAllText(full);
        return LoadFromText(text, full);
    }

    /// <summary>
    /// 从文本解析（<paramref name="origin"/> 为来源标识：真实路径或 <c>&lt;inline&gt;</c>）。
    /// 相对路径基准 = <paramref name="origin"/> 所在目录（无法取目录时用当前目录）。
    /// </summary>
    public static LevelSpec LoadFromText(string json, string origin)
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
                ?? throw new FormatException("分级声明根节点必须是 JSON 对象");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"分级声明不是合法 JSON：{origin}（{ex.Message}）", ex);
        }

        var schema = GetString(rootNode, "schema")
            ?? throw new FormatException($"分级声明缺 'schema'：{origin}");
        if (!string.Equals(schema, LevelSpec.SupportedSchema, StringComparison.Ordinal))
        {
            throw new FormatException(
                $"分级声明 schema 不支持：'{schema}'（仅支持 '{LevelSpec.SupportedSchema}'）：{origin}");
        }

        var baseDir = BaseDirectoryOf(origin);
        var rootText = GetString(rootNode, "root");
        var root = string.IsNullOrWhiteSpace(rootText)
            ? baseDir
            : Path.GetFullPath(rootText!, baseDir);

        var levelTable = ParseLevels(rootNode["levels"], origin);

        var rules = new List<LevelRule>();
        var ruleArray = rootNode["rules"] as JsonArray
            ?? throw new FormatException($"分级声明缺 'rules' 数组：{origin}");

        foreach (var node in ruleArray)
        {
            var obj = node as JsonObject
                ?? throw new FormatException($"'rules' 元素必须是对象：{origin}");

            var id = GetString(obj, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new FormatException($"规则缺 'id'：{origin}");
            }

            var levelText = GetString(obj, "level");
            if (!levelTable.TryGet(levelText, out var level))
            {
                throw new FormatException(
                    $"规则 '{id}' 的 level 非法：'{levelText}'（允许：{string.Join(" / ", levelTable.All.Select(static l => l.Name))}）");
            }

            var directory = GetString(obj, "dir");
            var glob = GetString(obj, "glob");
            if (string.IsNullOrWhiteSpace(directory) == string.IsNullOrWhiteSpace(glob))
            {
                throw new FormatException($"规则 '{id}' 必须且只能声明 'dir' 或 'glob' 之一：{origin}");
            }

            rules.Add(new LevelRule(
                id!,
                level,
                string.IsNullOrWhiteSpace(directory) ? null : directory,
                string.IsNullOrWhiteSpace(glob) ? null : glob,
                origin));
        }

        var policy = ParsePolicy(rootNode["policy"]);

        var externals = new List<ExternalRegistry>();
        if (rootNode["external"] is JsonArray externalArray)
        {
            foreach (var node in externalArray)
            {
                var obj = node as JsonObject
                    ?? throw new FormatException($"'external' 元素必须是对象：{origin}");
                var id = GetString(obj, "id");
                var file = GetString(obj, "file");
                var key = GetString(obj, "key");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(key))
                {
                    throw new FormatException($"'external' 元素缺 id/file/key：{origin}");
                }

                if (!levelTable.TryGet(GetString(obj, "level"), out var level))
                {
                    throw new FormatException(
                        $"'external'（{id}）缺合法 level：{origin}（允许：{string.Join(" / ", levelTable.All.Select(static l => l.Name))}）");
                }

                var fullFile = Path.GetFullPath(file!, root);
                var directories = ConstraintWallRegistry.ReadArray(fullFile, key!);
                for (var i = 0; i < directories.Count; i++)
                {
                    rules.Add(new LevelRule(
                        $"{id}:{key}:{i}",
                        level,
                        directories[i],
                        null,
                        $"{fullFile}({key})"));
                }

                externals.Add(new ExternalRegistry(id!, fullFile, key!, level));
            }
        }

        var waivers = new List<ReferenceWaiver>();
        if (rootNode["waivers"] is JsonArray waiverArray)
        {
            foreach (var node in waiverArray)
            {
                var obj = node as JsonObject
                    ?? throw new FormatException($"'waivers' 元素必须是对象：{origin}");
                var ruleId = GetString(obj, "ruleId");
                var from = GetString(obj, "from");
                var to = GetString(obj, "to");
                var reason = GetString(obj, "reason");
                if (string.IsNullOrWhiteSpace(ruleId) || string.IsNullOrWhiteSpace(from)
                    || string.IsNullOrWhiteSpace(to) || string.IsNullOrWhiteSpace(reason))
                {
                    throw new FormatException($"'waivers' 元素缺 ruleId/from/to/reason：{origin}");
                }

                var maxUses = GetInt(obj, "maxUses") ?? 1;
                if (maxUses < 1)
                {
                    throw new FormatException($"豁免 '{ruleId}' 的 maxUses 必须 ≥ 1（实际 {maxUses}）");
                }

                waivers.Add(new ReferenceWaiver(ruleId!, from!, to!, reason!, maxUses));
            }
        }

        var spec = new LevelSpec(schema, root, rules, policy, externals, origin, waivers, levelTable);
        var issues = LevelSpecValidator.Validate(spec);
        if (issues.Count > 0)
        {
            throw new LevelingViolationException(issues);
        }

        return spec;
    }

    /// <summary>
    /// 解析 <c>levels</c>（多层定义）：<c>[{ "name": "...", "rank": N }]</c>。
    /// <para>未声明 ⇒ <see cref="LevelTable.BuiltIn"/>（core/semi-core/other，向后兼容）。
    /// 层数不设上限；秩越高越内核（引用方向判据见 <see cref="LevelPolicy"/>）。</para>
    /// </summary>
    private static LevelTable ParseLevels(JsonNode? node, string origin)
    {
        if (node is null)
        {
            return LevelTable.BuiltIn;
        }

        if (node is not JsonArray array)
        {
            throw new FormatException($"'levels' 必须是数组：{origin}");
        }

        var levels = new List<Level>();
        foreach (var item in array)
        {
            var obj = item as JsonObject
                ?? throw new FormatException($"'levels' 元素必须是对象：{origin}");

            var name = GetString(obj, "name");
            var rank = GetInt(obj, "rank");
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new FormatException($"'levels' 元素缺 name：{origin}");
            }

            if (rank is null)
            {
                throw new FormatException($"'levels'（{name}）缺 rank：{origin}");
            }

            levels.Add(new Level(name!, rank.Value));
        }

        try
        {
            return new LevelTable(levels);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException($"'levels' 非法：{ex.Message}（{origin}）", ex);
        }
    }

    private static LevelPolicy? ParsePolicy(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        var obj = node as JsonObject
            ?? throw new FormatException("'policy' 必须是对象");

        return new LevelPolicy
        {
            AllowReverseDependency = GetBool(obj, "allowReverseDependency") ?? false,
            FlagIntermediateSkip = GetBool(obj, "flagIntermediateSkip") ?? true,
        };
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

    private static bool? GetBool(JsonObject obj, string name)
    {
        var node = obj[name];
        if (node is null)
        {
            return null;
        }

        try
        {
            return node.GetValue<bool>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            throw new FormatException($"字段 '{name}' 必须是布尔值", ex);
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

/// <summary>声明的纯校验（不碰文件系统）；装配期与门禁共用同一判据。</summary>
public static class LevelSpecValidator
{
    /// <summary>返回全部声明问题（空 = 可用）；结构性错误一律 <see cref="LevelingSeverity.Error"/>。</summary>
    public static IReadOnlyList<LevelingViolation> Validate(LevelSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var issues = new List<LevelingViolation>();
        void Add(string ruleId, string detail) => issues.Add(new LevelingViolation(
            LevelingCodes.DeclarationConflict,
            LevelingViolationKind.DeclarationConflict,
            LevelingSeverity.Error,
            ruleId,
            spec.Origin,
            0,
            detail));

        if (!string.Equals(spec.Schema, LevelSpec.SupportedSchema, StringComparison.Ordinal))
        {
            Add("(schema)", $"schema 必须是 '{LevelSpec.SupportedSchema}'，实际 '{spec.Schema}'");
        }

        if (string.IsNullOrWhiteSpace(spec.Root))
        {
            Add("(root)", "root 不能为空");
        }

        if (spec.Rules.Count == 0)
        {
            Add("(rules)", "至少需要一条级别声明规则；无规则即所有文件未定级");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var targets = new Dictionary<string, Level>(StringComparer.OrdinalIgnoreCase);
        var waiverIds = new HashSet<string>(StringComparer.Ordinal);
        var levels = spec.EffectiveLevels;

        foreach (var rule in spec.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                Add("(rules)", "存在空 id 规则");
                continue;
            }

            if (!ids.Add(rule.Id))
            {
                Add(rule.Id, $"规则 id 重复：'{rule.Id}'");
            }

            if (!levels.Contains(rule.Level))
            {
                Add(rule.Id,
                    $"规则 '{rule.Id}' 的级别 '{LevelFacts.Name(rule.Level)}'（秩 {rule.Level.Rank}）不在声明级别表中"
                    + $"（允许：{string.Join(" / ", levels.All.Select(static l => l.Name))}）");
            }

            var hasDir = !string.IsNullOrWhiteSpace(rule.Directory);
            var hasGlob = !string.IsNullOrWhiteSpace(rule.Glob);
            if (hasDir == hasGlob)
            {
                Add(rule.Id, $"规则 '{rule.Id}' 必须且只能有 dir 或 glob");
                continue;
            }

            var target = $"{(hasDir ? "dir" : "glob")}:{LevelPath.Normalize(rule.Target)}";
            if (targets.TryGetValue(target, out var existing) && existing != rule.Level)
            {
                Add(rule.Id,
                    $"同一目标被判成不同级别：'{rule.Target}' → {LevelFacts.Name(existing)} / {LevelFacts.Name(rule.Level)}");
            }
            else
            {
                targets[target] = rule.Level;
            }
        }

        foreach (var waiver in spec.EffectiveWaivers)
        {
            if (string.IsNullOrWhiteSpace(waiver.RuleId))
            {
                Add("(waivers)", "存在空 ruleId 的豁免");
                continue;
            }

            if (!waiverIds.Add(waiver.RuleId))
            {
                Add(waiver.RuleId, $"豁免 ruleId 重复：'{waiver.RuleId}'");
            }

            if (string.IsNullOrWhiteSpace(waiver.From) || string.IsNullOrWhiteSpace(waiver.To))
            {
                Add(waiver.RuleId, $"豁免 '{waiver.RuleId}' 的 from/to 不能为空");
            }

            if (string.IsNullOrWhiteSpace(waiver.Reason))
            {
                Add(waiver.RuleId, $"豁免 '{waiver.RuleId}' 缺 reason（无理由的豁免不可审计）");
            }

            if (waiver.MaxUses < 1)
            {
                Add(waiver.RuleId, $"豁免 '{waiver.RuleId}' 的 maxUses 必须 ≥ 1（实际 {waiver.MaxUses}）");
            }
        }

        return issues;
    }
}
