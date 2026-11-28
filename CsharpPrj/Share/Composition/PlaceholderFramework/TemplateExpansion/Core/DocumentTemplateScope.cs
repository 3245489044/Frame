using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Common.PlaceholderFramework.TemplateExpansion.Core;

/// <summary>
/// 单据本地模板作用域（唯一实现）：同一 JSON 文档根部 <c>templates</c> 对象的键 = 该文档的本地模板命名空间。
/// <para>语义：<c>@template.x</c> 指向管线 composites；裸名 <c>x</c> 在页面声明（如 <c>htmlPage.components.*.template</c>）
/// 中指本文档 <c>templates</c> 的键。两者是不同命名空间，适配器与引用校验必须共用本判定，禁各自再写一份键集收集。</para>
/// <para>大小写口径与 <c>UiComponentCatalog</c> 一致（OrdinalIgnoreCase）。</para>
/// </summary>
public sealed class DocumentTemplateScope
{
    /// <summary>空作用域（文档未声明 <c>templates</c>）。</summary>
    public static DocumentTemplateScope Empty { get; } = new(Array.Empty<string>());

    private readonly HashSet<string> _names;

    private DocumentTemplateScope(IEnumerable<string> names)
        => _names = new HashSet<string>(names.Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);

    /// <summary>本地模板键快照（声明序）。</summary>
    public IReadOnlyCollection<string> Names => _names;

    /// <summary>是否本文档本地声明的模板名。</summary>
    public bool IsLocal(string? name)
        => !string.IsNullOrWhiteSpace(name) && _names.Contains(name!);

    /// <summary>从 JSON 节点取（无 <c>templates</c> / 非对象 ⇒ <see cref="Empty"/>）。</summary>
    public static DocumentTemplateScope From(JsonObject? root)
    {
        if (root is null || !root.TryGetPropertyValue("templates", out var node) || node is not JsonObject map)
            return Empty;

        return new DocumentTemplateScope(map.Select(kv => kv.Key));
    }

    /// <summary>从 <see cref="JsonElement"/> 取（供校验上下文使用；语义与节点重载一致）。</summary>
    public static DocumentTemplateScope From(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("templates", out var map)
            || map.ValueKind != JsonValueKind.Object)
        {
            return Empty;
        }

        return new DocumentTemplateScope(map.EnumerateObject().Select(p => p.Name));
    }
}
