
using System.Text.Json.Nodes;
using Modules.Parsing.Parsing;
using Common.PlaceholderFramework.TemplateExpansion.Core;

namespace Common.PlaceholderFramework.TemplateExpansion.Adapters;

public static class FileDrivenAdapter
{
    public static JsonObject ConvertBareNamesToPrefixed(JsonObject json)
    {
        // 文档本地模板命名空间（同一文档 templates 对象的键）：这类裸名由 HTML 模板引擎按本地键查表，
        // 必须保持裸名；改写为 @template.x 会让渲染查表落空（且引用校验只在管线 composites 中找不到）。
        var localTemplates = DocumentTemplateScope.From(json);
        ConvertNode(json, localTemplates);
        return json;
    }

    private static void ConvertNode(JsonNode node, DocumentTemplateScope localTemplates)
    {
        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("template", out var templateNode) &&
                templateNode is JsonValue templateVal &&
                templateVal.TryGetValue<string>(out var templateName) &&
                !IsPrefixed(templateName) &&
                !localTemplates.IsLocal(templateName))
            {
                obj["template"] = $"{PrefixResolver.Template}{templateName}";
            }

            if (obj.TryGetPropertyValue("style", out var styleNode) &&
                styleNode is JsonValue styleVal &&
                styleVal.TryGetValue<string>(out var styleName) &&
                !IsPrefixed(styleName))
            {
                obj["style"] = $"{PrefixResolver.Style}{styleName}";
            }

            if (obj.TryGetPropertyValue("extends", out var extendsNode) &&
                extendsNode is JsonValue extendsVal &&
                extendsVal.TryGetValue<string>(out var extendsName) &&
                !IsPrefixed(extendsName))
            {
                obj["extends"] = $"{PrefixResolver.Extends}{extendsName}";
            }

            foreach (var kv in obj)
            {
                if (kv.Value != null)
                    ConvertNode(kv.Value, localTemplates);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item != null)
                    ConvertNode(item, localTemplates);
            }
        }
    }

    private static bool IsPrefixed(string value) =>
        value.StartsWith("@");

    public static Action? MigrationCallback { get; set; }

    public static void MigrateFromFileDriven()
    {
        MigrationCallback?.Invoke();
    }
}
