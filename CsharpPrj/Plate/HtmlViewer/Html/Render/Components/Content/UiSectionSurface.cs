#nullable enable

using System;
using System.Collections.Generic;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>
/// 通用分区渲染基座（唯一实现）：<see cref="UiSectionModel"/> → 模板 <c>uiSection</c> / <c>uiSectionRow</c> /
/// <c>uiField</c> / <c>uiFieldEditor</c>。
/// <para>零领域词、零宿主依赖、零 I/O：<c>Scope</c> 只作字符串透传；编辑路由/载荷/按钮文案由调用方算好后传入
/// （与 <see cref="UiEditorSurface"/> 同纪律）。</para>
/// <para>四条不变量（结构事实，违反即 fail-fast）：</para>
/// <list type="bullet">
/// <item>INV-S1：<see cref="UiSectionKind.Ref"/> ⇒ 输出 <c>data-editable="1"</c> 计数 = 0（框架忽略模型 Editable）。</item>
/// <item>INV-S2：Editable ⇒ <c>EditRoute ∧ EditPayload</c> 非空；Readonly ⇒ <c>ReadonlyReason</c> 非空。</item>
/// <item>INV-S3：同一 section 内 <c>data-text-id</c> 唯一。</item>
/// <item>INV-S4：<c>Rows</c> 为空 ⇒ <c>EmptyReason ∧ EmptyText</c> 非空（空态不压平）。</item>
/// </list>
/// </summary>
public static class UiSectionSurface
{
    /// <summary>分区外壳模板键。</summary>
    public const string SectionTemplate = "uiSection";

    /// <summary>分区行模板键。</summary>
    public const string RowTemplate = "uiSectionRow";

    /// <summary>文本槽模板键。</summary>
    public const string FieldTemplate = "uiField";

    /// <summary>文本槽编辑态模板键。</summary>
    public const string FieldEditorTemplate = "uiFieldEditor";

    /// <summary>模板缺失时的可见降级原因码（框架常量，非领域词）。</summary>
    public const string DegradeReason = "ui-section-template-missing";

    /// <summary>引用位文本槽的框架缺省只读原因（调用方未给原因时的可见出口）。</summary>
    public const string RefReadonlyReason = "ref-section";

    private static readonly string[] RequiredTemplates =
        { SectionTemplate, RowTemplate, FieldTemplate, FieldEditorTemplate };

    /// <summary>渲染分区片段。模板缺失 ⇒ 可见降级片段（<c>data-reason</c> 非空）。</summary>
    public static UiMarkup Render(IReadOnlyDictionary<string, string>? templates, UiSectionModel? model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (!HasRequiredTemplates(templates))
            return Degrade();

        Validate(model);

        var rows = UiMarkup.Empty;
        foreach (var row in model.Rows)
            rows = rows.Append(RenderRow(templates!, model.Kind, row));

        var hasRows = model.Rows.Count > 0;
        return HtmlTemplateEngine.RenderMarkup(templates!, SectionTemplate, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["scope"] = model.Scope ?? string.Empty,
            ["kind"] = model.Kind == UiSectionKind.Ref ? "ref" : "live",
            ["title"] = model.Title ?? string.Empty,
            ["summary"] = model.Summary ?? string.Empty,
            ["hasSummary"] = string.IsNullOrWhiteSpace(model.Summary) ? string.Empty : "1",
            ["controls"] = model.Controls ?? UiMarkup.Empty,
            ["hasControls"] = model.Controls is { IsEmpty: false } ? "1" : string.Empty,
            ["rows"] = rows,
            ["hasEmpty"] = hasRows ? string.Empty : "1",
            ["emptyReason"] = model.EmptyReason ?? string.Empty,
            ["emptyText"] = model.EmptyText ?? string.Empty,
        });
    }

    /// <summary>四条不变量的唯一判据入口（渲染前调用；单测可直接验证）。</summary>
    public static void Validate(UiSectionModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (string.IsNullOrWhiteSpace(model.Scope))
            throw Invalid("section-scope-required");

        if (model.Rows is null)
            throw Invalid("section-rows-required:" + model.Scope);

        if (model.Rows.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(model.EmptyReason) || string.IsNullOrWhiteSpace(model.EmptyText))
                throw Invalid("section-empty-visible-required:" + model.Scope);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in model.Rows)
        {
            if (row is null)
                throw Invalid("section-row-null:" + model.Scope);

            if (string.IsNullOrWhiteSpace(row.Key))
                throw Invalid("row-key-required:" + model.Scope);

            if (row.Fields is null)
                throw Invalid("row-fields-required:" + row.Key);

            foreach (var field in row.Fields)
            {
                if (field is null)
                    throw Invalid("field-null:" + row.Key);

                if (field.Id.IsEmpty)
                    throw Invalid("field-text-id-required:" + row.Key);

                ValidateField(model.Kind, row.Key, field);

                if (!ids.Add(field.Id.ToString()))
                    throw Invalid("field-text-id-duplicate:" + field.Id);
            }
        }
    }

    /// <summary>页级编辑唯一（INV-S5）：全页 <see cref="UiTextFieldModel.Editing"/> 计数 ≤ 1；&gt;1 ⇒ fail-fast。</summary>
    public static void ValidatePage(IReadOnlyList<UiSectionModel> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        string? editing = null;
        foreach (var section in sections)
        {
            if (section is null)
                throw Invalid("page-section-null");

            if (section.Rows is null)
                throw Invalid("page-section-rows-required:" + section.Scope);

            foreach (var row in section.Rows)
            {
                if (row?.Fields is null) continue;

                foreach (var field in row.Fields)
                {
                    if (field is null || !field.Editing) continue;

                    var id = field.Id.ToString();
                    if (editing is not null)
                        throw Invalid("field-editor-page-duplicate:" + editing + "," + id);

                    editing = id;
                }
            }
        }
    }

    private static void ValidateField(UiSectionKind kind, string rowKey, UiTextFieldModel field)
    {
        var (editable, reason) = Effective(field, kind);

        if (editable)
        {
            if (string.IsNullOrWhiteSpace(field.EditRoute) || string.IsNullOrWhiteSpace(field.EditPayload))
                throw Invalid("field-edit-route-required:" + field.Id);
        }
        else if (string.IsNullOrWhiteSpace(reason))
        {
            throw Invalid("field-readonly-reason-required:" + field.Id);
        }

        if (!field.Editing) return;

        if (kind == UiSectionKind.Ref)
            throw Invalid("field-editor-forbidden-in-ref:" + field.Id);

        if (!editable)
            throw Invalid("field-editor-requires-editable:" + field.Id);

        if (string.IsNullOrWhiteSpace(field.EditInputName)
            || string.IsNullOrWhiteSpace(field.CommitRoute)
            || string.IsNullOrWhiteSpace(field.CommitPayload)
            || string.IsNullOrWhiteSpace(field.CancelRoute)
            || string.IsNullOrWhiteSpace(field.CancelPayload)
            || string.IsNullOrWhiteSpace(field.CommitLabel)
            || string.IsNullOrWhiteSpace(field.CancelLabel))
        {
            throw Invalid("field-editor-payload-incomplete:" + field.Id + "@" + rowKey);
        }
    }

    /// <summary>有效可编辑性：引用位恒只读（INV-S1），其缺省只读原因由框架给出。</summary>
    private static (bool Editable, string? Reason) Effective(UiTextFieldModel field, UiSectionKind kind)
    {
        if (kind == UiSectionKind.Ref)
        {
            return (false, string.IsNullOrWhiteSpace(field.ReadonlyReason) ? RefReadonlyReason : field.ReadonlyReason);
        }

        return field.Editability == UiTextEditability.Editable
            ? (true, null)
            : (false, field.ReadonlyReason);
    }

    private static UiMarkup RenderRow(
        IReadOnlyDictionary<string, string> templates, UiSectionKind kind, UiSectionRowModel row)
    {
        var fields = UiMarkup.Empty;
        foreach (var field in row.Fields)
            fields = fields.Append(RenderField(templates, kind, field));

        var ports = row.Ports is { Count: > 0 } ? string.Join(" ", row.Ports) : string.Empty;
        var hasBody = row.Body is { IsEmpty: false };
        return HtmlTemplateEngine.RenderMarkup(templates, RowTemplate, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["key"] = row.Key ?? string.Empty,
            ["title"] = row.Title ?? string.Empty,
            ["badge"] = row.Badge ?? string.Empty,
            ["hasBadge"] = string.IsNullOrWhiteSpace(row.Badge) ? string.Empty : "1",
            ["ports"] = ports,
            ["hasPorts"] = string.IsNullOrWhiteSpace(ports) ? string.Empty : "1",
            ["selectable"] = string.IsNullOrWhiteSpace(row.SelectRoute) ? string.Empty : "1",
            ["selectRoute"] = row.SelectRoute ?? string.Empty,
            ["selectPayload"] = row.SelectPayload ?? string.Empty,
            ["selected"] = row.Selected ? "1" : string.Empty,
            ["fields"] = fields,
            // 行内子内容（轮卡内帧气泡）：非文本槽，不经 INV-S1..S4（那些约束只针对 Fields）。
            ["hasBody"] = hasBody ? "1" : string.Empty,
            ["body"] = hasBody ? row.Body! : UiMarkup.Empty,
        });
    }

    private static UiMarkup RenderField(
        IReadOnlyDictionary<string, string> templates, UiSectionKind kind, UiTextFieldModel field)
    {
        var (editable, reason) = Effective(field, kind);
        var textId = field.Id.ToString();

        if (editable && field.Editing)
        {
            return HtmlTemplateEngine.RenderMarkup(templates, FieldEditorTemplate, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["textId"] = textId,
                ["label"] = field.Label ?? string.Empty,
                ["inputName"] = field.EditInputName ?? string.Empty,
                ["draft"] = field.Draft ?? string.Empty,
                ["note"] = field.Note ?? string.Empty,
                ["hasNote"] = string.IsNullOrWhiteSpace(field.Note) ? string.Empty : "1",
                ["commitRoute"] = field.CommitRoute ?? string.Empty,
                ["commitPayload"] = field.CommitPayload ?? string.Empty,
                ["commitLabel"] = field.CommitLabel ?? string.Empty,
                ["cancelRoute"] = field.CancelRoute ?? string.Empty,
                ["cancelPayload"] = field.CancelPayload ?? string.Empty,
                ["cancelLabel"] = field.CancelLabel ?? string.Empty,
            });
        }

        return HtmlTemplateEngine.RenderMarkup(templates, FieldTemplate, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["textId"] = textId,
            ["label"] = field.Label ?? string.Empty,
            ["value"] = field.Value ?? string.Empty,
            ["editable"] = editable ? "1" : string.Empty,
            ["editGesture"] = GestureOf(field, editable),
            ["editRoute"] = field.EditRoute ?? string.Empty,
            ["editPayload"] = field.EditPayload ?? string.Empty,
            ["hasReason"] = string.IsNullOrWhiteSpace(reason) ? string.Empty : "1",
            ["readonlyReason"] = reason ?? string.Empty,
            ["note"] = field.Note ?? string.Empty,
            ["hasNote"] = string.IsNullOrWhiteSpace(field.Note) ? string.Empty : "1",
        });
    }

    /// <summary>手势出口（只对可编辑槽有意义；只读/引用位恒 none）。</summary>
    private static string GestureOf(UiTextFieldModel field, bool editable)
    {
        if (!editable) return "none";
        return field.EditGesture switch
        {
            UiEditGesture.Click => "click",
            UiEditGesture.DoubleClick => "dblclick",
            _ => "none",
        };
    }

    private static bool HasRequiredTemplates(IReadOnlyDictionary<string, string>? templates)
    {
        if (templates is null) return false;
        foreach (var key in RequiredTemplates)
        {
            if (!templates.TryGetValue(key, out var template) || string.IsNullOrWhiteSpace(template))
                return false;
        }

        return true;
    }

    private static UiMarkup Degrade()
        => MarkupTag.ElementMarkup(
            "p",
            new MarkupAttrBatch().Class("render-degraded", "render-degraded").Data("reason", DegradeReason),
            UiMarkup.FromText(DegradeReason));

    private static InvalidOperationException Invalid(string detail)
        => new("ui-section 不变量不满足：" + detail);
}
