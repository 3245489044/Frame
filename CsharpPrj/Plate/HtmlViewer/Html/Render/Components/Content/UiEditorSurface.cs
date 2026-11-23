#nullable enable

using System;
using System.Collections.Generic;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>编辑面动作（路由 + 载荷 + 文案；路由/载荷由调用方按自身命令面计算，本类不持有命令词）。</summary>
public sealed record UiEditorCommand(string Route, string Payload, string Label);

/// <summary>
/// 通用编辑面模型：标题 + 目标行 + 说明 + 单值草稿 + 提交/取消动作。
/// <para>槽位语义 = **单值单槽**（同一时刻只编辑一个目标）；目标是哪个由调用方解析，本类不做业务判定。</para>
/// </summary>
public sealed record UiEditorModel(
    string Title,
    string? Target,
    string? Note,
    string Value,
    string InputName,
    UiEditorCommand Save,
    UiEditorCommand Cancel,
    string? Placeholder = null);

/// <summary>
/// 通用编辑面渲染（唯一实现）：模板键 <c>elem_editor</c>；提交按钮的 <c>data-input</c> 指向草稿输入框，
/// 取消不带输入。零领域词、零宿主依赖（供任意数据窗复用）。
/// </summary>
public static class UiEditorSurface
{
    /// <summary>渲染编辑面片段；模板缺失 ⇒ 空片段（由模板出口统一降级，禁此处静默成功）。</summary>
    public static UiMarkup Render(IReadOnlyDictionary<string, string> templates, UiEditorModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (templates is null || !templates.TryGetValue("elem_editor", out var template) || string.IsNullOrWhiteSpace(template))
            return UiMarkup.Empty;

        return HtmlTemplateEngine.RenderMarkup(templates, "elem_editor", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["title"] = model.Title ?? string.Empty,
            ["target"] = model.Target ?? string.Empty,
            ["hasTarget"] = string.IsNullOrWhiteSpace(model.Target) ? string.Empty : "1",
            ["note"] = model.Note ?? string.Empty,
            ["hasNote"] = string.IsNullOrWhiteSpace(model.Note) ? string.Empty : "1",
            ["value"] = model.Value ?? string.Empty,
            ["name"] = model.InputName,
            ["placeholder"] = model.Placeholder ?? string.Empty,
            ["saveRoute"] = model.Save.Route,
            ["savePayload"] = model.Save.Payload,
            ["saveLabel"] = model.Save.Label,
            ["cancelRoute"] = model.Cancel.Route,
            ["cancelPayload"] = model.Cancel.Payload,
            ["cancelLabel"] = model.Cancel.Label,
        });
    }
}
